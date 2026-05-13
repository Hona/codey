namespace OpenCode.Companion.Infrastructure;

internal sealed record AppConfig(
    string HandyCommand,
    string OpenCodeCommand,
    string WorkingDirectory,
    string? Model,
    string Variant,
    string? Agent,
    int OpenCodeTimeoutSeconds,
    int HandyTimeoutSeconds)
{
    public static AppConfig Load()
    {
        return new AppConfig(
            Env("HANDY_PATH", FindHandyCommand()),
            Env("OPENCODE_PATH", "opencode"),
            Env("OPENCODE_COMPANION_DIR", Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)),
            Env("OPENCODE_COMPANION_MODEL", "opencode/kimi-k2.5"),
            Env("OPENCODE_COMPANION_VARIANT", "none"),
            EmptyToNull(Environment.GetEnvironmentVariable("OPENCODE_COMPANION_AGENT")),
            EnvInt("OPENCODE_COMPANION_TIMEOUT_SECONDS", 300),
            EnvInt("HANDY_TIMEOUT_SECONDS", 45));
    }

    private static string Env(string name, string fallback)
    {
        var value = Environment.GetEnvironmentVariable(name);
        return string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();
    }

    private static int EnvInt(string name, int fallback)
    {
        var value = Environment.GetEnvironmentVariable(name);
        return int.TryParse(value, out var parsed) && parsed > 0 ? parsed : fallback;
    }

    private static string? EmptyToNull(string? value)
    {
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    private static string FindHandyCommand()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var candidates = new[]
        {
            Path.Combine(local, "Handy", "handy.exe"),
            Path.Combine(local, "Programs", "Handy", "handy.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Handy", "handy.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Handy", "handy.exe"),
        };

        return candidates.FirstOrDefault(File.Exists) ?? "handy";
    }
}
