using Bindex.Pipeline;
using Microsoft.Extensions.Options;

namespace Bindex.Worker;

/// <summary>
/// Wakes up on a fixed interval and, when any source is due, runs one full sync.
/// A failing sync is logged and retried on the next due tick; it never stops the worker.
/// </summary>
public sealed partial class SyncScheduler(
    IServiceScopeFactory scopes,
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
            do
            {
                await RunIfDueAsync(stoppingToken);
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal shutdown.
        }

        LogStopped(logger);
    }

    private async Task RunIfDueAsync(CancellationToken ct)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var runner = scope.ServiceProvider.GetRequiredService<SyncRunner>();
            if (!await runner.IsDueAsync(ct))
            {
                return;
            }

            var result = await runner.RunAsync(ct: ct);
            if (result.Applied)
            {
                LogSynced(logger, result.Report!.AuditEvents, result.Conflicts, result.ReviewItems);
            }
            else
            {
                LogNotApplied(logger, result.SkippedReason ?? "unknown");
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogFailed(logger, ex);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Sync scheduler started; checking every {Seconds} s")]
    private static partial void LogStarted(ILogger logger, double seconds);

    [LoggerMessage(Level = LogLevel.Information, Message = "Sync applied: {Events} audit events, {Conflicts} conflicts, {Review} review items")]
    private static partial void LogSynced(ILogger logger, int events, int conflicts, int review);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Sync not applied: {Reason}")]
    private static partial void LogNotApplied(ILogger logger, string reason);

    [LoggerMessage(Level = LogLevel.Error, Message = "Sync run failed; will retry on the next due tick")]
    private static partial void LogFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Information, Message = "Sync scheduler stopped")]
    private static partial void LogStopped(ILogger logger);
}
