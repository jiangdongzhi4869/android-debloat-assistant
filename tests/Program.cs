using System.Text.Json;
using DebloatAssistant;
using DebloatAssistant.Core;

// 用法：dotnet run --project tests -- "<python.exe 的路径>" "<tests\fake_adb.py 的路径>"
// 假 adb 沿用 Python 版的 tests/fake_adb.py，状态保存在环境变量 FAKE_ADB_STATE 指向的文件里。
var python = args.Length > 0 ? args[0] : throw new ArgumentException("缺少 python.exe 路径");
var fakeAdb = args.Length > 1 ? args[1] : throw new ArgumentException("缺少 fake_adb.py 路径");

var statePath = Path.Combine(Path.GetTempPath(), "debloat_test_" + Guid.NewGuid().ToString("N"), "state.json");
Directory.CreateDirectory(Path.GetDirectoryName(statePath)!);
Environment.SetEnvironmentVariable("FAKE_ADB_STATE", statePath);

var failures = 0;
var total = 0;
void Check(string name, bool ok, object? detail = null)
{
    total++;
    if (ok)
    {
        Console.WriteLine($"[通过] {name}");
    }
    else
    {
        failures++;
        Console.WriteLine($"[失败] {name} -> {detail}");
    }
}

JsonDocument State()
{
    if (!File.Exists(statePath))
    {
        return JsonDocument.Parse("{}");
    }
    return JsonDocument.Parse(File.ReadAllText(statePath));
}

string[] Installed() =>
    State().RootElement.TryGetProperty("installed", out var value)
        ? value.EnumerateArray().Select(v => v.GetString()!).ToArray()
        : Array.Empty<string>();

string[] StateArray(string key) =>
    State().RootElement.TryGetProperty(key, out var value)
        ? value.EnumerateArray().Select(v => v.GetString()!).ToArray()
        : Array.Empty<string>();

// 1. 命令翻译要和旧脚本里的命令一致
var uninstall = Apps.StepCommands("uninstall", "com.x");
Check("标准卸载命令", uninstall.Length == 1 && uninstall[0].SequenceEqual(new[] { "pm", "uninstall", "--user", "0", "com.x" }));
var full = Apps.StepsFull.SelectMany(step => Apps.StepCommands(step, "com.x")).ToList();
var expectedFull = new[]
{
    new[] { "pm", "uninstall", "--user", "0", "com.x" },
    new[] { "cmd", "package", "uninstall-system-updates", "com.x" },
    new[] { "pm", "uninstall", "-k", "--user", "0", "com.x" },
    new[] { "pm", "disable-user", "--user", "0", "com.x" },
    new[] { "pm", "hide", "com.x" },
    new[] { "pm", "clear", "com.x" },
    new[] { "pm", "suspend", "com.x" },
};
Check("强力卸载 6 步命令", full.Count == expectedFull.Length && full.Zip(expectedFull).All(p => p.First.SequenceEqual(p.Second)));

// 2. 应用清单
var packages = Apps.List.Select(a => a.Package).ToList();
Check("清单无重复包名", packages.Count == packages.Distinct().Count());
Check("共 42 个应用", Apps.List.Count == 42, Apps.List.Count);
Check("运营商组件 14 个", Apps.List.Count(a => a.Kind == AppKind.Carrier) == 14, Apps.List.Count(a => a.Kind == AppKind.Carrier));
Check("运营商组件分组名", Apps.GroupOf(AppKind.Carrier) == Apps.GroupCarrier);

