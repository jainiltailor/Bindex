using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Bindex.Data.Policies;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Options;
using MimeKit;

namespace Bindex.Pipeline.Alerts;

/// <summary>Emails new findings through an SMTP server (<see cref="PolicyOptions.Email"/>).</summary>
public sealed class EmailAlertChannel(IOptions<PolicyOptions> options) : IAlertChannel
{
    /// <summary>Findings listed in one email; the rest are counted.</summary>
    public const int MaxListed = 50;

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

    private EmailAlertOptions Settings => options.Value.Email;

    public string Name => AlertRouting.Email;

    public bool IsConfigured => Settings.IsConfigured;

    public string? Target => IsConfigured
        ? string.Create(CultureInfo.InvariantCulture, $"{Settings.Host}:{Settings.Port} to {string.Join(", ", Settings.To)}")
        : null;

    public IReadOnlyList<string> Problems => Settings.Validate();

    public async Task SendAsync(AlertBatch batch, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(batch);
        var settings = Settings;
        var problems = settings.Validate();
        if (!settings.IsConfigured || problems.Count > 0)
        {
            throw new AlertDeliveryException(problems.Count > 0 ? problems[0] : "Email alerts are not configured.");
        }

        using var message = Compose(settings, batch);
        using var client = new SmtpClient { Timeout = (int)Timeout.TotalMilliseconds };
        try
        {
            await client.ConnectAsync(settings.Host!, settings.Port, SocketOptions(settings), ct);
            if (!string.IsNullOrEmpty(settings.Username))
            {
                await client.AuthenticateAsync(settings.Username, settings.Password ?? string.Empty, ct);
            }

            await client.SendAsync(message, ct);
            await client.DisconnectAsync(quit: true, ct);
        }
        catch (AuthenticationException ex)
        {
            throw new AlertDeliveryException("The SMTP server refused the username or password.", ex);
        }
        catch (SmtpCommandException ex)
        {
            throw new AlertDeliveryException(
                string.Create(CultureInfo.InvariantCulture, $"The SMTP server refused the message ({(int)ex.StatusCode}): {ex.Message}"), ex);
        }
        catch (Exception ex) when (ex is SocketException or IOException or SslHandshakeException or SmtpProtocolException
            or ServiceNotConnectedException or NotSupportedException or TimeoutException or OperationCanceledException && !ct.IsCancellationRequested)
        {
            throw new AlertDeliveryException(
                string.Create(CultureInfo.InvariantCulture, $"Could not deliver through {settings.Host}:{settings.Port}: {ex.Message}"), ex);
        }
    }

    /// <summary>Builds the message: a plain-text body with an HTML alternative.</summary>
    public static MimeMessage Compose(EmailAlertOptions settings, AlertBatch batch)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(batch);
        var message = new MimeMessage();
        message.From.Add(MailboxAddress.Parse(settings.From ?? throw new ArgumentException("From is required.", nameof(settings))));
        foreach (var to in settings.To)
        {
            message.To.Add(MailboxAddress.Parse(to));
        }

        message.Subject = $"{settings.SubjectPrefix} {Subject(batch)}".Trim();
        var findingsUrl = string.IsNullOrWhiteSpace(settings.WebAppUrl) ? null : settings.WebAppUrl.TrimEnd('/') + "/#/findings";
        var ordered = batch.NewFindings
            .OrderByDescending(f => PolicySeverity.Rank(f.Severity))
            .ThenBy(f => f.RuleId, StringComparer.Ordinal)
            .ToList();
        var listed = ordered.Take(MaxListed).ToList();
        var more = ordered.Count - listed.Count;

        var text = new StringBuilder();
        var html = new StringBuilder("<!DOCTYPE html><html><body style=\"font-family:sans-serif\">");
        if (batch.IsTest)
        {
            text.AppendLine("This is a test message from Bindex. Email alerts are working.");
            html.Append("<p>This is a test message from Bindex. Email alerts are working.</p>");
        }
        else
        {
            text.Append(CultureInfo.InvariantCulture, $"Bindex found {Count(ordered.Count, "new finding")} at {batch.At:yyyy-MM-dd HH:mm} UTC.").AppendLine().AppendLine();
            html.Append(CultureInfo.InvariantCulture, $"<p>Bindex found {Count(ordered.Count, "new finding")} at {batch.At:yyyy-MM-dd HH:mm} UTC.</p>");
            html.Append("<table cellpadding=\"6\" style=\"border-collapse:collapse\"><tr><th align=\"left\">Severity</th><th align=\"left\">Rule</th><th align=\"left\">Finding</th></tr>");
            foreach (var f in listed)
            {
                text.Append(CultureInfo.InvariantCulture, $"[{f.Severity.ToUpperInvariant()}] {f.RuleId}: {f.Message}").AppendLine();
                html.Append(CultureInfo.InvariantCulture,
                    $"<tr style=\"border-top:1px solid #ddd\"><td>{Encode(f.Severity)}</td><td>{Encode(f.RuleId)}</td><td>{Encode(f.Message)}</td></tr>");
            }

            html.Append("</table>");
            if (more > 0)
            {
                text.Append(CultureInfo.InvariantCulture, $"…and {more} more.").AppendLine();
                html.Append(CultureInfo.InvariantCulture, $"<p>…and {more} more.</p>");
            }

            text.AppendLine().Append(CultureInfo.InvariantCulture, $"Still open: {batch.StillOpen}. Resolved in this run: {batch.Resolved}.").AppendLine();
            html.Append(CultureInfo.InvariantCulture, $"<p>Still open: {batch.StillOpen}. Resolved in this run: {batch.Resolved}.</p>");
        }

        if (findingsUrl is not null)
        {
            text.AppendLine().Append("Findings: ").AppendLine(findingsUrl);
            html.Append(CultureInfo.InvariantCulture, $"<p><a href=\"{Encode(findingsUrl)}\">Open the Findings page</a></p>");
        }

        html.Append("</body></html>");
        message.Body = new BodyBuilder { TextBody = text.ToString(), HtmlBody = html.ToString() }.ToMessageBody();
        return message;
    }

    private static string Subject(AlertBatch batch)
    {
        if (batch.IsTest)
        {
            return "Test alert";
        }

        var high = batch.NewFindings.Count(f => PolicySeverity.Rank(f.Severity) >= 3);
        var subject = Count(batch.NewFindings.Count, "new finding");
        return high > 0 ? string.Create(CultureInfo.InvariantCulture, $"{subject} ({high} high or critical)") : subject;
    }

    private static string Count(int n, string noun) => string.Create(CultureInfo.InvariantCulture, $"{n} {noun}{(n == 1 ? string.Empty : "s")}");

    private static string Encode(string value) => WebUtility.HtmlEncode(value);

    private static SecureSocketOptions SocketOptions(EmailAlertOptions settings) => settings.Security.ToLowerInvariant() switch
    {
        "none" => SecureSocketOptions.None,
        "tls" => SecureSocketOptions.SslOnConnect,
        "starttls" => SecureSocketOptions.StartTls,
        _ => settings.Port == 465 ? SecureSocketOptions.SslOnConnect : SecureSocketOptions.StartTls,
    };
}
