using System.Windows;
using System.Windows.Input;

namespace DebloatAssistant;

/// <summary>
/// 安卓 11 及以上的无线调试：IP 与端口分开；只有一个“连接”按钮，
/// 连接失败且填了配对端口/配对码时，自动先配对再重连。
/// </summary>
public partial class WifiWindow : Window
{
    private readonly AdbClient _adb;
    private readonly Action<string, string?> _log;
    private bool _busy;

    public event Action<string>? Connected;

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

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Close();
            e.Handled = true;
        }
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();

    private void ConnectButton_Click(object sender, RoutedEventArgs e) => ConnectOrPair();

    private void ConnectPortBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            ConnectOrPair();
            e.Handled = true;
        }
    }

    private void PairCodeBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            ConnectOrPair();
            e.Handled = true;
        }
    }

    private async void ConnectOrPair()
    {
        if (_busy)
        {
            return;
        }
        if (!TryBuildHost(IpBox.Text, ConnectPortBox.Text, out var host))
        {
            Warn("地址不对", "请填写 IP 地址和 1~5 位连接端口，例如 192.168.1.8 和 38721。");
            return;
        }

        var pairPort = PairPortBox.Text.Trim();
        var code = PairCodeBox.Text.Trim();
        var pairHost = "";
        var canPair = pairPort.Length > 0 && code.Length > 0 && Rules.PairCode.IsMatch(code)
                      && TryBuildHost(IpBox.Text, pairPort, out pairHost);

        _busy = true;
        ConnectButton.IsEnabled = false;
        try
        {
            ShowStatus("正在连接…", null);
            var (ok, output) = await _adb.ConnectAsync(host);
            if (!ok && canPair)
            {
                ShowStatus("未连上，正在配对…", null);
                _log("Wi-Fi 配对：" + pairHost, "cmd");
                var (pairOk, pairOutput) = await _adb.PairAsync(pairHost, code);
                _log(pairOutput, pairOk ? "ok" : "err");
                if (!pairOk)
                {
                    ShowStatus($"配对失败：{pairOutput}\n确认手机上的配对窗口还开着，然后重试。", false);
                    return;
                }
                ShowStatus("配对成功，正在连接…", null);
                (ok, output) = await _adb.ConnectAsync(host);
            }

            _log(output, ok ? "ok" : "err");
            if (!ok)
            {
                ShowStatus(
                    canPair
                        ? $"连接失败：{output}\n请确认无线调试还开着，端口是“连接端口”。"
                        : $"连接失败：{output}\n这台手机没配对过的话，填上配对端口和配对码，再点“连接”。",
                    false);
                return;
            }

            Close();
            Connected?.Invoke(host);
        }
        catch (Exception exc)
        {
            ShowStatus("执行出错：" + exc.Message, false);
            _log("Wi-Fi 连接窗口出错：" + exc.Message, "err");
        }
        finally
        {
            _busy = false;
            ConnectButton.IsEnabled = true;
        }
    }
}
