using System.IO;

namespace DebloatAssistant.Core;

public sealed record OperationResult(int Ok, int Done, int Total, bool Cancelled);

/// <summary>
/// 卸载和恢复的实际执行过程。不依赖界面；log 负责输出，第二个值是颜色标记：
/// "cmd"、"ok"、"err"、"warn" 或 null。
/// </summary>
public static class Operations
{
    /// <summary>执行一条 adb shell 命令。取消时原样抛出，其他异常转成文字结果。</summary>
    private static async Task<(bool Success, string Output)> ShellAsync(
        AdbClient adb, string[] command, CancellationToken ct)
    {
        try
        {
            var (_, output) = await adb.RunAsync(new[] { "shell" }.Concat(command).ToArray(), 60_000, ct);
            return (AdbClient.IsSuccess(output), output.Length > 0 ? output : "(无输出)");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exc)
        {
            return (false, "执行出错：" + exc.Message);
        }
    }

    public static async Task<OperationResult> UninstallAsync(
        AdbClient adb, IReadOnlyList<DebloatApp> apps, bool strong, string? backupRoot,
        CancellationToken ct, Action<string, string?> log)
    {
        var runDir = backupRoot is null
            ? null
            : Path.Combine(backupRoot, DateTime.Now.ToString("yyyyMMdd_HHmmss"));
        var fallback = new UninstallFallback(adb, log);
        var fallbackTried = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            return await RunAsync(
                apps,
                app => strong ? Apps.StepsFull : app.Steps,
                "卸载",
                async (app, step) =>
                {
                    var anySuccess = false;
                    var lastOutput = "";
                    var romLocked = false;
                    foreach (var command in Apps.StepCommands(step, app.Package))
                    {
                        var (success, output) = await ShellAsync(adb, command, ct);
                        anySuccess |= success;
                        lastOutput = output;
                        romLocked |= UninstallFallback.IsRomLocked(output);
                        log($"    [规则 1] {Apps.StepNames[step]} > adb shell {string.Join(' ', command)}\n    {output}", null);
                        if (step == "uninstall_updates" &&
                            output.Contains("unknown command", StringComparison.OrdinalIgnoreCase))
                        {
                            log("    移除更新 > 当前系统不支持，已跳过", "warn");
                        }
                    }
                    // 系统明确拒绝时，用 app_process 兜底；每个应用只试一次。
                    if (romLocked && fallbackTried.Add(app.Package))
                    {
                        var (success, output) = await fallback.TryUninstallAsync(app.Package, ct);
                        anySuccess |= success;
                        lastOutput = output;
                    }
                    return (anySuccess, lastOutput);
                },
                ct,
                log,
                runDir is null ? null : app => BackupAppAsync(adb, app, runDir, ct, log));
        }
        finally
        {
            await fallback.CleanupAsync();
        }
    }

    /// <summary>
    /// 卸载前把 APK（含 split）拉到 runDir\包名 下。失败只记日志，不影响卸载。
    /// </summary>
    private static async Task BackupAppAsync(
        AdbClient adb, DebloatApp app, string runDir, CancellationToken ct, Action<string, string?> log)
    {
        try
        {
            var result = await adb.RunAsync(new[] { "shell", "pm", "path", app.Package }, 30_000, ct);
            var paths = result.Output
                .Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Select(line => line.Trim())
                .Where(line => line.StartsWith("package:", StringComparison.Ordinal))
                .Select(line => line["package:".Length..].Trim())
                .Where(path => path.Length > 0)
                .ToList();
            if (paths.Count == 0)
            {
                log("    备份 > 读不到 APK 路径，跳过备份", "warn");
                return;
            }

            var packageDir = Path.Combine(runDir, app.Package);
            Directory.CreateDirectory(packageDir);
            var pulled = 0;
            foreach (var remote in paths)
            {
                var name = Path.GetFileName(remote);
                if (string.IsNullOrWhiteSpace(name))
                {
                    name = "app.apk";
                }
                var local = Path.Combine(packageDir, name);
                var (code, output) = await adb.RunAsync(new[] { "pull", remote, local }, 600_000, ct);
                if (code == 0 && File.Exists(local))
                {
                    pulled++;
                    log($"    备份 > {name}（{new FileInfo(local).Length / 1024} KB）", null);
                }
                else
                {
                    log($"    备份失败 > {remote}\n    {output}", "warn");
                }
            }

            if (pulled == 0)
            {
                return;
            }
            File.WriteAllText(
                Path.Combine(packageDir, "info.txt"),
                $"名称：{app.Name}\r\n包名：{app.Package}\r\n时间：{DateTime.Now:yyyy-MM-dd HH:mm:ss}\r\n");
            log($"    已备份到 {packageDir}", "ok");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exc)
        {
            log("    备份出错：" + exc.Message, "warn");
        }
    }

    public static Task<OperationResult> RestoreAsync(
        AdbClient adb, IReadOnlyList<DebloatApp> apps, CancellationToken ct, Action<string, string?> log) =>
        RunAsync(
            apps,
            _ => new[] { "restore" },
            "恢复",
            async (app, _step) =>
            {
                var anySuccess = false;
                var lastOutput = "";
                foreach (var planned in Apps.RestoreCommands(app.Package))
                {
                    var command = planned;
                    var (success, output) = await ShellAsync(adb, command, ct);
                    if (output.Contains("unknown command", StringComparison.OrdinalIgnoreCase))
                    {
                        // 老系统没有 "cmd package"，改用 pm
                        command = new[] { "pm", "install-existing", "--user", "0", app.Package };
                        (success, output) = await ShellAsync(adb, command, ct);
                    }
                    anySuccess |= success;
                    lastOutput = output;
                    log($"    恢复 > adb shell {string.Join(' ', command)}\n    {output}", null);
                }
                return (anySuccess, lastOutput);
            },
            ct,
            log);

    /// <summary>
    /// 逐个应用执行。每个应用返回 (是否有一步成功, 最后一条输出)。
    /// 点了取消时立刻停下，并照常输出统计。
    /// </summary>
    private static async Task<OperationResult> RunAsync(
        IReadOnlyList<DebloatApp> apps,
        Func<DebloatApp, IEnumerable<string>> stepsOf,
        string actionName,
        Func<DebloatApp, string, Task<(bool Success, string LastOutput)>> runSteps,
        CancellationToken ct,
        Action<string, string?> log,
        Func<DebloatApp, Task>? beforeApp = null)
    {
        int ok = 0, done = 0;
        var cancelled = false;
        try
        {
            for (var index = 0; index < apps.Count; index++)
            {
                ct.ThrowIfCancellationRequested();
                var app = apps[index];
                log($"［{index + 1}/{apps.Count}］{app.Name}（{app.Package}）", "cmd");
                if (beforeApp is not null)
                {
                    await beforeApp(app);
                }
                var anySuccess = false;
                var lastOutput = "";
                foreach (var step in stepsOf(app))
                {
                    var (success, output) = await runSteps(app, step);
                    anySuccess |= success;
                    lastOutput = output;
                }

                done++;
                if (anySuccess)
                {
                    ok++;
                    log($"    [成功] {app.Name}", "ok");
                }
                else
                {
                    log($"    [失败] {app.Name}：{lastOutput}", "err");
                }
            }
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
            log($"已取消，后面的 {apps.Count - done} 个应用没有处理。", "warn");
        }

        var summary = cancelled
            ? $"{actionName}已取消：处理了 {done}/{apps.Count} 个应用，其中 {ok} 个成功。"
            : $"{actionName}结束：{ok}/{apps.Count} 个应用处理成功。";
        log(summary, ok > 0 ? "ok" : "warn");
        return new OperationResult(ok, done, apps.Count, cancelled);
    }
}
