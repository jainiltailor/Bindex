using System.Net.Http.Json;
using Bindex.Data.Policies;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Bindex.Pipeline;

/// <summary>
/// Evaluates policies after a sync and posts new findings to the configured webhook. Delivery failures are
/// logged and never fail the sync: findings stay open in the database either way.
/// </summary>
public sealed partial class PolicyAlerts(
    PolicyEvaluator evaluator,
    IOptions<PolicyOptions> options,
    HttpClient http,
    ILogger<PolicyAlerts> logger)
{
    public async Task<PolicyRunResult> EvaluateAndAlertAsync(DateTimeOffset at, CancellationToken ct = default)
    {
        var result = await evaluator.EvaluateAsync(at, ct);
        LogEvaluated(logger, result.New.Count, result.StillOpen, result.Resolved);

        var url = options.Value.WebhookUrl;
        if (result.New.Count == 0 || string.IsNullOrWhiteSpace(url))
        {
            return result;
        }

        try
        {
            var payload = new
            {
                product = "Bindex",
                at,
                newFindings = result.New.Select(f => new { f.Id, f.RuleId, f.SubjectId, f.Severity, f.Message, f.FirstSeenAt }),
                stillOpen = result.StillOpen,
                resolved = result.Resolved,
            };
            using var response = await http.PostAsJsonAsync(new Uri(url), payload, ct);
            if (!response.IsSuccessStatusCode)
            {
                LogDeliveryFailed(logger, (int)response.StatusCode);
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            LogDeliveryError(logger, ex);
        }

        return result;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Policies evaluated: {New} new, {Open} still open, {Resolved} resolved")]
    private static partial void LogEvaluated(ILogger logger, int @new, int open, int resolved);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Policy webhook answered HTTP {Status}")]
    private static partial void LogDeliveryFailed(ILogger logger, int status);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Policy webhook could not be reached")]
    private static partial void LogDeliveryError(ILogger logger, Exception exception);
}
