using System.Net.Mail;

namespace Bindex.Data.Policies;

/// <summary>Email alert settings (section <c>Bindex:Policies:Email</c>).</summary>
public sealed class EmailAlertOptions
{
    /// <summary>The values <see cref="Security"/> accepts.</summary>
    public static readonly IReadOnlyList<string> SecurityModes = ["auto", "starttls", "tls", "none"];

    /// <summary>SMTP server name. Empty (the default) turns email alerts off.</summary>
    public string? Host { get; set; }

    public int Port { get; set; } = 587;

    /// <summary>
    /// <c>auto</c> (implicit TLS on port 465, otherwise STARTTLS, required), <c>starttls</c>, <c>tls</c> (implicit),
    /// or <c>none</c>, for a relay on a trusted network only.
    /// </summary>
    public string Security { get; set; } = "auto";

    /// <summary>Sign-in name for the SMTP server. Leave empty for relays that need none.</summary>
    public string? Username { get; set; }

    public string? Password { get; set; }

    /// <summary>The sender address, for example <c>Bindex &lt;bindex@example.com&gt;</c>.</summary>
    public string? From { get; set; }

    public IList<string> To { get; } = [];

    /// <summary>Only findings at or above this severity are emailed: low, medium, high or critical.</summary>
    public string MinimumSeverity { get; set; } = "low";

    public string SubjectPrefix { get; set; } = "[Bindex]";

    /// <summary>Address of the Bindex web app. When set, emails link to its Findings page.</summary>
    public string? WebAppUrl { get; set; }

    public bool IsConfigured => !string.IsNullOrWhiteSpace(Host);

    /// <summary>Plain-language problems with the settings; empty when they can be used.</summary>
    public IReadOnlyList<string> Validate()
    {
        var problems = new List<string>();
        if (!IsConfigured)
        {
            return problems;
        }

        if (Port is < 1 or > 65535)
        {
            problems.Add($"Port {Port} is not a valid port.");
        }

        if (!SecurityModes.Contains(Security, StringComparer.OrdinalIgnoreCase))
        {
            problems.Add($"Security must be one of {string.Join(", ", SecurityModes)}, not '{Security}'.");
        }

        if (!IsAddress(From))
        {
            problems.Add("From must be an email address.");
        }

        if (To.Count == 0)
        {
            problems.Add("To needs at least one recipient.");
        }

        problems.AddRange(To.Where(t => !IsAddress(t)).Select(t => $"'{t}' in To is not an email address."));

        if (!string.IsNullOrEmpty(Username) && string.IsNullOrEmpty(Password))
        {
            problems.Add("Username is set but Password is empty.");
        }

        if (PolicySeverity.Rank(MinimumSeverity) == 0)
        {
            problems.Add($"MinimumSeverity must be low, medium, high or critical, not '{MinimumSeverity}'.");
        }

        if (!string.IsNullOrWhiteSpace(WebAppUrl) && !Uri.TryCreate(WebAppUrl, UriKind.Absolute, out _))
        {
            problems.Add("WebAppUrl must be an absolute address.");
        }

        return problems;
    }

    private static bool IsAddress(string? value) => !string.IsNullOrWhiteSpace(value) && MailAddress.TryCreate(value, out _);
}

/// <summary>Ordering for finding severities.</summary>
public static class PolicySeverity
{
    /// <summary>1 (low) to 4 (critical); 0 for anything unknown.</summary>
    public static int Rank(string? severity) => severity?.ToLowerInvariant() switch
    {
        "low" => 1,
        "medium" => 2,
        "high" => 3,
        "critical" => 4,
        _ => 0,
    };
}
