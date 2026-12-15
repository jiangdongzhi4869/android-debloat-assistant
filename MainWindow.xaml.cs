using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using DebloatAssistant.Core;
using Microsoft.Win32;

namespace DebloatAssistant;

public partial class MainWindow : Window
{
    private readonly AdbClient _adb;
    private readonly Selection _selection = new();
    private readonly ObservableCollection<AppRow> _rows = new();
    private readonly Dictionary<string, string> _serialByLabel = new(StringComparer.Ordinal);
    private readonly List<(string Serial, string State)> _devices = new();
    private Dictionary<string, PackageState> _states = new(StringComparer.Ordinal);
    private CancellationTokenSource? _cts;
    private string? _pendingPrefer;
    private bool _pendingRefresh;
    private bool _busy;
    private bool _showingDevices;

    /// <summary>这次运行里用过的 Wi-Fi 地址，下次打开连接窗口时带出来。</summary>
    public string WifiLastConnect { get; set; } = "";
    public string WifiLastPair { get; set; } = "";

    public MainWindow()
    {
        InitializeComponent();
        _adb = CreateAdb();

        SubtitleText.Text = $"由 {Apps.ScriptCount} 个旧版卸载脚本与运营商组件清单整合而来（{Apps.List.Count} 个应用）· 只对当前用户（user 0）移除，可随时恢复";

        foreach (var app in Apps.List)
        {
            AddRow(app);
        }
        var customCount = 0;
        foreach (var entry in CustomStore.Load(CustomStore.DefaultPath))
        {
            if (_selection.Find(entry.Package) is not null)
            {
                continue;
            }
            AddRow(new DebloatApp(entry.Name, entry.Package, AppKind.Custom, entry.Note, Apps.StepsSimple));
            customCount++;
        }
        var view = new ListCollectionView(_rows);
        view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(AppRow.GroupName)));
        AppGrid.ItemsSource = view;
        SyncRows();
        LogBox.Document.Blocks.Clear();
        Log("精简助手 1.0（.NET 10）已启动");
        Log("adb：" + (_adb.AdbPath ?? "未找到"));
        if (customCount > 0)
        {
            Log($"已载入 {customCount} 个自定义应用（custom-apps.json）", "ok");
        }
        Loaded += async (_, _) =>
        {
            await RefreshDevicesAsync();
#if DEBUG
            // 仅测试用：环境变量 DEBLOAT_OPEN_WIFI=1 时启动后直接打开 Wi-Fi 连接窗口，方便截图检查
            if (Environment.GetEnvironmentVariable("DEBLOAT_OPEN_WIFI") == "1")
            {
                WifiButton_Click(this, new RoutedEventArgs());
            }
            // 仅测试用：环境变量 DEBLOAT_OPEN_ADDAPP=1 时启动后直接打开“添加自定义应用”窗口
            if (Environment.GetEnvironmentVariable("DEBLOAT_OPEN_ADDAPP") == "1")
            {
                AddAppButton_Click(this, new RoutedEventArgs());
            }
            // 仅测试用：环境变量 DEBLOAT_OPEN_CONFIRM=1 时启动后直接打开卸载确认框，方便截图
            if (Environment.GetEnvironmentVariable("DEBLOAT_OPEN_CONFIRM") == "1")
            {
                MessageWindow.Confirm(
                    this,
                    "确认卸载",
                    "即将从设备卸载以下 1 个应用：\n\n  · 快应用（com.miui.hybrid）\n\n只对当前用户（user 0）移除，之后可以用“恢复选中”装回来。",
                    "卸载",
                    MessageKind.Danger);
            }
#endif
        };
        Closing += MainWindow_Closing;
    }

    /// <summary>测试时可以用环境变量 DEBLOAT_ADB_COMMAND 指定一条替代 adb 的命令（多段用 | 分隔）。</summary>
    private static AdbClient CreateAdb()
    {
#if DEBUG
        var overrideCommand = Environment.GetEnvironmentVariable("DEBLOAT_ADB_COMMAND");
        if (!string.IsNullOrWhiteSpace(overrideCommand))
        {
            return new AdbClient(null, overrideCommand.Split('|'));
        }
#endif
        return new AdbClient(AdbClient.FindAdb());
    }

    private void AddRow(DebloatApp app)
    {
        _selection.Add(app);
        var row = new AppRow(app) { ApplyCheck = value => _selection.Set(app.Package, value) };
        row.ApplyState(PackageState.Unknown);
        _rows.Add(row);
    }

    // ------------------------------------------------ 日志

    private void Log(string message, string? tag = null)
    {
        var brush = tag switch
        {
            "cmd" => Palette.LogCommand,
            "ok" => Palette.Ok,
            "warn" => Palette.Warn,
            "err" => Palette.Danger,
            _ => Palette.Text,
        };
        foreach (var line in message.Split('\n'))
        {
            var paragraph = new Paragraph(new Run(line) { Foreground = brush }) { Margin = new Thickness(0) };
            paragraph.Inlines.InsertBefore(paragraph.Inlines.FirstInline, new Run(DateTime.Now.ToString("HH:mm:ss") + "  ")
            {
                Foreground = Palette.LogTime,
            });
            LogBox.Document.Blocks.Add(paragraph);
        }
        LogBox.ScrollToEnd();
    }

    private void ExportButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = "导出日志",
            FileName = "精简助手日志_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".txt",
            Filter = "文本文件|*.txt|所有文件|*.*",
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }
        try
        {
            using (var fs = new FileStream(dialog.FileName, FileMode.Create))
            {
                new TextRange(LogBox.Document.ContentStart, LogBox.Document.ContentEnd).Save(fs, DataFormats.Text);
            }
        }
        catch (Exception exc)
        {
            MessageWindow.Error(this, "导出日志", "导出失败：" + exc.Message);
            return;
        }
        Log("日志已导出：" + dialog.FileName, "ok");
    }

    // ------------------------------------------------ 后台任务

    /// <summary>同一时间只做一件事；执行期间禁用操作按钮，并允许取消。</summary>
    private async Task RunTaskAsync(Func<CancellationToken, Task> work)
    {
        if (_busy)
        {
            return;
        }
        _busy = true;
        _cts = new CancellationTokenSource();
        var previousStatus = StatusText.Text;
        SetBusy(true);
        StatusText.Text = "处理中…";
        try
        {
            await work(_cts.Token);
        }
        catch (OperationCanceledException)
        {
            Log("操作已取消。", "warn");
        }
        catch (Exception exc)
        {
            Log("出错：" + exc.Message, "err");
        }
        finally
        {
            _cts.Dispose();
            _cts = null;
            _busy = false;
            SetBusy(false);
            if (StatusText.Text == "处理中…")
            {
                StatusText.Text = previousStatus;
            }
            if (_pendingRefresh)
            {
                var prefer = _pendingPrefer;
                _pendingRefresh = false;
                _pendingPrefer = null;
                await RefreshDevicesAsync(prefer);
            }
        }
    }

    private void SetBusy(bool busy)
    {
        AddAppButton.IsEnabled = !busy;
        UninstallButton.IsEnabled = !busy;
        RestoreButton.IsEnabled = !busy;
        RestartButton.IsEnabled = !busy;
        ExportButton.IsEnabled = !busy;
        DeviceBox.IsEnabled = !busy;
    }

    private void MainWindow_Closing(object? sender, CancelEventArgs e)
    {
        if (!_busy)
        {
            return;
        }
        var exit = MessageWindow.Confirm(
            this,
            "任务进行中",
            "有任务正在进行，现在退出可能打断操作。确定退出吗？",
            "退出",
            MessageKind.Warn);
        if (!exit)
        {
            e.Cancel = true;
            return;
        }
        _cts?.Cancel();
    }

    // ------------------------------------------------ 设备

    private static string DeviceLabel(string serial, string state)
    {
        // 开着无线调试时，adb 除了 "IP:端口" 之外还会自动发现同一台手机，名字形如 adb-xxxx._adb-tls-connect._tcp
        var name = serial;
        const string suffix = "._adb-tls-connect._tcp";
        if (serial.StartsWith("adb-", StringComparison.Ordinal) && serial.EndsWith(suffix, StringComparison.Ordinal))
        {
            name = "自动发现的无线设备 " + serial[4..^suffix.Length];
        }
        return state == "device" ? name : $"{name}（{state}）";
    }

    private async Task RefreshDevicesAsync(string? prefer = null)
    {
        if (_busy)
        {
            // 主窗口正在忙时不能同时刷新设备列表；等它结束后再做，否则这次刷新会被丢掉
            _pendingRefresh = true;
            _pendingPrefer ??= prefer;
            return;
        }
        await RunTaskAsync(async ct =>
        {
            var devices = await _adb.ListDevicesAsync(ct);
            ShowDevices(devices, prefer);
            if (!string.IsNullOrEmpty(_adb.Serial))
            {
                await LoadStatesAsync(ct);
            }
        });
    }

    private void ShowDevices(List<(string Serial, string State)> devices, string? prefer)
    {
        _showingDevices = true;
        try
        {
            _devices.Clear();
            _devices.AddRange(devices);
            _serialByLabel.Clear();
            DeviceBox.Items.Clear();
            var pick = prefer is null ? -1 : devices.FindIndex(d => d.Serial == prefer);
            if (pick < 0)
            {
                pick = devices.FindIndex(d => d.State == "device");
            }
            if (pick < 0)
            {
                pick = 0;
            }
            foreach (var (serial, state) in devices)
            {
                var label = DeviceLabel(serial, state);
                _serialByLabel[label] = serial;
                DeviceBox.Items.Add(label);
            }

            if (devices.Count == 0)
            {
                DeviceBox.SelectedIndex = -1;
                _adb.Serial = null;
                StatusText.Text = "未检测到设备：请用 USB 连接手机并开启 USB 调试，或点“Wi-Fi 连接”";
                ApplyStates(new Dictionary<string, PackageState>());
                return;
            }
            DeviceBox.SelectedIndex = pick;
            PickDevice();
        }
        finally
        {
            _showingDevices = false;
        }
    }

    private void PickDevice()
    {
        var serial = DeviceBox.SelectedItem is string label ? _serialByLabel.GetValueOrDefault(label) : null;
        _adb.Serial = serial;
        if (serial is null)
        {
            return;
        }
        var state = _devices.FirstOrDefault(d => d.Serial == serial).State;
        if (state != "device")
        {
            var tip = state switch
            {
                "unauthorized" => "未授权，请在手机上允许 USB 调试",
                "offline" => "离线",
                _ => state,
            };
            StatusText.Text = $"设备 {serial}：{tip}";
            ApplyStates(new Dictionary<string, PackageState>());
        }
    }

    private void DeviceBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_showingDevices)
        {
            return;
        }
        PickDevice();
        if (!string.IsNullOrEmpty(_adb.Serial))
        {
            _ = RunTaskAsync(LoadStatesAsync);
        }
    }

    private void RefreshButton_Click(object sender, RoutedEventArgs e) => _ = RefreshDevicesAsync();

    private async Task LoadStatesAsync(CancellationToken ct)
    {
        var packages = _rows.Select(r => r.Package).ToList();
        var info = await _adb.DeviceInfoAsync(ct);
        var states = await _adb.GetPackageStatesAsync(packages, ct);
        _states = states;
        ApplyStates(states);
        var parts = new List<string>();
        var brandModel = new[] { info.GetValueOrDefault("品牌"), info.GetValueOrDefault("型号") }
            .Where(v => !string.IsNullOrEmpty(v))
            .Select(v => v!);
        parts.AddRange(brandModel);
        if (!string.IsNullOrEmpty(info.GetValueOrDefault("安卓版本")))
        {
            parts.Add("Android " + info["安卓版本"]);
        }
        if (!string.IsNullOrEmpty(info.GetValueOrDefault("系统版本号")))
        {
            parts.Add(info["系统版本号"]);
        }
        StatusText.Text = "已连接：" + (parts.Count > 0 ? string.Join(" · ", parts) : _adb.Serial);
    }

    private void ApplyStates(Dictionary<string, PackageState> states)
    {
        foreach (var row in _rows)
        {
            row.ApplyState(states.TryGetValue(row.Package, out var state) ? state : PackageState.Unknown);
        }
    }

    // ------------------------------------------------ 勾选

    private void SyncRows()
    {
        foreach (var row in _rows)
        {
            row.IsChecked = _selection.Contains(row.Package);
        }
        SelectedCountText.Text = $"已选 {_selection.Count} 项";
    }

    private void SelectAllButton_Click(object sender, RoutedEventArgs e)
    {
        _selection.SelectAll();
        SyncRows();
    }

    private void SelectNoneButton_Click(object sender, RoutedEventArgs e)
    {
        _selection.SelectNone();
        SyncRows();
    }

    private void InvertButton_Click(object sender, RoutedEventArgs e)
    {
        _selection.Invert();
        SyncRows();
    }

    private void AppGrid_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is not DependencyObject source || FindAncestor<CheckBox>(source) is not null)
        {
            return; // 点在勾选框上，由勾选框自己处理
        }
        var container = ItemsControl.ContainerFromElement(AppGrid, source);
        if (container is not DataGridRow { Item: AppRow row })
        {
            return;
        }
        row.IsChecked = !row.IsChecked;
        SyncRows();
    }

    private static T? FindAncestor<T>(DependencyObject current) where T : DependencyObject
    {
        for (var node = current; node is not null; node = VisualTreeHelper.GetParent(node))
        {
            if (node is T match)
            {
                return match;
            }
        }
        return null;
    }

    /// <summary>备注放不下时，悬停滚轮横向滚动；没超出的行不拦截滚轮，照常上下滚列表。</summary>
    private void NoteScroll_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (sender is not ScrollViewer viewer || viewer.ScrollableWidth <= 0)
        {
            return;
        }
        viewer.ScrollToHorizontalOffset(
            Math.Clamp(viewer.HorizontalOffset - e.Delta, 0, viewer.ScrollableWidth));
        e.Handled = true;
    }

    /// <summary>鼠标离开后让备注回到开头。</summary>
    private void NoteScroll_MouseLeave(object sender, MouseEventArgs e)
    {
        if (sender is ScrollViewer viewer)
        {
            viewer.ScrollToHorizontalOffset(0);
        }
    }

    /// <summary>把当前所有自定义项写回 custom-apps.json。</summary>
    private void SaveCustomApps()
    {
        try
        {
            CustomStore.Save(CustomStore.DefaultPath, _rows
                .Where(r => r.Kind == AppKind.Custom)
                .Select(r => new CustomEntry(r.Name, r.Package, r.Note)));
            Log("自定义应用已保存到 custom-apps.json", "ok");
        }
        catch (Exception exc)
        {
            Log("自定义应用保存失败：" + exc.Message, "err");
        }
    }

    /// <summary>选中自定义项后按 Delete 从列表移除（内置项不可删）。</summary>
    private void AppGrid_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Delete || _busy)
        {
            return;
        }
        if (AppGrid.SelectedItem is not AppRow row)
        {
            return;
        }
        if (row.Kind != AppKind.Custom)
        {
            System.Media.SystemSounds.Beep.Play();
            Log("只有“自定义应用”组里的项目才能从列表移除。", "warn");
            e.Handled = true;
            return;
        }
        _selection.Remove(row.Package);
        _rows.Remove(row);
        _states.Remove(row.Package);
        SyncRows();
        Log($"已从列表移除：{row.Name}（{row.Package}）", "warn");
        SaveCustomApps();
        e.Handled = true;
    }

    // ------------------------------------------------ 自定义应用

    private async void AddAppButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy)
        {
            return;
        }
        var dialog = new AddAppWindow(package => _selection.Find(package) is not null) { Owner = this };
        if (dialog.ShowDialog() != true)
        {
            return;
        }
        var app = new DebloatApp(dialog.AppName, dialog.Package, AppKind.Custom, dialog.Note, Apps.StepsSimple);
        AddRow(app);
        _selection.Set(dialog.Package, true);
        SyncRows();
        if (_rows.Last() is { } row)
        {
            AppGrid.ScrollIntoView(row);
            AppGrid.SelectedItem = row;
        }
        SaveCustomApps();
        if (string.IsNullOrEmpty(_adb.Serial))
        {
            ApplyStates(_states);
            return;
        }
        await RunTaskAsync(LoadStatesAsync);
    }

    // ------------------------------------------------ 卸载 / 恢复

    private bool EnsureReady(string action, out List<DebloatApp> apps)
    {
        apps = _selection.SelectedApps();
        if (apps.Count == 0)
        {
            MessageWindow.Info(this, "没有选择", $"请先在列表中勾选要{action}的应用。");
            return false;
        }
        if (string.IsNullOrEmpty(_adb.Serial) || !_devices.Any(d => d.Serial == _adb.Serial && d.State == "device"))
        {
            MessageWindow.Info(
                this,
                "没有可用设备",
                "请先用 USB 连接手机、开启 USB 调试并授权，或者点“Wi-Fi 连接”，然后点“刷新设备”。");
            return false;
        }
        return true;
    }

    private static string Describe(IEnumerable<DebloatApp> apps) =>
        string.Join("\n", apps.Select(a => $"  · {a.Name}（{a.Package}）"));

    private async void UninstallButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || !EnsureReady("卸载", out var apps))
        {
            return;
        }
        var strong = StrongBox.IsChecked == true;
        var body = $"即将从设备卸载以下 {apps.Count} 个应用：\n\n{Describe(apps)}\n\n" +
                   "只对当前用户（user 0）移除，之后可以用“恢复选中”装回来。\n";
        if (strong)
        {
            body += "\n强力模式已开启：每个应用会依次尝试卸载、移除更新、停用、隐藏、冻结。\n";
        }
        if (!MessageWindow.Confirm(this, "确认卸载", body.TrimEnd(), "卸载", MessageKind.Danger))
        {
            return;
        }
        System.Media.SystemSounds.Beep.Play();
        Log($"开始卸载 {apps.Count} 个应用…", "cmd");
        await RunTaskAsync(async ct =>
        {
            var backupRoot = BackupBox.IsChecked == true
                ? Path.Combine(AppContext.BaseDirectory, "Backup")
                : null;
            await Operations.UninstallAsync(_adb, apps, strong, backupRoot, ct, Log);
            if (!ct.IsCancellationRequested)
            {
                await LoadStatesAsync(ct);
            }
        });
    }

    private async void RestoreButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || !EnsureReady("恢复", out var apps))
        {
            return;
        }
        var body = $"即将在设备上恢复以下 {apps.Count} 个应用：\n\n{Describe(apps)}";
        if (!MessageWindow.Confirm(this, "确认恢复", body, "恢复", MessageKind.Question))
        {
            return;
        }
        Log($"开始恢复 {apps.Count} 个应用…", "cmd");
        await RunTaskAsync(async ct =>
        {
            await Operations.RestoreAsync(_adb, apps, ct, Log);
            if (!ct.IsCancellationRequested)
            {
                await LoadStatesAsync(ct);
            }
        });
    }

    // ------------------------------------------------ Wi-Fi 连接

    private void WifiButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy)
        {
            MessageWindow.Info(this, "请稍候", "有任务正在进行，等它结束再连接 Wi-Fi。");
            return;
        }
        var window = new WifiWindow(_adb, WifiLastConnect, WifiLastPair, Log)
        {
            Owner = this,
        };
        window.Connected += host =>
        {
            WifiLastConnect = host;
            StatusText.Text = "已通过 Wi-Fi 连接：" + host;
            _ = RefreshDevicesAsync(prefer: host);
        };
        window.Closed += (_, _) => WifiLastPair = window.LastPairHost;
        window.Show();
    }

    // ------------------------------------------------ ADB 服务

    private void RestartButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy)
        {
            return;
        }
        Log("正在重启 ADB 服务…", "cmd");
        _ = RunTaskAsync(async ct =>
        {
            await _adb.RunHostAsync(new[] { "kill-server" }, 30_000, ct);
            await _adb.RunHostAsync(new[] { "start-server" }, 30_000, ct);
            Log("ADB 服务已重启。", "ok");
            _pendingRefresh = true;
        });
    }
}
