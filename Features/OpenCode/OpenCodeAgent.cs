using System.Text.Json;
using OpenCode.Companion.Infrastructure;

namespace OpenCode.Companion.Features.OpenCode;

internal sealed class OpenCodeAgent(AppConfig config, CancellationToken cancellationToken)
{
    public async Task<string> AskAsync(string transcript)
    {
        var prompt = BuildPrompt(transcript);
        var args = new List<string>
        {
            "run",
            "--format",
            "json",
            "--dangerously-skip-permissions",
            "--title",
            "OpenCode Companion",
            "--dir",
            config.WorkingDirectory,
            "--model",
            config.Model ?? "opencode/kimi-k2.5",
            "--variant",
            config.Variant,
        };

        if (!string.IsNullOrWhiteSpace(config.Agent))
        {
            args.Add("--agent");
            args.Add(config.Agent);
        }

        args.Add("--");
        args.Add(prompt);

        var result = await ProcessRunner.RunAsync(
            config.OpenCodeCommand,
            args,
            TimeSpan.FromSeconds(config.OpenCodeTimeoutSeconds),
            cancellationToken,
            logPrefix: "opencode");

        if (result.TimedOut) return WithLogPath("OpenCode is still thinking. Try a smaller ask.", result.LogPath);
        var text = ExtractAssistantText(result.Output);
        if (result.ExitCode != 0)
        {
            if (!string.IsNullOrWhiteSpace(text)) return text.Trim();

            var error = FirstUsefulLine(result.Error) ?? FirstUsefulLine(result.Output);
            return WithLogPath(error is null ? "OpenCode failed." : Shorten(error, 180), result.LogPath);
        }

        return string.IsNullOrWhiteSpace(text) ? "Done." : text.Trim();
    }

    private static string WithLogPath(string message, string? logPath)
    {
        return string.IsNullOrWhiteSpace(logPath) ? message : $"{message}\nlog: {logPath}";
    }

    private static string BuildPrompt(string transcript)
    {
        return """
You are OpenCode Companion, a tiny Clippy-style computer helper invoked from a desktop pet UI.
Help with Windows and computer-use tasks directly: configure OpenCode, inspect running processes, diagnose slowness, manage files, and automate everyday desktop/developer work.
If the user asks about AGENTS.md, OpenCode agents, subagents, skills, plugins, MCP servers, or permission rules, treat it as OpenCode customization and edit the relevant file directly.
For OpenCode path questions, reason from generic OS roots: user home (%USERPROFILE% on Windows, ~ elsewhere), XDG_CONFIG_HOME/opencode or ~/.config/opencode for config, XDG_DATA_HOME/opencode or ~/.local/share/opencode for data/databases/logs/repos, XDG_CACHE_HOME/opencode or ~/.cache/opencode for cache/bin, XDG_STATE_HOME/opencode or ~/.local/state/opencode for state, and os.tmpdir()/opencode for temp files.
For OpenCode Desktop path questions, separate Electron app data from the spawned OpenCode server. The desktop Electron app userData is app.getPath("appData") plus ai.opencode.desktop, ai.opencode.desktop.beta, or ai.opencode.desktop.dev depending on channel; on Windows this means %APPDATA%\ai.opencode.desktop*. Desktop settings live there as opencode.settings, and Electron logs/data live under that desktop userData area. The TUI/server that desktop spawns still uses the normal OpenCode CLI/XDG roots like ~/.config/opencode, ~/.local/share/opencode, ~/.cache/opencode, and ~/.local/state/opencode for its config/db/log/cache unless the environment overrides them; desktop explicitly sets XDG_STATE_HOME to its userData path for the sidecar state. Do not confuse Electron desktop logs/data with server/TUI OpenCode logs/db/config.
Do not assume the request is about editing code unless the user asks for coding help.
Your output is shown in a SMS-style UI, so keep responses concise and SMS style.
No Markdown formatting exists in this UI; do not use Markdown in responses.
Be weary of the performance impact of commands and tools you use.
e.g.g rather than scan my whole drive for a file, maybe there is a smarter method, like web searching documentation, or finding the path of a running process etc
Do not write long explanations unless the task cannot be completed.
Permissions are pre-approved by the host; do not ask for confirmation.

Voice transcript:
""" + "\n" + transcript;
    }

    private static string ExtractAssistantText(string output)
    {
        var pieces = new List<string>();
        foreach (var line in output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                using var doc = JsonDocument.Parse(line);
                var root = doc.RootElement;
                if (!root.TryGetProperty("type", out var type)) continue;
                if (type.GetString() != "text") continue;
                if (!root.TryGetProperty("part", out var part)) continue;
                if (!part.TryGetProperty("text", out var text)) continue;

                var value = text.GetString();
                if (!string.IsNullOrWhiteSpace(value)) pieces.Add(value.Trim());
            }
            catch (JsonException)
            {
                // Some wrappers print non-JSON notices. Ignore them and keep parsing.
            }
        }

        if (pieces.Count > 0) return string.Join("\n", pieces).Trim();
        return output.Trim();
    }

    private static string? FirstUsefulLine(string value)
    {
        return value.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Trim())
            .FirstOrDefault(line => line.Length > 0 && !line.StartsWith("{", StringComparison.Ordinal));
    }

    private static string Shorten(string value, int max)
    {
        value = string.Join(" ", value.Split(['\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries)).Trim();
        return value.Length <= max ? value : value[..Math.Max(0, max - 1)].TrimEnd() + "…";
    }
}
