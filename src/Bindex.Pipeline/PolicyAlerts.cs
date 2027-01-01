using Bindex.Data.Policies;
using Bindex.Pipeline.Alerts;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Bindex.Pipeline;

/// <summary>The outcome of a test message on one channel.</summary>
public sealed record AlertTestResult(string Channel, bool Delivered, string? Error);

/// <summary>
/// Evaluates policies after a sync and announces new findings on every configured channel (webhook, email).
/// Delivery failures are logged and never fail the sync: findings stay open in the database either way.
/// </summary>
public sealed partial class PolicyAlerts(
    PolicyEvaluator evaluator,
    IOptions<PolicyOptions> options,
    IEnumerable<IAlertChannel> channels,
    ILogger<PolicyAlerts> logger)
{
    public IReadOnlyList<IAlertChannel> Channels { get; } = [.. channels];

    public async Task<PolicyRunResult> EvaluateAndAlertAsync(DateTimeOffset at, CancellationToken ct = default)
    {
        var result = await evaluator.EvaluateAsync(at, ct);
        LogEvaluated(logger, result.New.Count, result.StillOpen, result.Resolved);
        if (result.New.Count == 0)
        {
            return result;
        }

        foreach (var channel in Channels.Where(c => c.IsConfigured))
        {
            var findings = AlertRouting.Select(options.Value, channel.Name, result.New);
            if (findings.Count == 0)
            {
                continue;
            }

            try
            {
                await channel.SendAsync(new AlertBatch(at, findings, result.StillOpen, result.Resolved), ct);
            }
            catch (AlertDeliveryException ex)
            {
                LogDeliveryFailed(logger, channel.Name, ex.Message);
            }
        }

        return result;
    }

    /// <summary>Sends a test message on one channel and reports what happened.</summary>
    public async Task<AlertTestResult> SendTestAsync(string channelName, DateTimeOffset at, CancellationToken ct = default)
    {
        var channel = Channels.FirstOrDefault(c => string.Equals(c.Name, channelName, StringComparison.OrdinalIgnoreCase));
        if (channel is null)
        {
            return new AlertTestResult(channelName, false, $"There is no alert channel called '{channelName}'.");
        }

        if (!channel.IsConfigured)
        {
            return new AlertTestResult(channel.Name, false, "This channel is not configured.");
        }

        try
        {
            await channel.SendAsync(new AlertBatch(at, [], 0, 0, IsTest: true), ct);
            return new AlertTestResult(channel.Name, true, null);
        }
        catch (AlertDeliveryException ex)
        {
            LogDeliveryFailed(logger, channel.Name, ex.Message);
            return new AlertTestResult(channel.Name, false, ex.Message);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Policies evaluated: {New} new, {Open} still open, {Resolved} resolved")]
    private static partial void LogEvaluated(ILogger logger, int @new, int open, int resolved);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Policy alert on {Channel} failed: {Reason}")]
    private static partial void LogDeliveryFailed(ILogger logger, string channel, string reason);
}