// 3. 勾选规则
var selection = new Selection();
foreach (var app in Apps.List)
{
    selection.Add(app);
}
selection.SelectAll();
Check("全选 42 项", selection.Count == 42, selection.Count);
selection.SelectNone();
Check("全不选", selection.Count == 0);
selection.Invert();
Check("反选后是 42 项", selection.Count == 42, selection.Count);
selection.Invert();
Check("再反选为 0", selection.Count == 0);
Check("切换勾选的返回值表示切换后的状态", selection.Toggle("com.miui.analytics") && selection.Contains("com.miui.analytics") && !selection.Toggle("com.miui.analytics"));
var custom = new DebloatApp("自定义测试", "com.example.custom", AppKind.Custom, "手动添加", Apps.StepsSimple);
selection.Add(custom);
Check("自定义项可勾选", selection.Set("com.example.custom", true) && selection.Contains("com.example.custom"));
Check("从列表移除自定义项", selection.Remove("com.example.custom") && !selection.Contains("com.example.custom") && selection.Find("com.example.custom") is null);

var storePath = Path.Combine(Path.GetTempPath(), "debloat_custom_" + Guid.NewGuid().ToString("N") + ".json");
CustomStore.Save(storePath, new[] { new CustomEntry("汽水音乐", "com.luna.music", "手动添加") });
var saved = CustomStore.Load(storePath);
Check("自定义应用可保存并读回", saved.Count == 1 && saved[0].Name == "汽水音乐" && saved[0].Package == "com.luna.music");
Check("读取不存在的文件返回空列表", CustomStore.Load(storePath + ".missing").Count == 0);
File.Delete(storePath);
var badStorePath = Path.Combine(Path.GetTempPath(), "debloat_custom_bad_" + Guid.NewGuid().ToString("N") + ".json");
File.WriteAllText(
    badStorePath,
    "{\"Apps\":[{\"Name\":\"正常\",\"Package\":\"com.example.ok\",\"Note\":\"\"}," +
    "{\"Name\":\"非法\",\"Package\":\"com.x; reboot\",\"Note\":\"\"}]}");
var filtered = CustomStore.Load(badStorePath);
Check("加载时过滤非法包名", filtered.Count == 1 && filtered[0].Package == "com.example.ok", filtered.Count);
File.Delete(badStorePath);

// 4. adb
var adb = new AdbClient(null, new[] { python, fakeAdb });
var ct = CancellationToken.None;
var devices = await adb.ListDevicesAsync(ct);
Check("识别到模拟设备", devices.Count == 1 && devices[0].Serial == "FAKE123" && devices[0].State == "device", devices);
adb.Serial = "FAKE123";
var info = await adb.DeviceInfoAsync(ct);
Check("读出设备信息", info.GetValueOrDefault("型号") == "M2012K11AC" && info.GetValueOrDefault("安卓版本") == "12", info);
var states = await adb.GetPackageStatesAsync(packages, ct);
Check("已安装", states["com.miui.analytics"] == PackageState.Installed, states["com.miui.analytics"]);
Check("已停用", states["com.xiaomi.joyose"] == PackageState.Disabled);
Check("已卸载可恢复", states["com.android.email"] == PackageState.Removed);
Check("设备上没有", states["com.nearme.instant.platform"] == PackageState.Absent);

const string wifiIp = "192.168.1.8";
const string wifi = "192.168.1.8:37121";
var pairHost = wifiIp + ":41235";
Check("未配对时连接失败", !(await adb.ConnectAsync(wifi, ct)).Ok);
Check("配对码错误时失败", !(await adb.PairAsync(pairHost, "000000", ct)).Ok);
Check("配对成功", (await adb.PairAsync(pairHost, "123456", ct)).Ok);
Check("配对后连接成功", (await adb.ConnectAsync(wifi, ct)).Ok);
Check("设备列表里出现 Wi-Fi 设备", (await adb.ListDevicesAsync(ct)).Any(d => d.Serial == wifi && d.State == "device"));

// 5. 卸载（普通模式，通过 Wi-Fi 设备）
adb.Serial = wifi;
var logs = new List<string>();
void Log(string message, string? tag) => logs.Add(message);

