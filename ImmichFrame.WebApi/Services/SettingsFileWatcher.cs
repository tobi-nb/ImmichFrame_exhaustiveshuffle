namespace ImmichFrame.WebApi.Services;

/// <summary>
/// File mode: applies changes to the config file while ImmichFrame is running. Polls, because file system
/// events do not reliably reach a container through every kind of mount.
/// </summary>
public class SettingsFileWatcher(SettingsService settingsService) : BackgroundService
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(2);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(PollInterval);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                settingsService.ReloadChangedFile();
            }
        }
        catch (OperationCanceledException)
        {
            // Shutting down.
        }
    }
}
