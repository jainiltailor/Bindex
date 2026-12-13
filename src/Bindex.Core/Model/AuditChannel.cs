namespace Bindex.Core.Model;

/// <summary>The two kinds of audit event, which must never be mixed.</summary>
public enum AuditChannel
{
    /// <summary>Detected by Bindex by comparing one sync with the previous one.</summary>
    Observed = 1,

    /// <summary>Read from a source system's own activity log, such as a sign-in.</summary>
    Native = 2,
}
