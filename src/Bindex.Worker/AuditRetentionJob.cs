using Bindex.Data.Sync;
using Microsoft.Extensions.Options;

namespace Bindex.Worker;

/// <summary>Runs audit retention once a day when <c>Bindex:AuditRetention:RetentionDays</c> is set.</summary>
public sealed partial class AuditRetentionJob(
    IServiceScopeFactory scopes,
    IOptions<AuditRetentionOptions> options,
    TimeProvider clock,
    ILogger<AuditRetentionJob> logger) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromHours(24);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (options.Value.RetentionDays is null)
        {
            LogDisabled(logger);
            return;
        }

        using var timer = new PeriodicTimer(Interval, clock);
        do
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var result = await scope.ServiceProvider.GetRequiredService<AuditRetention>().RunAsync(clock.GetUtcNow(), stoppingToken);
                LogRun(logger, result.Reason);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LogFailed(logger, ex);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Audit retention is off; every audit event is kept")]
    private static partial void LogDisabled(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Audit retention: {Reason}")]
    private static partial void LogRun(ILogger logger, string reason);

    [LoggerMessage(Level = LogLevel.Error, Message = "Audit retention failed; nothing was deleted")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}
