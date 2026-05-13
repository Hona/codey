namespace OpenCode.Companion.Infrastructure;

internal static class CommandResolver
{
    public static string Resolve(string command)
    {
        command = Environment.ExpandEnvironmentVariables(command.Trim());
        if (Path.IsPathRooted(command) || command.Contains(Path.DirectorySeparatorChar) || command.Contains(Path.AltDirectorySeparatorChar))
        {
            return command.Trim('"');
        }

        var path = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        var dirs = path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var extensions = new[] { ".exe", ".cmd", ".bat", "" };

        foreach (var ext in extensions)
        {
            foreach (var dir in dirs)
            {
                var candidate = Path.Combine(dir, command + ext);
                if (File.Exists(candidate)) return candidate;
            }
        }

        return command;
    }
}
