using System.Windows;
using System.Windows.Input;

namespace DebloatAssistant;

/// <summary>
/// 安卓 11 及以上的无线调试。窗口里“连接”在上（每次都用），“配对”在下（同一台手机只需一次）；
/// 对一台没配对过的手机，仍然要先配对，手机才会接受连接。
/// </summary>
public partial class WifiWindow : Window
{
    private readonly AdbClient _adb;
    private readonly Action<string, string?> _log;
    private bool _busy;

    public event Action<string>? Connected;
    public event Action? Disconnected;

    public string LastPairHost => PairHostBox.Text.Trim();

    public WifiWindow(AdbClient adb, string lastConnectHost, string lastPairHost, Action<string, string?> log)
    {
        InitializeComponent();
        _adb = adb;
        _log = log;
        ConnectHostBox.Text = lastConnectHost;
        PairHostBox.Text = lastPairHost;
        ConnectHostBox.Focus();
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

    private void ConnectHostBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            Connect();
            e.Handled = true;
        }
    }

    private void Connect()
    {
        var host = ConnectHostBox.Text.Trim();
        if (!Rules.HostAndPort.IsMatch(host))
        {
            Warn("地址不对", "请输入手机“无线调试”主界面上显示的 IP 地址和端口，例如 192.168.1.8:38721。");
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
                        $"连接失败：{output}\n请确认手机上的无线调试还开着，地址和端口是主界面上显示的那一组。" +
                        "如果这台电脑还没有和它配对过，请先在下面配对，再回来连接。",
                        false);
                    return;
                }
                Close();
                Connected?.Invoke(host);
            });
    }

    private void DisconnectButton_Click(object sender, RoutedEventArgs e)
    {
        var host = ConnectHostBox.Text.Trim();
        if (!Rules.HostAndPort.IsMatch(host))
        {
            Warn("地址不对", "请输入要断开的 IP 地址和端口。");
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
        var host = PairHostBox.Text.Trim();
        var code = PairCodeBox.Text.Trim();
        if (!Rules.HostAndPort.IsMatch(host))
        {
            Warn("地址不对", "请输入手机上显示的 IP 地址和配对端口，例如 192.168.1.8:41235。");
            return;
        }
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
                ShowStatus("配对成功。现在回到上面的“连接”，填好地址后点“连接”。", true);
                if (string.IsNullOrWhiteSpace(ConnectHostBox.Text))
                {
                    ConnectHostBox.Text = host[..host.LastIndexOf(':')] + ":";
                }
                ConnectHostBox.Focus();
                ConnectHostBox.CaretIndex = ConnectHostBox.Text.Length;
            });
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();
}
