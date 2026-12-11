namespace Bindex.Worker;

/// <summary>Settings for the background sync scheduler.</summary>
public sealed class SyncSchedulerOptions
{
    public const string SectionName = "Bindex:SyncScheduler";

    /// <summary>How often the scheduler wakes up to look for due source syncs.</summary>
    public int PollIntervalSeconds { get; set; } = 30;
}
