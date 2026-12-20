using Bindex.Core.Model;
using Bindex.Data.Queries;
using Bindex.Data.Store;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Bindex.Data.Policies;

/// <summary>Policy settings (section <c>Bindex:Policies</c>).</summary>
public sealed class PolicyOptions
{
    public const string SectionName = "Bindex:Policies";

    /// <summary>Models devices may run, as <c>name@version</c>. Empty (the default) turns the rule off.</summary>
    public IList<string> ApprovedModels { get; } = [];

    /// <summary>Flag people marked as leavers who still hold grants or group memberships.</summary>
    public bool LeaverAccess { get; set; } = true;

    /// <summary>Flag active devices nobody is assigned to.</summary>
    public bool UnassignedDevices { get; set; } = true;

    /// <summary>Status values that mean a person has left, compared case-insensitively.</summary>
    public IList<string> LeaverStatuses { get; } = ["leaver", "left", "terminated", "inactive"];

    /// <summary>POST new findings as JSON to this URL after each evaluation. Empty turns alerts off.</summary>
    public string? WebhookUrl { get; set; }
}

/// <summary>A rule match found in the current graph.</summary>
public sealed record PolicyMatch(string RuleId, Guid SubjectId, string Severity, string Message);

/// <summary>The outcome of one evaluation.</summary>
public sealed record PolicyRunResult(DateTimeOffset At, IReadOnlyList<PolicyFinding> New, int StillOpen, int Resolved);

/// <summary>
/// Evaluates the built-in policy rules against the graph as it stands now and keeps the findings table in step:
/// new matches are opened, matches that persist are refreshed, and findings that no longer match are resolved.
/// </summary>
public sealed class PolicyEvaluator(BindexDbContext db, IOptions<PolicyOptions> options)
{
    public const string UnapprovedModel = "unapproved-model";
    public const string LeaverAccess = "leaver-holds-access";
    public const string UnassignedDevice = "unassigned-device";

    public async Task<IReadOnlyList<PolicyMatch>> MatchAsync(CancellationToken ct = default)
    {
        var settings = options.Value;
        var current = await db.EntityVersions.AsNoTracking()
            .Where(v => v.ValidTo == null)
            .Join(db.Entities.AsNoTracking(), v => v.EntityId, e => e.Id, (v, e) => new { e.Id, e.Type, e.CanonicalKey, v.DisplayName, v.Status })
            .ToDictionaryAsync(x => x.Id, ct);
        var edges = await db.Edges.AsNoTracking().Where(e => e.ValidTo == null).Select(e => new { e.Type, e.FromEntityId, e.ToEntityId }).ToListAsync(ct);
        var matches = new List<PolicyMatch>();

        if (settings.ApprovedModels.Count > 0)
        {
            var approved = settings.ApprovedModels.ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var run in edges.Where(e => e.Type == "RUNS"))
            {
                if (current.TryGetValue(run.FromEntityId, out var device) && current.TryGetValue(run.ToEntityId, out var model)
                    && model.Type == EntityType.Application && !approved.Contains(model.CanonicalKey))
                {
                    matches.Add(new PolicyMatch(UnapprovedModel, device.Id, "high",
                        $"{device.DisplayName} runs {model.CanonicalKey}, which is not on the approved list."));
                }
            }
        }

        if (settings.LeaverAccess)
        {
            var leaverStatuses = settings.LeaverStatuses.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var grants = await db.Grants.AsNoTracking().Where(g => g.ValidTo == null).GroupBy(g => g.PrincipalId)
                .Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, ct);
            var memberships = edges.Where(e => e.Type == AccessQueries.MembershipEdgeType).GroupBy(e => e.FromEntityId)
                .ToDictionary(g => g.Key, g => g.Count());
            foreach (var user in current.Values.Where(u => u.Type == EntityType.User && u.Status is not null && leaverStatuses.Contains(u.Status)))
            {
                var g = grants.GetValueOrDefault(user.Id);
                var m = memberships.GetValueOrDefault(user.Id);
                if (g + m > 0)
                {
                    matches.Add(new PolicyMatch(LeaverAccess, user.Id, "high",
                        $"{user.DisplayName} has left but still holds {g} direct grant(s) and {m} group membership(s)."));
                }
            }
        }

        if (settings.UnassignedDevices)
        {
            var assigned = edges.Where(e => e.Type == "ASSIGNED_TO").Select(e => e.FromEntityId).ToHashSet();
            foreach (var device in current.Values.Where(d => d.Type == EntityType.Device
                         && string.Equals(d.Status, "active", StringComparison.OrdinalIgnoreCase) && !assigned.Contains(d.Id)))
            {
                matches.Add(new PolicyMatch(UnassignedDevice, device.Id, "low", $"{device.DisplayName} is active but nobody is assigned to it."));
            }
        }

        return matches;
    }

    public async Task<PolicyRunResult> EvaluateAsync(DateTimeOffset at, CancellationToken ct = default)
    {
        var matches = (await MatchAsync(ct)).DistinctBy(m => (m.RuleId, m.SubjectId)).ToDictionary(m => (m.RuleId, m.SubjectId));
        var open = await db.PolicyFindings.Where(f => f.ResolvedAt == null).ToListAsync(ct);
        var created = new List<PolicyFinding>();
        var resolved = 0;
        var still = 0;

        foreach (var finding in open)
        {
            if (matches.Remove((finding.RuleId, finding.SubjectId), out var match))
            {
                finding.LastSeenAt = at;
                finding.Message = match.Message;
                still++;
            }
            else
            {
                finding.ResolvedAt = at;
                resolved++;
            }
        }

        foreach (var match in matches.Values.OrderBy(m => m.RuleId, StringComparer.Ordinal).ThenBy(m => m.Message, StringComparer.Ordinal))
        {
            var finding = new PolicyFinding
            {
                Id = Guid.CreateVersion7(at),
                RuleId = match.RuleId,
                SubjectId = match.SubjectId,
                Severity = match.Severity,
                Message = match.Message,
                FirstSeenAt = at,
                LastSeenAt = at,
            };
            db.PolicyFindings.Add(finding);
            created.Add(finding);
        }

        await db.SaveChangesAsync(ct);
        return new PolicyRunResult(at, created, still, resolved);
    }
}
