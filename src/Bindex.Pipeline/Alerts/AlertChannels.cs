using System.Net.Http.Json;
using Bindex.Data.Policies;
using Bindex.Data.Store;
using Microsoft.Extensions.Options;

namespace Bindex.Pipeline.Alerts;

/// <summary>New findings from one evaluation, as sent to an alert channel.</summary>
public sealed record AlertBatch(DateTimeOffset At, IReadOnlyList<PolicyFinding> NewFindings, int StillOpen, int Resolved, bool IsTest = false);

/// <summary>A delivery failure, with a message safe to show an administrator (never a secret).</summary>
public sealed class AlertDeliveryException : Exception
{
    public AlertDeliveryException()
    {
    }

    public AlertDeliveryException(string message)
        : base(message)
    {
    }

    public AlertDeliveryException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>Somewhere new findings can be announced.</summary>
public interface IAlertChannel
{
    /// <summary>The name used in <c>Bindex:Policies:Channels</c>, such as <c>webhook</c> or <c>email</c>.</summary>
    string Name { get; }

    bool IsConfigured { get; }

    /// <summary>Where alerts go, shown to administrators with secrets left out.</summary>
    string? Target { get; }

    IReadOnlyList<string> Problems { get; }

    /// <summary>Delivers the batch, or throws <see cref="AlertDeliveryException"/>.</summary>
    Task SendAsync(AlertBatch batch, CancellationToken ct);
}

/// <summary>Decides which findings go to which channel.</summary>
public static class AlertRouting
{
    public const string Webhook = "webhook";
    public const string Email = "email";

    public static IReadOnlyList<PolicyFinding> Select(PolicyOptions options, string channel, IReadOnlyList<PolicyFinding> findings)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(findings);
        var minimum = channel == Email ? Math.Max(1, PolicySeverity.Rank(options.Email.MinimumSeverity)) : 0;
        return [.. findings.Where(f => RoutesTo(options, f.RuleId, channel) && PolicySeverity.Rank(f.Severity) >= minimum)];
    }

    private static bool RoutesTo(PolicyOptions options, string ruleId, string channel) =>
        !options.Channels.TryGetValue(ruleId, out var channels)
        || channels.Contains(channel, StringComparer.OrdinalIgnoreCase);
}

/// <summary>POSTs findings as JSON to <see cref="PolicyOptions.WebhookUrl"/>.</summary>
public sealed class WebhookAlertChannel(IOptions<PolicyOptions> options, HttpClient http) : IAlertChannel
{
    public string Name => AlertRouting.Webhook;

    public bool IsConfigured => !string.IsNullOrWhiteSpace(options.Value.WebhookUrl);

    /// <summary>Scheme and host only: webhook paths often carry a token.</summary>
    public string? Target => Uri.TryCreate(options.Value.WebhookUrl, UriKind.Absolute, out var uri) ? $"{uri.Scheme}://{uri.Authority}/…" : null;

    public IReadOnlyList<string> Problems =>
        IsConfigured && !(Uri.TryCreate(options.Value.WebhookUrl, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp))
            ? ["WebhookUrl must be an absolute http or https address."]
            : [];

    public async Task SendAsync(AlertBatch batch, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(batch);
        if (Problems.Count > 0)
        {
            throw new AlertDeliveryException(Problems[0]);
        }

        var payload = new
        {
            product = "Bindex",
            at = batch.At,
            test = batch.IsTest,
            newFindings = batch.NewFindings.Select(f => new { f.Id, f.RuleId, f.SubjectId, f.Severity, f.Message, f.FirstSeenAt }),
            stillOpen = batch.StillOpen,
            resolved = batch.Resolved,
        };

        try
        {
            using var response = await http.PostAsJsonAsync(new Uri(options.Value.WebhookUrl!), payload, ct);
            if (!response.IsSuccessStatusCode)
            {
                throw new AlertDeliveryException($"The webhook answered HTTP {(int)response.StatusCode}.");
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            throw new AlertDeliveryException("The webhook could not be reached.", ex);
        }
    }
}
