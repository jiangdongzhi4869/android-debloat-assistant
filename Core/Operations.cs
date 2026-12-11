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

    public static Task<OperationResult> UninstallAsync(
        AdbClient adb, IReadOnlyList<DebloatApp> apps, bool strong, CancellationToken ct, Action<string, string?> log) =>
        RunAsync(
            apps,
            app => strong ? Apps.StepsFull : app.Steps,
            "卸载",
            async (app, step) =>
            {
                var anySuccess = false;
                var lastOutput = "";
                foreach (var command in Apps.StepCommands(step, app.Package))
                {
                    var (success, output) = await ShellAsync(adb, command, ct);
                    anySuccess |= success;
                    lastOutput = output;
                    log($"    {Apps.StepNames[step]} > adb shell {string.Join(' ', command)}\n    {output}", null);
                }
                return (anySuccess, lastOutput);
            },
            ct,
            log);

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
        Action<string, string?> log)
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
