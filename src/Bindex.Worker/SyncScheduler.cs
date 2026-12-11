using Microsoft.Extensions.Options;

namespace Bindex.Worker;

/// <summary>
/// Wakes up on a fixed interval and runs any source syncs that are due.
/// Source scheduling and the ingestion pipeline plug in here.
/// </summary>
public sealed partial class SyncScheduler(
    ILogger<SyncScheduler> logger,
    IOptions<SyncSchedulerOptions> options) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = TimeSpan.FromSeconds(Math.Max(5, options.Value.PollIntervalSeconds));
        LogStarted(logger, interval.TotalSeconds);

        using var timer = new PeriodicTimer(interval);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                LogTick(logger, DateTimeOffset.UtcNow);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal shutdown.
        }

        LogStopped(logger);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Sync scheduler started; polling every {Seconds} s")]
    private static partial void LogStarted(ILogger logger, double seconds);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Sync scheduler tick at {Now}; no sources configured yet")]
    private static partial void LogTick(ILogger logger, DateTimeOffset now);

    [LoggerMessage(Level = LogLevel.Information, Message = "Sync scheduler stopped")]
    private static partial void LogStopped(ILogger logger);
}
