using Bindex.Core.Model;
using Bindex.Data;
using Bindex.Data.Store;
using Microsoft.EntityFrameworkCore;

namespace Bindex.Api.Endpoints;

/// <summary>One call for the dashboard: what Bindex holds now, what needs attention, and how fresh it is.</summary>
public static class OverviewEndpoints
{
    private static readonly string[] Severities = ["high", "medium", "low"];

    public static RouteGroupBuilder MapOverviewEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);

        api.MapGet("/overview", async (BindexDbContext db, CancellationToken ct) =>
        {
            var entities = await db.EntityVersions.AsNoTracking().Where(v => v.ValidTo == null)
                .Join(db.Entities.AsNoTracking(), v => v.EntityId, e => e.Id, (v, e) => e.Type)
                .GroupBy(t => t).Select(g => new { Type = g.Key, Count = g.Count() }).ToListAsync(ct);
            var edges = await db.Edges.AsNoTracking().Where(e => e.ValidTo == null)
                .GroupBy(e => e.Type).Select(g => new { Type = g.Key, Count = g.Count() }).ToListAsync(ct);
            var grants = await db.Grants.AsNoTracking().CountAsync(g => g.ValidTo == null, ct);
            var findings = await db.PolicyFindings.AsNoTracking().Where(f => f.ResolvedAt == null)
                .GroupBy(f => f.Severity).Select(g => new { Severity = g.Key, Count = g.Count() }).ToListAsync(ct);
            var review = await db.ReviewItems.AsNoTracking().CountAsync(r => r.Status == ReviewStatus.Open, ct);
            var sources = await db.Sources.AsNoTracking().Where(s => s.Kind != SourceSystem.UnregisteredKind)
                .OrderBy(s => s.Name)
                .Select(s => new OverviewSource(s.Name, s.Kind, s.Enabled, s.PausedReason != null, s.LastStatus, s.LastSyncAt))
                .ToListAsync(ct);
            var lastEvent = await db.AuditEvents.AsNoTracking().OrderByDescending(e => e.Id)
                .Select(e => (DateTimeOffset?)e.ObservedAt).FirstOrDefaultAsync(ct);

            return Results.Ok(new OverviewDto(
                Enum.GetValues<EntityType>().ToDictionary(t => t.ToString(), t => entities.FirstOrDefault(e => e.Type == t)?.Count ?? 0),
                edges.OrderBy(e => e.Type, StringComparer.Ordinal).ToDictionary(e => e.Type, e => e.Count),
                grants,
                Severities.ToDictionary(s => s, s => findings.FirstOrDefault(f => f.Severity == s)?.Count ?? 0),
                review,
                sources,
                lastEvent));
        }).WithTags("Overview").WithName("GetOverview");

        return api;
    }
}

public sealed record OverviewSource(string Name, string Kind, bool Enabled, bool Paused, string? LastStatus, DateTimeOffset? LastSyncAt);

public sealed record OverviewDto(
    IReadOnlyDictionary<string, int> Entities,
    IReadOnlyDictionary<string, int> Relationships,
    int Grants,
    IReadOnlyDictionary<string, int> OpenFindings,
    int OpenReview,
    IReadOnlyList<OverviewSource> Sources,
    DateTimeOffset? LastChangeAt);
