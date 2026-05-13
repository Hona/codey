namespace OpenCode.Companion.Infrastructure;

internal sealed record ProcessResult(int ExitCode, string Output, string Error, bool TimedOut, string? LogPath);