var browser = Apps.List.Single(a => a.Package == "com.android.browser");
var email = Apps.List.Single(a => a.Package == "com.android.email");
var result = await Operations.UninstallAsync(adb, new[] { browser, email }, false, null, ct, Log);
Check("卸载后已从设备移除", !Installed().Contains("com.android.browser"), Installed());
Check("命令发给了 Wi-Fi 设备", State().RootElement.GetProperty("last_serial").GetString() == wifi);
Check("卸载结果统计", result.Ok == 1 && result.Done == 2 && !result.Cancelled, result);
Check("日志里有统计行", logs.Any(l => l.StartsWith("卸载结束：1/2 个应用处理成功")), logs.Last());
Check("未安装的应用报失败", logs.Any(l => l.Contains("[失败] 邮件：Failure [not installed for 0]")));
Check("日志里有执行的命令", logs.Any(l => l.Contains("adb shell pm uninstall --user 0 com.android.browser")));

// 5.1 卸载前自动备份 APK
var backupRoot = Path.Combine(Path.GetTempPath(), "debloat_backup_" + Guid.NewGuid().ToString("N"));
logs.Clear();
result = await Operations.UninstallAsync(adb, new[] { browser }, false, backupRoot, ct, Log);
var backedUp = Directory.Exists(backupRoot)
    ? Directory.GetFiles(backupRoot, "base.apk", SearchOption.AllDirectories)
    : Array.Empty<string>();
Check("卸载前备份 APK", backedUp.Length == 1 && new FileInfo(backedUp[0]).Length > 0, backupRoot);
Check("备份日志", logs.Any(l => l.Contains("已备份到")), logs.Last());
Directory.Delete(backupRoot, true);

// 6. 卸载（强力模式）
logs.Clear();
var joyose = Apps.List.Single(a => a.Package == "com.xiaomi.joyose");
result = await Operations.UninstallAsync(adb, new[] { joyose }, true, null, ct, Log);
var strongLog = string.Join("\n", logs);
Check(
    "强力模式输出 6 步",
    Apps.StepNames.Values.All(name => strongLog.Contains(name + " >")),
    strongLog);
Check("强力模式卸载成功", result.Ok == 1 && !Installed().Contains("com.xiaomi.joyose"));

// 6.1 系统拒绝 PM 卸载时，自动用 app_process 兜底
logs.Clear();
var hybrid = Apps.List.Single(a => a.Package == "com.miui.hybrid");
result = await Operations.UninstallAsync(adb, new[] { hybrid }, false, null, ct, Log);
Check("兜底卸载成功", result.Ok == 1 && !Installed().Contains("com.miui.hybrid"), result);
Check("日志说明规则 1 被拒后走了规则 2", logs.Any(l => l.Contains("规则 1 被系统拒绝")), logs.LastOrDefault());
Check("日志里有规则 2 的执行过程", logs.Any(l => l.Contains("[规则 2]")), logs.LastOrDefault());
Check(
    "兜底后手机上的 dex 已删除",
    StateArray("pushed").Length == 0 && StateArray("removed").Any(p => p.EndsWith(".dex", StringComparison.Ordinal)),
    string.Join(",", StateArray("removed")));
var badFallback = new UninstallFallback(adb, Log);
var badFallbackResult = await badFallback.TryUninstallAsync("com.x; reboot", ct);
Check("规则 2 拒绝非法包名", !badFallbackResult.Success && badFallbackResult.Output.Contains("非法包名"), badFallbackResult);
await badFallback.CleanupAsync();

// 7. 恢复
logs.Clear();
result = await Operations.RestoreAsync(adb, new[] { browser, email }, ct, Log);
Check("恢复后重新安装", Installed().Contains("com.android.browser") && Installed().Contains("com.android.email"), Installed());
Check("恢复结果统计", result.Ok == 2 && logs.Any(l => l.StartsWith("恢复结束：2/2 个应用处理成功")), logs.Last());

