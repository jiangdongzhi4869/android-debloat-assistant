using System.IO;
using System.Text.RegularExpressions;

namespace DebloatAssistant.Core;

/// <summary>
/// HyperOS 4 起会拒绝 shell 的 pm uninstall，提示 only root can delete system app。
/// 这时把内置的小 dex 推到 /data/local/tmp，用 app_process 以 shell 身份直接调用
/// IPackageManager.deletePackageAsUser。用完默认删除手机上的临时文件。
/// </summary>
public sealed class UninstallFallback
{
    /// <summary>嵌入到程序集里的 dex 资源名（见 csproj 的 LogicalName）。</summary>
    public const string DexResourceName = "DebloatAssistant.Assets.UninstallHelper.dex";

    private const string EntryClass = "PackageUninstaller";
    private const int UserId = 0;

    private static readonly Regex VersionCodePattern = new(@"versionCode=(\d+)", RegexOptions.Compiled);

    private readonly AdbClient _adb;
    private readonly Action<string, string?> _log;
    private string? _localDex;
    private string? _remoteDex;

    public UninstallFallback(AdbClient adb, Action<string, string?> log)
    {
        _adb = adb;
        _log = log;
    }

    /// <summary>只有系统级的拒绝才值得试 app_process；普通失败（比如没装）不算。</summary>
    public static bool IsRomLocked(string output) =>
        output.Contains("only root can delete system app", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 从 dumpsys package 的输出里读出当前安装的版本号。
    /// 输出里可能出现两段同名包：「Packages」是当前生效的，「Hidden system packages」是隐藏的系统副本，
    /// 优先取前一段。
    /// </summary>
    public static int? ParseVersionCode(string dumpsys, string packageName)
    {
        var hiddenIndex = dumpsys.IndexOf("Hidden system packages:", StringComparison.OrdinalIgnoreCase);
        var active = hiddenIndex >= 0 ? dumpsys[..hiddenIndex] : dumpsys;
        foreach (var text in new[] { active, dumpsys })
        {
            var index = text.IndexOf("Package [" + packageName + "]", StringComparison.OrdinalIgnoreCase);
            if (index < 0)
            {
                continue;
            }
            var match = VersionCodePattern.Match(text[index..]);
            if (match.Success && int.TryParse(match.Groups[1].Value, out var code) && code >= 0)
            {
                return code;
            }
        }
        return null;
    }

    /// <summary>用 app_process 卸载一个包；返回 (是否成功, 最后一条输出)。</summary>
    public async Task<(bool Success, string Output)> TryUninstallAsync(string packageName, CancellationToken ct)
    {
        // 包名会拼进设备端 shell 命令，这里再挡一道
        if (!Rules.PackageName.IsMatch(packageName))
        {
            return (false, "非法包名，已拒绝执行");
        }

        try
        {
            if (!await IsInstalledAsync(packageName, ct))
            {
                return (true, "包已经不在了");
            }

            _log("    规则 1 被系统拒绝，自动改用规则 2：app_process 直连 PackageManager", "warn");
            var dump = await _adb.RunAsync(new[] { "shell", "dumpsys", "package", packageName }, 60_000, ct);
            var versionCode = ParseVersionCode(dump.Output, packageName);
            if (versionCode is null)
            {
                return (false, "读不到版本号，兜底未执行");
            }
            if (!await EnsureDexAsync(ct))
            {
                return (false, "卸载组件推送失败");
            }

            // 参数顺序和 dex 里的 PackageUninstaller 对应：包名、用户、版本号。
            // 2>&1 让 app_process 的报错也能被 adb 读回来。
            var command =
                $"CLASSPATH={_remoteDex} app_process /system/bin {EntryClass} " +
                $"{packageName} {UserId} {versionCode.Value} 2>&1";
            var (_, output) = await _adb.RunAsync(new[] { "shell", command }, 60_000, ct);
            _log($"    [规则 2] adb shell {command}\n    {output}", null);
            if (!output.Contains("DELETE_REQUESTED", StringComparison.Ordinal))
            {
                return (false, output.Trim());
            }

            // 删除是异步的，最多等 6 秒确认真的从用户空间消失。
            for (var attempt = 0; attempt < 12; attempt++)
            {
                if (!await IsInstalledAsync(packageName, ct))
                {
                    _log($"    [规则 2] {packageName} 已卸载", "ok");
                    return (true, "Success (app_process)");
                }
                await Task.Delay(500, ct);
            }
            return (false, "请求已提交，但应用仍在");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exc)
        {
            _log("    [规则 2] 出错：" + exc.Message, "warn");
            return (false, "兜底出错：" + exc.Message);
        }
    }

    /// <summary>删除手机上的 dex 和本机临时文件；取消或失败时同样执行。</summary>
    public async Task CleanupAsync()
    {
        try
        {
            if (_remoteDex is not null)
            {
                await _adb.RunAsync(new[] { "shell", "rm", "-f", _remoteDex }, 15_000, CancellationToken.None);
                _log($"    [规则 2] 已删除手机上的临时文件 {_remoteDex}", null);
            }
        }
        catch
        {
            // 清理失败不影响卸载结果
        }
        finally
        {
            if (_localDex is not null)
            {
                try
                {
                    File.Delete(_localDex);
                }
                catch
                {
                    // 临时文件删不掉也不影响
                }
            }
            _localDex = null;
            _remoteDex = null;
        }
    }

    private async Task<bool> IsInstalledAsync(string packageName, CancellationToken ct)
    {
        var (_, output) = await _adb.RunAsync(new[] { "shell", "pm", "list", "packages", packageName }, 30_000, ct);
        return output.Split('\n').Any(line => line.Trim() == "package:" + packageName);
    }

    /// <summary>第一次需要时把 dex 写到本机临时文件并推到手机，一次卸载流程只推一次。</summary>
    private async Task<bool> EnsureDexAsync(CancellationToken ct)
    {
        if (_remoteDex is not null)
        {
            return true;
        }

        var local = Path.Combine(
            Path.GetTempPath(), "debloat_uninstall_" + Guid.NewGuid().ToString("N") + ".dex");
        try
        {
            await using (var resource = typeof(UninstallFallback).Assembly.GetManifestResourceStream(DexResourceName))
            {
                if (resource is null)
                {
                    _log("    [规则 2] 程序里缺少卸载组件，跳过", "warn");
                    return false;
                }
                await using var file = File.Create(local);
                await resource.CopyToAsync(file, ct);
            }

            var remote = "/data/local/tmp/debloat_helper_" +
                Guid.NewGuid().ToString("N")[..8] + ".dex";
            var (code, output) = await _adb.RunAsync(new[] { "push", local, remote }, 60_000, ct);
            _log($"    [规则 2] adb push {local} {remote}\n    {output}", null);
            if (code != 0 || output.Contains("error", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            _localDex = local;
            _remoteDex = remote;
            return true;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exc)
        {
            _log("    [规则 2] 推送卸载组件出错：" + exc.Message, "warn");
            return false;
        }
        finally
        {
            if (_remoteDex is null && File.Exists(local))
            {
                try
                {
                    File.Delete(local);
                }
                catch
                {
                    // 临时文件删不掉也不影响
                }
            }
        }
    }
}
