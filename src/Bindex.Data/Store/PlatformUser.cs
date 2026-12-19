namespace Bindex.Data.Store;

/// <summary>What a person signed in to Bindex may do.</summary>
public enum PlatformRole
{
    /// <summary>Everything, including managing accounts.</summary>
    Admin = 1,

    /// <summary>Read everything; manage sources, mappings, syncs and the review queue.</summary>
    Mapper = 2,

    /// <summary>Read everything; export the audit log and its verification reports.</summary>
    Auditor = 3,

    /// <summary>Read only.</summary>
    Viewer = 4,
}

/// <summary>An account that can sign in to Bindex itself (not a user found in a customer's data).</summary>
public sealed class PlatformUser
{
    public Guid Id { get; set; }

    public required string UserName { get; set; }

    /// <summary>Lower-case form of <see cref="UserName"/>; unique, used for look-ups.</summary>
    public required string NormalizedUserName { get; set; }

    public required string DisplayName { get; set; }

    public required string PasswordHash { get; set; }

    public PlatformRole Role { get; set; }

    public bool IsDisabled { get; set; }

    /// <summary>Changes whenever the password, role or status changes, which signs the account out everywhere.</summary>
    public Guid SecurityStamp { get; set; }

    public int FailedSignIns { get; set; }

    public DateTimeOffset? LockedUntil { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset? LastSignInAt { get; set; }
}
