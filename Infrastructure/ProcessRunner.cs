using System.Diagnostics;
using System.Text;

namespace OpenCode.Companion.Infrastructure;

internal static class ProcessRunner
{
    public static async Task<ProcessResult> RunAsync(
        string command,
        IReadOnlyList<string> args,
        TimeSpan timeout,
        CancellationToken cancellationToken,
        string? logPrefix = null,
        Action<string>? onOutputLine = null,
        Action<string>? onErrorLine = null)
    {
        var resolved = CommandResolver.Resolve(command);
        var start = BuildStartInfo(resolved, args);
        SetDefaultEnvironment(start);
        var output = new StringBuilder();
        var error = new StringBuilder();
        var gate = new object();
        var logPath = PersistentLog.Start(logPrefix, resolved, args, start);

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        linked.CancelAfter(timeout);

        using var process = new Process { StartInfo = start, EnableRaisingEvents = true };
        process.OutputDataReceived += (_, e) =>
        {
            if (e.Data is null) return;
            lock (gate) output.AppendLine(e.Data);
            PersistentLog.Line(logPath, "stdout", e.Data);
            onOutputLine?.Invoke(e.Data);
        };
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is null) return;
            lock (gate) error.AppendLine(e.Data);
            PersistentLog.Line(logPath, "stderr", e.Data);
            onErrorLine?.Invoke(e.Data);
        };

        try
        {
            process.Start();
            PersistentLog.Line(logPath, "process", $"started pid={process.Id}");
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            await process.WaitForExitAsync(linked.Token);
            PersistentLog.Line(logPath, "process", $"exited code={process.ExitCode}");
            lock (gate)
            {
                return new ProcessResult(process.ExitCode, output.ToString(), error.ToString(), false, logPath);
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            TryKill(process);
            PersistentLog.Line(logPath, "process", "timed out");
            lock (gate)
            {
                return new ProcessResult(-1, output.ToString(), error.ToString(), true, logPath);
            }
        }
        catch (Exception ex)
        {
            PersistentLog.Line(logPath, "process", "failed: " + ex.Message);
            lock (gate)
            {
                return new ProcessResult(-1, output.ToString(), ex.Message, false, logPath);
            }
        }
    }

    private static ProcessStartInfo BuildStartInfo(string resolved, IReadOnlyList<string> args)
    {
        var extension = Path.GetExtension(resolved).ToLowerInvariant();
        if (extension is ".cmd" or ".bat")
        {
            var psi = BaseStartInfo(Environment.GetEnvironmentVariable("COMSPEC") ?? "cmd.exe");
            psi.ArgumentList.Add("/d");
            psi.ArgumentList.Add("/s");
            psi.ArgumentList.Add("/c");
            psi.ArgumentList.Add(QuoteForCmd(resolved, args));
            return psi;
        }

        var start = BaseStartInfo(resolved);
        foreach (var arg in args) start.ArgumentList.Add(arg);
        return start;
    }

    private static ProcessStartInfo BaseStartInfo(string fileName)
    {
        return new ProcessStartInfo
        {
            FileName = fileName,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
    }

    public static void SetDefaultEnvironment(ProcessStartInfo start)
    {
        SetIfMissing(start, "OPENCODE_CLIENT", "companion");
        SetIfMissing(start, "OPENCODE_EXPERIMENTAL_CUSTOMIZE_SKILL", "true");
        SetIfMissing(start, "OPENCODE_EXPERIMENTAL_SCOUT", "true");
    }

    private static void SetIfMissing(ProcessStartInfo start, string name, string value)
    {
        if (!start.Environment.ContainsKey(name) || string.IsNullOrWhiteSpace(start.Environment[name]))
        {
            start.Environment[name] = value;
        }
    }

    private static string QuoteForCmd(string fileName, IReadOnlyList<string> args)
    {
        return "\"" + string.Join(" ", new[] { fileName }.Concat(args).Select(QuoteCmdArg)) + "\"";
    }

    private static string QuoteCmdArg(string arg)
    {
        return "\"" + arg.Replace("\"", "\\\"") + "\"";
    }

    private static void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
        catch
        {
            // Best effort cleanup only.
        }
    }
}
