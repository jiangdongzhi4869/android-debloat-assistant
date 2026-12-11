using System.Windows;
using System.Windows.Input;

namespace DebloatAssistant;

/// <summary>
/// 安卓 11 及以上的无线调试：IP 与端口分开填写，连接和配对共用同一个 IP。
/// </summary>
public partial class WifiWindow : Window
{
    private readonly AdbClient _adb;
    private readonly Action<string, string?> _log;
    private bool _busy;

    public event Action<string>? Connected;
    public event Action? Disconnected;

    public string LastPairHost
    {
        get
        {
            var ip = IpBox.Text.Trim();
            var port = PairPortBox.Text.Trim();
            return ip.Length > 0 && port.Length > 0 ? $"{ip}:{port}" : "";
        }
    }

    public WifiWindow(AdbClient adb, string lastConnectHost, string lastPairHost, Action<string, string?> log)
    {
        InitializeComponent();
        _adb = adb;
        _log = log;
        var (ip, connectPort) = SplitHost(lastConnectHost);
        var (pairIp, pairPort) = SplitHost(lastPairHost);
        IpBox.Text = ip.Length > 0 ? ip : pairIp;
        ConnectPortBox.Text = connectPort;
        PairPortBox.Text = pairPort;
        IpBox.Focus();
    }

    private static (string Ip, string Port) SplitHost(string? host)
    {
        if (string.IsNullOrWhiteSpace(host))
        {
            return ("", "");
        }
        var index = host.LastIndexOf(':');
        return index <= 0 ? (host, "") : (host[..index], host[(index + 1)..]);
    }

    private static bool TryBuildHost(string ip, string port, out string host)
    {
        host = ip.Trim() + ":" + port.Trim();
        return Rules.HostAndPort.IsMatch(host);
    }

    private void ShowStatus(string text, bool? ok)
    {
        StatusText.Text = text;
        StatusText.Foreground = ok switch
        {
            true => Palette.Ok,
            false => Palette.Danger,
            _ => Palette.Text,
        };
    }

    private void Warn(string title, string text)
    {
        System.Media.SystemSounds.Beep.Play();
        ShowStatus(text, false);
        MessageBox.Show(this, text, title, MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    /// <summary>在后台执行一条 adb 命令，期间禁用对应的按钮。</summary>
    private async Task RunAsync(UIElement button, Func<Task<(bool Ok, string Output)>> work, Action<bool, string> done)
    {
        if (_busy)
        {
            return;
        }
        _busy = true;
        button.IsEnabled = false;
        ShowStatus("处理中…", null);
        try
        {
            var (ok, output) = await work();
            done(ok, output);
        }
        catch (Exception exc)
        {
            ShowStatus("执行出错：" + exc.Message, false);
            _log("Wi-Fi 连接窗口出错：" + exc.Message, "err");
        }
        finally
        {
            _busy = false;
            button.IsEnabled = true;
        }
    }

    private void ConnectButton_Click(object sender, RoutedEventArgs e) => Connect();

    private void ConnectPortBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            Connect();
            e.Handled = true;
        }
    }

    private void Connect()
    {
        if (!TryBuildHost(IpBox.Text, ConnectPortBox.Text, out var host))
        {
            Warn("地址不对", "请填写 IP 地址和 1~5 位连接端口，例如 192.168.1.8 和 38721。");
            return;
        }
        _log("Wi-Fi 连接：" + host, "cmd");
        _ = RunAsync(
            ConnectButton,
            () => _adb.ConnectAsync(host),
            (ok, output) =>
            {
                _log(output, ok ? "ok" : "err");
                if (!ok)
                {
                    ShowStatus(
                        $"连接失败：{output}\n请确认无线调试还开着、端口是“连接端口”。没配对过的话，先在下面配对。",
                        false);
                    return;
                }
                Close();
                Connected?.Invoke(host);
            });
    }

    private void DisconnectButton_Click(object sender, RoutedEventArgs e)
    {
        if (!TryBuildHost(IpBox.Text, ConnectPortBox.Text, out var host))
        {
            Warn("地址不对", "请填写要断开的 IP 地址和连接端口。");
            return;
        }
        _ = RunAsync(
            DisconnectButton,
            () => _adb.DisconnectAsync(host),
            (ok, output) =>
            {
                _log(string.IsNullOrEmpty(output) ? $"已断开 {host}" : output, ok ? "ok" : "err");
                ShowStatus(ok ? $"已断开：{host}" : $"断开失败：{output}", ok);
                if (ok)
                {
                    Disconnected?.Invoke();
                }
            });
    }

    private void PairButton_Click(object sender, RoutedEventArgs e) => Pair();

    private void PairCodeBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            Pair();
            e.Handled = true;
        }
    }

    private void Pair()
    {
        if (!TryBuildHost(IpBox.Text, PairPortBox.Text, out var host))
        {
            Warn("地址不对", "请填写 IP 地址和 1~5 位配对端口，例如 192.168.1.8 和 41235。");
            return;
        }
        var code = PairCodeBox.Text.Trim();
        if (!Rules.PairCode.IsMatch(code))
        {
            Warn("配对码不对", "请输入手机上显示的 6 位配对码。");
            return;
        }
        _log("Wi-Fi 配对：" + host, "cmd");
        _ = RunAsync(
            PairButton,
            () => _adb.PairAsync(host, code),
            (ok, output) =>
            {
                _log(output, ok ? "ok" : "err");
                if (!ok)
                {
                    ShowStatus($"配对失败：{output}\n请确认手机上的配对窗口还开着，然后重试。", false);
                    return;
                }
                ShowStatus("配对成功。回到上面填好“连接端口”，再点“连接”。", true);
                ConnectPortBox.Focus();
                ConnectPortBox.SelectAll();
            });
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();
}
