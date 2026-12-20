using Bindex.Connectors;
using Bindex.Core.Mapping;
using Bindex.Core.Resolution;
using Bindex.Data;
using Bindex.Data.Store;
using Bindex.Data.Sync;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Bindex.Pipeline;

public static class SourceStatus
{
    public const string Ok = "ok";
    public const string Failed = "failed";
    public const string Paused = "paused";
}

/// <summary>How one source fared in a sync run.</summary>
public sealed record SourceRunResult(string Source, string Status, string? Message, long Rows, int MappingIssues);

/// <summary>The outcome of one sync run across every enabled source.</summary>
public sealed record SyncRunResult(
    DateTimeOffset At,
    bool Applied,
    string? SkippedReason,
    IReadOnlyList<SourceRunResult> Sources,
    SyncReport? Report,
    int Conflicts,
    int ReviewItems);

/// <summary>
/// Runs a full sync: extract every mapped object of every enabled source, map, resolve all sources together,
/// and apply the snapshot. If any source fails or is paused, nothing is applied, so a missing source can
/// never look like deleted data. A source whose mapped columns changed is paused until a person resumes it.
/// </summary>
public sealed partial class SyncRunner(
    BindexDbContext db,
    SnapshotApplier applier,
    ReviewTracker review,
    PolicyAlerts policies,
    ConnectorFactory connectors,
    TimeProvider time,
    ILogger<SyncRunner> logger)
{
    /// <summary>True when any enabled, unpaused source has never synced or is past its schedule.</summary>
    public async Task<bool> IsDueAsync(CancellationToken ct = default)
    {
        var now = time.GetUtcNow();
        var sources = await db.Sources.AsNoTracking().Where(s => s.Enabled && s.PausedReason == null).ToListAsync(ct);
        return sources.Any(s => s.LastSyncAt is null || s.LastSyncAt.Value.AddMinutes(s.ScheduleMinutes) <= now);
    }

    public async Task<SyncRunResult> RunAsync(SyncOptions? options = null, CancellationToken ct = default)
    {
        var at = time.GetUtcNow();
        var sources = await db.Sources.Where(s => s.Enabled).OrderBy(s => s.CreatedAt).ThenBy(s => s.Name).ToListAsync(ct);
        if (sources.Count == 0)
        {
            return new SyncRunResult(at, false, "No enabled sources.", [], null, 0, 0);
        }

        var results = new List<SourceRunResult>();
        var outputs = new List<MappingOutput>();

        foreach (var source in sources)
        {
            if (source.PausedReason is not null)
            {
                results.Add(new SourceRunResult(source.Name, SourceStatus.Paused, source.PausedReason, 0, 0));
                continue;
            }

            try
            {
                var (output, rows) = await ExtractAndMapAsync(source, ct);
                if (source.PausedReason is not null)
                {
                    results.Add(new SourceRunResult(source.Name, SourceStatus.Paused, source.PausedReason, 0, 0));
                    continue;
                }

                outputs.Add(output);
                source.LastStatus = SourceStatus.Ok;
                source.LastError = null;
                results.Add(new SourceRunResult(source.Name, SourceStatus.Ok, null, rows, output.Issues.Count));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LogSourceFailed(logger, ex, source.Name);
                source.LastStatus = SourceStatus.Failed;
                source.LastError = ex.Message;
                results.Add(new SourceRunResult(source.Name, SourceStatus.Failed, ex.Message, 0, 0));
            }
        }

        var blocked = results.Count(r => r.Status != SourceStatus.Ok);
        if (blocked > 0)
        {
            await db.SaveChangesAsync(ct);
            var reason = $"{blocked} source(s) failed or are paused, so nothing was applied: a missing source must not look like deleted data.";
            LogSkipped(logger, reason);
            return new SyncRunResult(at, false, reason, results, null, 0, 0);
        }

        var policy = new SurvivorshipPolicy { SourcePriority = [.. sources.Select(s => s.Name)] };
        var snapshot = SnapshotResolver.Resolve(outputs, policy);
        var report = await applier.ApplyAsync(snapshot.Identities, snapshot.Links, at, options, ct);
        await review.RecordAsync(ReviewTracker.FromSnapshot(snapshot), at, ct);

        foreach (var source in sources)
        {
            source.LastSyncAt = at;
        }

        await db.SaveChangesAsync(ct);
        await policies.EvaluateAndAlertAsync(at, ct);
        LogApplied(logger, sources.Count, report.AuditEvents);
        return new SyncRunResult(at, true, null, results, report, snapshot.Identities.Conflicts.Count, snapshot.Links.Review.Count);
    }

    private async Task<(MappingOutput Output, long Rows)> ExtractAndMapAsync(SourceSystem source, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(source.MappingYaml))
        {
            throw new InvalidOperationException($"Source '{source.Name}' has no mapping.");
        }

        var connector = connectors.Create(source);
        var schema = await connector.DiscoverSchemaAsync(ct);
        var loaded = MappingLoader.Load(source.MappingYaml, schema);
        if (!loaded.Succeeded)
        {
            // A mapping that no longer fits the source is drift too, but name the exact problems.
            Pause(source, $"Mapping no longer matches the source: {string.Join("; ", loaded.Errors)}");
            return (new MappingOutput([], [], [], []), 0);
        }

        var mapping = loaded.Mapping!;
        var fingerprint = SchemaFingerprint.Compute(mapping, schema);
        if (source.SchemaFingerprint is not null && source.SchemaFingerprint != fingerprint)
        {
            Pause(source, "The columns this source's mapping reads changed since the last sync (type or presence). Review the mapping, then resume the source.");
            return (new MappingOutput([], [], [], []), 0);
        }

        source.SchemaFingerprint = fingerprint;

        var entities = new List<MappedEntity>();
        var relationships = new List<MappedRelationship>();
        var grants = new List<MappedGrant>();
        var issues = new List<MappingIssue>();
        long rows = 0;
        foreach (var target in mapping.Objects.OrderBy(o => o.ToString(), StringComparer.Ordinal))
        {
            await foreach (var row in connector.ExtractSnapshotAsync(target, new ExtractOptions(), ct))
            {
                rows++;
                var output = MappingEngine.Apply(mapping, row);
                entities.AddRange(output.Entities);
                relationships.AddRange(output.Relationships);
                grants.AddRange(output.Grants);
                issues.AddRange(output.Issues);
            }
        }

        return (new MappingOutput(entities, relationships, grants, issues), rows);
    }

    private void Pause(SourceSystem source, string reason)
    {
        source.PausedReason = reason;
        source.LastStatus = SourceStatus.Paused;
        LogPaused(logger, source.Name, reason);
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Source {Source} failed during sync")]
    private static partial void LogSourceFailed(ILogger logger, Exception exception, string source);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Source {Source} paused: {Reason}")]
    private static partial void LogPaused(ILogger logger, string source, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Sync skipped: {Reason}")]
    private static partial void LogSkipped(ILogger logger, string reason);

    [LoggerMessage(Level = LogLevel.Information, Message = "Sync applied from {Sources} source(s): {Events} audit event(s)")]
    private static partial void LogApplied(ILogger logger, int sources, int events);
}
