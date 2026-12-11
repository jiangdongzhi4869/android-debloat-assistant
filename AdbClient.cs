using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace DebloatAssistant;

public sealed class AdbException : Exception
{
    public AdbException(string message) : base(message)
    {
    }
}

public sealed record AdbResult(int ExitCode, string Output);

public enum PackageState
{
    Installed,
    Disabled,
    Removed,
    Absent,
    Unknown,
}

public static class PackageStateText
{
    public static string Of(PackageState state) => state switch
    {
        PackageState.Installed => "已安装",
        PackageState.Disabled => "已停用",
        PackageState.Removed => "已卸载，可恢复",
        PackageState.Absent => "设备上没有",
        _ => "未检测",
    };
}

/// <summary>
/// adb 命令封装。所有方法都可以在界面线程里 await，不会卡住界面。
/// </summary>
public sealed class AdbClient
{
    private const string AdbFileName = "adb.exe";
    private readonly string[] _prefix;

    public AdbClient(string? adbPath, string[]? commandPrefix = null)
    {
        if (commandPrefix != null)
        {
            _prefix = commandPrefix; // 测试时可以注入一个假的 adb 命令前缀
            AdbPath = commandPrefix.Length > 0 ? commandPrefix[0] : null;
        }
        else
        {
            AdbPath = adbPath;
            _prefix = Array.Empty<string>();
        }
    }

    public string? AdbPath { get; }

    /// <summary>当前选中的设备序列号；为空时不带 "-s"。</summary>
    public string? Serial { get; set; }

