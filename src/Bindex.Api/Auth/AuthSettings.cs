namespace Bindex.Api.Auth;

/// <summary>Configuration section <c>Bindex:Auth</c>.</summary>
public sealed class AuthSettings
{
    public const string SectionName = "Bindex:Auth";

    /// <summary>
    /// <c>Local</c> (default): accounts stored in Bindex, signed in with a cookie.
    /// <c>Disabled</c>: every request acts as an administrator. Only for local development and tests.
    /// </summary>
    public string Mode { get; set; } = "Local";

    /// <summary>Hours a sign-in lasts without activity.</summary>
    public int SessionHours { get; set; } = 8;

    /// <summary>Failed sign-ins in a row before the account is locked.</summary>
    public int MaxFailedSignIns { get; set; } = 5;

    /// <summary>Minutes an account stays locked.</summary>
    public int LockoutMinutes { get; set; } = 15;

    /// <summary>Optional first administrator, created at start-up when no account exists yet (for automated installs).</summary>
    public string? BootstrapAdminUserName { get; set; }

    public string? BootstrapAdminPassword { get; set; }

    public bool IsDisabled => string.Equals(Mode, "Disabled", StringComparison.OrdinalIgnoreCase);
}