// 8. 取消
using (var cancelled = new CancellationTokenSource())
{
    cancelled.Cancel();
    logs.Clear();
    result = await Operations.UninstallAsync(adb, new[] { browser }, false, null, cancelled.Token, Log);
    Check("取消后不做改动", result.Cancelled && Installed().Contains("com.android.browser"), result);
    Check("取消后仍输出统计", logs.Any(l => l.StartsWith("卸载已取消")), logs.Last());
}

// 9. 断开连接
Check("断开连接", (await adb.DisconnectAsync(wifi, ct)).Ok);
Check("断开后从设备列表消失", !(await adb.ListDevicesAsync(ct)).Any(d => d.Serial == wifi));
Check("断开未连接的地址返回失败", !(await adb.DisconnectAsync(wifi, ct)).Ok);

// 10. 格式检查
Check("包名格式", Rules.PackageName.IsMatch("com.example.app_1") && !Rules.PackageName.IsMatch("bad name") && !Rules.PackageName.IsMatch("com.1a"));
Check(
    "地址格式",
    Rules.HostAndPort.IsMatch("192.168.1.8:37121") && !Rules.HostAndPort.IsMatch("192.168.1.8") && !Rules.HostAndPort.IsMatch("a:b"));
Check("配对码格式", Rules.PairCode.IsMatch("012345") && !Rules.PairCode.IsMatch("12345") && !Rules.PairCode.IsMatch("abcdef"));
Check("成功判定 Success", AdbClient.IsSuccess("Success"));
Check("成功判定 install-existing", AdbClient.IsSuccess("Package com.x installed for user: 0"));
Check("成功判定 enable", AdbClient.IsSuccess("Package com.x new state: enabled"));
Check("失败判定 Failure", !AdbClient.IsSuccess("Failure [not installed for 0]"));
Check("失败判定 异常", !AdbClient.IsSuccess("java.lang.SecurityException: Cannot disable system packages."));
Check(
    "识别 HyperOS 卸载锁",
    UninstallFallback.IsRomLocked("java.lang.SecurityException: only root can delete system app for a particular user"));
Check("普通失败不触发兜底", !UninstallFallback.IsRomLocked("Failure [not installed for 0]"));
Check("通用删除错误不触发兜底", !UninstallFallback.IsRomLocked("Failure [DELETE_FAILED_INTERNAL_ERROR]"));
const string hybridDump =
    "Packages:\n  Package [com.miui.hybrid] (1):\n    versionCode=13220001 minSdk=28\n\n" +
    "Hidden system packages:\n  Package [com.miui.hybrid] (2):\n    versionCode=13070353";
Check("优先读当前安装的版本号", UninstallFallback.ParseVersionCode(hybridDump, "com.miui.hybrid") == 13220001);
Check("读不到版本号时返回空", UninstallFallback.ParseVersionCode("no such package", "com.miui.hybrid") is null);
using (var dex = typeof(UninstallFallback).Assembly.GetManifestResourceStream(UninstallFallback.DexResourceName))
{
    Check("内置卸载 dex", dex is not null && dex.Length > 0);
}

// 11. adb 不可用时给出明确错误
try
{
    await new AdbClient(null, new[] { Path.Combine(Path.GetTempPath(), "not_exist_adb.exe") }).ListDevicesAsync(ct);
    Check("adb 缺失时报错", false);
}
catch (AdbException exc)
{
    Check("adb 缺失时报错", exc.Message.Contains("无法启动 adb"), exc.Message);
}

try
{
    await new AdbClient(null).ListDevicesAsync(ct);
    Check("找不到 adb 时报错", false);
}
catch (AdbException exc)
{
    Check("找不到 adb 时报错", exc.Message.Contains("找不到 adb"), exc.Message);
}

Console.WriteLine();
Console.WriteLine($"结果：{failures} 项失败（共 {total} 项）");
return failures == 0 ? 0 : 1;