    /// <summary>优先用程序同目录的 platform-tools（方便换新版 adb），最后找 PATH。</summary>
    public static string? FindAdb()
    {
        var candidate = Path.Combine(AppContext.BaseDirectory, "platform-tools", AdbFileName);
        if (File.Exists(candidate))
        {
            return candidate;
        }
        var path = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrEmpty(path))
        {
            return null;
        }
        foreach (var dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                candidate = Path.Combine(dir.Trim(), AdbFileName);
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
            catch (ArgumentException)
            {
                // PATH 里有非法路径时跳过
            }
        }
        return null;
    }

    private string[] BuildCommand(string[] args, bool withSerial)
    {
        var cmd = new List<string>();
        if (_prefix.Length > 0)
        {
            cmd.AddRange(_prefix);
        }
        else
        {
            if (AdbPath is null)
            {
                throw new AdbException("找不到 adb.exe。请把 platform-tools 文件夹放到本程序同一目录下。");
            }
            cmd.Add(AdbPath);
        }
        if (withSerial && !string.IsNullOrEmpty(Serial))
        {
            cmd.Add("-s");
            cmd.Add(Serial);
        }
        cmd.AddRange(args);
        return cmd.ToArray();
    }

    /// <summary>对当前选中的设备执行命令。</summary>
    public Task<AdbResult> RunAsync(string[] args, int timeoutMs = 60_000, CancellationToken ct = default) =>
        ExecAsync(args, true, timeoutMs, ct);

    /// <summary>不指定设备、在电脑本机执行的 adb 命令（pair / connect / disconnect 等）。</summary>
    public Task<AdbResult> RunHostAsync(string[] args, int timeoutMs = 60_000, CancellationToken ct = default) =>
        ExecAsync(args, false, timeoutMs, ct);

    private async Task<AdbResult> ExecAsync(string[] args, bool withSerial, int timeoutMs, CancellationToken ct)
    {
        var cmd = BuildCommand(args, withSerial);
        var psi = new ProcessStartInfo
        {
            FileName = cmd[0],
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var arg in cmd.Skip(1))
        {
            psi.ArgumentList.Add(arg);
        }

        var process = new Process { StartInfo = psi };
        try
        {
            process.Start();
        }
        catch (System.ComponentModel.Win32Exception exc)
        {
            process.Dispose();
            throw new AdbException($"无法启动 adb（{cmd[0]}）：{exc.Message}");
        }

        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutSource.CancelAfter(timeoutMs);
        try
        {
            await process.WaitForExitAsync(timeoutSource.Token);
        }
        catch (OperationCanceledException)
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
                // 进程已经退出
            }
            await Task.WhenAll(stdout, stderr);
            process.Dispose();
            ct.ThrowIfCancellationRequested();
            throw new AdbException($"命令超时（{timeoutMs / 1000} 秒）：adb {string.Join(' ', args)}");
        }

        var text = await stdout + await stderr;
        var exitCode = process.ExitCode;
        process.Dispose();
        var lines = text.Split('\n')
            .Select(line => line.TrimEnd('\r'))
            .Where(line => !line.StartsWith("* daemon", StringComparison.Ordinal));
        return new AdbResult(exitCode, string.Join("\n", lines).Trim());
    }

    /// <summary>adb 输出里出现 Success 才算成功。</summary>
    public static bool IsSuccess(string output)
    {
        if (string.IsNullOrWhiteSpace(output))
        {
            return false;
        }
        if (output.Contains("Failure", StringComparison.OrdinalIgnoreCase) ||
            output.Contains("Error", StringComparison.OrdinalIgnoreCase) ||
            output.Contains("Exception", StringComparison.OrdinalIgnoreCase) ||
            output.Contains("denied", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        // 不同命令的成功提示不一样：uninstall=Success、install-existing=installed for user、enable/disable=new state、hide/suspend=new ... state
        return output.Contains("success", StringComparison.OrdinalIgnoreCase)
               || output.Contains("installed for user", StringComparison.OrdinalIgnoreCase)
               || output.Contains("new state:", StringComparison.OrdinalIgnoreCase)
               || output.Contains("new hidden state:", StringComparison.OrdinalIgnoreCase)
               || output.Contains("new suspended state:", StringComparison.OrdinalIgnoreCase);
    }

    public async Task<List<(string Serial, string State)>> ListDevicesAsync(CancellationToken ct = default)
    {
        var (_, output) = await RunHostAsync(new[] { "devices" }, 30_000, ct);
        var devices = new List<(string, string)>();
        foreach (var line in output.Split('\n').Skip(1))
        {
            var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2)
            {
                devices.Add((parts[0], parts[1]));
            }
        }
        return devices;
    }

    public async Task<Dictionary<string, string>> DeviceInfoAsync(CancellationToken ct = default)
    {
        (string Prop, string Label)[] props =
        {
            ("ro.product.brand", "品牌"),
            ("ro.product.model", "型号"),
            ("ro.build.version.release", "安卓版本"),
            ("ro.build.version.incremental", "系统版本号"),
        };
        var info = new Dictionary<string, string>();
        foreach (var (prop, label) in props)
        {
            var (_, output) = await RunAsync(new[] { "shell", "getprop", prop }, 15_000, ct);
            info[label] = output.Trim();
        }
        return info;
    }

    private async Task<HashSet<string>> PackageSetAsync(string[] flags, CancellationToken ct)
    {
        var attempts = new[] { new[] { "--user", "0" }, Array.Empty<string>() };
        foreach (var extra in attempts)
        {
            var args = new[] { "shell", "pm", "list", "packages" }.Concat(flags).Concat(extra).ToArray();
            var (_, output) = await RunAsync(args, 60_000, ct);
            var lower = output.ToLowerInvariant();
            if (lower.Contains("unknown option") || lower.Contains("unknown command") || lower.StartsWith("error"))
            {
                continue; // 老系统不支持 --user 参数
            }
            return output.Split('\n')
                .Where(line => line.StartsWith("package:", StringComparison.Ordinal))
                .Select(line => line.Substring("package:".Length).Trim())
                .ToHashSet(StringComparer.Ordinal);
        }
        return new HashSet<string>(StringComparer.Ordinal);
    }

    public async Task<Dictionary<string, PackageState>> GetPackageStatesAsync(
        IEnumerable<string> packages, CancellationToken ct = default)
    {
        var installed = await PackageSetAsync(Array.Empty<string>(), ct);
        var known = await PackageSetAsync(new[] { "-u" }, ct);
        var disabled = await PackageSetAsync(new[] { "-d" }, ct);
        var states = new Dictionary<string, PackageState>(StringComparer.Ordinal);
        foreach (var package in packages)
        {
            if (installed.Contains(package))
            {
                states[package] = disabled.Contains(package) ? PackageState.Disabled : PackageState.Installed;
            }
            else if (known.Contains(package))
            {
                states[package] = PackageState.Removed;
            }
            else
            {
                states[package] = PackageState.Absent;
            }
        }
        return states;
    }

    /// <summary>无线调试配对。返回 (是否成功, adb 的输出)。</summary>
    public async Task<(bool Ok, string Output)> PairAsync(string host, string code, CancellationToken ct = default)
    {
        var (_, output) = await RunHostAsync(new[] { "pair", host, code }, 40_000, ct);
        return (output.Contains("successfully paired", StringComparison.OrdinalIgnoreCase), output);
    }

    /// <summary>
    /// 无线调试连接。返回 (是否成功, adb 的输出)。
    /// 连接失败时系统返回的是本地化文字，而且 adb 的退出码仍然是 0，
    /// 所以只能按输出里有没有 "connected to" 来判断。
    /// </summary>
    public async Task<(bool Ok, string Output)> ConnectAsync(string host, CancellationToken ct = default)
    {
        var (_, output) = await RunHostAsync(new[] { "connect", host }, 40_000, ct);
        return (output.Contains("connected to", StringComparison.OrdinalIgnoreCase), output);
    }

    public async Task<(bool Ok, string Output)> DisconnectAsync(string host, CancellationToken ct = default)
    {
        var (_, output) = await RunHostAsync(new[] { "disconnect", host }, 20_000, ct);
        var lower = output.ToLowerInvariant();
        return (lower.StartsWith("disconnected", StringComparison.Ordinal) && !lower.Contains("nothing"), output);
    }
}

public static class Rules
{
    public static readonly Regex PackageName =
        new("^[A-Za-z][A-Za-z0-9_]*(\\.[A-Za-z][A-Za-z0-9_]*)+$", RegexOptions.Compiled);

    public static readonly Regex HostAndPort = new("^[A-Za-z0-9.\\-]+:\\d{1,5}$", RegexOptions.Compiled);

    public static readonly Regex PairCode = new("^\\d{6}$", RegexOptions.Compiled);
}
