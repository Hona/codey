using OpenCode.Companion.Infrastructure;

namespace OpenCode.Companion.Features.Handy;

internal sealed class HandyTranscription(AppConfig config, CancellationToken cancellationToken)
{
    public async Task<bool> StartAsync()
    {
        var result = await ToggleAsync();
        return result.ExitCode == 0;
    }

    public async Task<bool> StopAsync()
    {
        var result = await ToggleAsync();
        return result.ExitCode == 0;
    }

    private Task<ProcessResult> ToggleAsync()
    {
        return ProcessRunner.RunAsync(
            config.HandyCommand,
            ["--toggle-transcription"],
            TimeSpan.FromSeconds(10),
            cancellationToken);
    }
}
