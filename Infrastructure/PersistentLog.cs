using System.Diagnostics;
using System.Text;

namespace OpenCode.Companion.Infrastructure;

internal static class PersistentLog
{
    private static readonly object Gate = new();

    public static string? Start(string? prefix, string command, IReadOnlyList<string> args, ProcessStartInfo start)
    {
        if (string.IsNullOrWhiteSpace(prefix)) return null;

        var dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "OpenCodeCompanion",
            "logs");
        Directory.CreateDirectory(dir);

        var path = Path.Combine(dir, $"{prefix}-{DateTime.Now:yyyyMMdd}.log");
        var env = new[]
        {
            "OPENCODE_CLIENT",
            "OPENCODE_EXPERIMENTAL_CUSTOMIZE_SKILL",
            "OPENCODE_EXPERIMENTAL_SCOUT",
            "OPENCODE_EXPERIMENTAL",
            "OPENCODE_PERMISSION",
            "OPENCODE_COMPANION_MODEL",
            "OPENCODE_COMPANION_VARIANT",
        };

        Append(path, [
            "",
            $"[{DateTimeOffset.Now:O}] process start",
            $"command: {command}",
            $"args: {string.Join(" ", args.Select(QuoteForLog))}",
            $"working-directory: {Environment.CurrentDirectory}",
            ..env.Select(name => $"env.{name}: {(start.Environment.TryGetValue(name, out var value) ? value : "<unset>")}"),
        ]);
        return path;
    }

    public static void Line(string? path, string stream, string line)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        Append(path, [$"[{DateTimeOffset.Now:O}] {stream}: {line}"]);
    }

    private static void Append(string path, IEnumerable<string> lines)
    {
        lock (Gate)
        {
            File.AppendAllLines(path, lines, Encoding.UTF8);
        }
    }

    private static string QuoteForLog(string value)
    {
        return value.Contains(' ') ? '"' + value.Replace("\"", "\\\"") + '"' : value;
    }
}
