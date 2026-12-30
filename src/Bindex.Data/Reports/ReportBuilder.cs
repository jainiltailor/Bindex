using System.Globalization;
using System.Text;
using Bindex.Core.Model;
using Bindex.Data.Queries;
using Microsoft.EntityFrameworkCore;

namespace Bindex.Data.Reports;

/// <summary>A report that can be run: its name, what it answers, and its columns.</summary>
public sealed record ReportDefinition(string Name, string Title, string Description, IReadOnlyList<string> Columns);

/// <summary>A run report: column names and one string value per column per row.</summary>
public sealed record ReportTable(ReportDefinition Definition, DateTimeOffset GeneratedAt, IReadOnlyList<IReadOnlyList<string>> Rows);

/// <summary>
/// Ready-made reports over the graph as it stands now: who can reach what, every device with its site,
/// model and operator, how many devices run each model, the open policy findings, and who actually uses each device.
/// </summary>
public sealed class ReportBuilder(BindexDbContext db, AccessQueries access)
{
    public static readonly IReadOnlyList<ReportDefinition> Definitions =
    [
        new("access", "Effective access", "Every privilege each person holds, directly or through nested groups.",
            ["user", "user_key", "user_status", "privilege", "resource", "resource_key", "held_by", "via_groups"]),
        new("devices", "Devices", "Every device with its status, site, model and assigned operator.",
            ["device", "device_key", "status", "site", "model", "operator", "operator_key"]),
        new("models", "Models in use", "How many devices run each model release.",
            ["model", "active_devices", "all_devices"]),
        new("findings", "Open findings", "Every open policy finding, highest severity first, with its subject.",
            ["severity", "rule", "subject_type", "subject", "subject_key", "message", "first_seen", "last_seen"]),
        new("device-usage", "Device usage", "Who actually uses each device, from activity, next to who is assigned to it.",
            ["device", "device_key", "site", "assigned_operator", "user", "user_key", "user_status", "assigned", "confidence"]),
    ];

    public static ReportDefinition? Find(string name) =>
        Definitions.FirstOrDefault(d => string.Equals(d.Name, name, StringComparison.OrdinalIgnoreCase));

    public async Task<ReportTable> RunAsync(ReportDefinition definition, DateTimeOffset now, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(definition);
        var entities = await db.EntityVersions.AsNoTracking()
            .Where(v => v.ValidTo == null)
            .Join(db.Entities.AsNoTracking(), v => v.EntityId, e => e.Id, (v, e) => new Node(e.Id, e.Type, e.CanonicalKey, v.DisplayName, v.Status))
            .ToDictionaryAsync(n => n.Id, ct);

        var rows = definition.Name switch
        {
            "access" => await AccessRowsAsync(entities, ct),
            "devices" => await DeviceRowsAsync(entities, ct),
            "models" => await ModelRowsAsync(entities, ct),
            "findings" => await FindingRowsAsync(entities, ct),
            "device-usage" => await UsageRowsAsync(entities, ct),
            _ => throw new ArgumentException($"Unknown report '{definition.Name}'.", nameof(definition)),
        };

        return new ReportTable(definition, now, rows);
    }

    /// <summary>RFC 4180 CSV with a header row.</summary>
    public static string ToCsv(ReportTable table)
    {
        ArgumentNullException.ThrowIfNull(table);
        var text = new StringBuilder();
        text.AppendJoin(',', table.Definition.Columns.Select(Escape)).Append('\n');
        foreach (var row in table.Rows)
        {
            text.AppendJoin(',', row.Select(Escape)).Append('\n');
        }

        return text.ToString();

        static string Escape(string value) =>
            value.AsSpan().IndexOfAny(",\"\n\r") >= 0 ? "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : value;
    }

    private async Task<List<IReadOnlyList<string>>> AccessRowsAsync(Dictionary<Guid, Node> entities, CancellationToken ct)
    {
        var rows = new List<IReadOnlyList<string>>();
        foreach (var user in entities.Values.Where(e => e.Type == EntityType.User).OrderBy(e => e.Name, StringComparer.Ordinal))
        {
            var effective = await access.GetEffectiveAccessAsync(user.Id, null, ct);
            foreach (var grant in effective.Grants)
            {
                var resource = entities.GetValueOrDefault(grant.Grant.ResourceId);
                var holder = entities.GetValueOrDefault(grant.Grant.PrincipalId);
                rows.Add(
                [
                    user.Name, user.Key, user.Status ?? string.Empty, grant.Grant.Privilege,
                    resource?.Name ?? string.Empty, resource?.Key ?? string.Empty,
                    holder?.Name ?? string.Empty,
                    string.Join(" > ", grant.Via.Select(v => entities.GetValueOrDefault(v)?.Name ?? "?")),
                ]);
            }
        }

        return rows;
    }

    private async Task<List<IReadOnlyList<string>>> DeviceRowsAsync(Dictionary<Guid, Node> entities, CancellationToken ct)
    {
        var edges = await CurrentEdgesAsync(ct);
        string Target(Guid from, string type) =>
            edges.TryGetValue((from, type), out var to) && entities.TryGetValue(to, out var node) ? node.Name : string.Empty;
        string TargetKey(Guid from, string type) =>
            edges.TryGetValue((from, type), out var to) && entities.TryGetValue(to, out var node) ? node.Key : string.Empty;

        return
        [
            .. entities.Values.Where(e => e.Type == EntityType.Device).OrderBy(e => e.Name, StringComparer.Ordinal)
                .Select(d => (IReadOnlyList<string>)
                [
                    d.Name, d.Key, d.Status ?? string.Empty, Target(d.Id, "LOCATED_AT"), TargetKey(d.Id, "RUNS"),
                    Target(d.Id, "ASSIGNED_TO"), TargetKey(d.Id, "ASSIGNED_TO"),
                ]),
        ];
    }

    private async Task<List<IReadOnlyList<string>>> ModelRowsAsync(Dictionary<Guid, Node> entities, CancellationToken ct)
    {
        var runs = await db.Edges.AsNoTracking().Where(e => e.ValidTo == null && e.Type == "RUNS")
            .Select(e => new { e.FromEntityId, e.ToEntityId }).ToListAsync(ct);
        return
        [
            .. entities.Values.Where(e => e.Type == EntityType.Application).OrderBy(e => e.Key, StringComparer.Ordinal)
                .Select(model =>
                {
                    var devices = runs.Where(r => r.ToEntityId == model.Id).Select(r => entities.GetValueOrDefault(r.FromEntityId)).Where(d => d is not null).ToList();
                    var active = devices.Count(d => string.Equals(d!.Status, "active", StringComparison.OrdinalIgnoreCase));
                    return (IReadOnlyList<string>)
                    [
                        model.Key, active.ToString(CultureInfo.InvariantCulture), devices.Count.ToString(CultureInfo.InvariantCulture),
                    ];
                }),
        ];
    }

    private async Task<List<IReadOnlyList<string>>> FindingRowsAsync(Dictionary<Guid, Node> entities, CancellationToken ct)
    {
        var findings = await db.PolicyFindings.AsNoTracking().Where(f => f.ResolvedAt == null).ToListAsync(ct);
        return
        [
            .. findings
                .OrderBy(f => SeverityRank(f.Severity)).ThenBy(f => f.RuleId, StringComparer.Ordinal).ThenBy(f => f.Message, StringComparer.Ordinal)
                .Select(f =>
                {
                    var subject = entities.GetValueOrDefault(f.SubjectId);
                    return (IReadOnlyList<string>)
                    [
                        f.Severity, f.RuleId, subject?.Type.ToString() ?? string.Empty, subject?.Name ?? string.Empty, subject?.Key ?? string.Empty,
                        f.Message, Timestamp(f.FirstSeenAt), Timestamp(f.LastSeenAt),
                    ];
                }),
        ];

        static int SeverityRank(string severity) => severity.ToLowerInvariant() switch
        {
            "critical" => 0,
            "high" => 1,
            "medium" => 2,
            "low" => 3,
            _ => 4,
        };
    }

    private async Task<List<IReadOnlyList<string>>> UsageRowsAsync(Dictionary<Guid, Node> entities, CancellationToken ct)
    {
        var edges = await CurrentEdgesAsync(ct);
        var uses = await db.Edges.AsNoTracking().Where(e => e.ValidTo == null && e.Type == "USES")
            .Select(e => new { e.FromEntityId, e.ToEntityId, e.Confidence }).ToListAsync(ct);
        var rows = new List<(Node Device, Node User, IReadOnlyList<string> Row)>();
        foreach (var use in uses)
        {
            if (!entities.TryGetValue(use.FromEntityId, out var user) || !entities.TryGetValue(use.ToEntityId, out var device)
                || user.Type != EntityType.User || device.Type != EntityType.Device)
            {
                continue;
            }

            var site = edges.TryGetValue((device.Id, "LOCATED_AT"), out var siteId) ? entities.GetValueOrDefault(siteId)?.Name ?? string.Empty : string.Empty;
            var assignedId = edges.TryGetValue((device.Id, "ASSIGNED_TO"), out var operatorId) ? operatorId : (Guid?)null;
            var assignedName = assignedId is { } a ? entities.GetValueOrDefault(a)?.Name ?? string.Empty : string.Empty;
            rows.Add((device, user,
            [
                device.Name, device.Key, site, assignedName, user.Name, user.Key, user.Status ?? string.Empty,
                assignedId == user.Id ? "yes" : "no",
                use.Confidence.ToString("0.00", CultureInfo.InvariantCulture),
            ]));
        }

        // Use without an assignment first: those are the rows a reviewer acts on.
        return
        [
            .. rows.OrderBy(r => r.Row[7] == "yes").ThenBy(r => r.Device.Name, StringComparer.Ordinal).ThenBy(r => r.User.Name, StringComparer.Ordinal)
                .Select(r => r.Row),
        ];
    }

    private static string Timestamp(DateTimeOffset value) => value.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    /// <summary>The first current edge of each type from each entity (a device has one site, one model, one operator).</summary>
    private async Task<Dictionary<(Guid From, string Type), Guid>> CurrentEdgesAsync(CancellationToken ct)
    {
        var edges = await db.Edges.AsNoTracking().Where(e => e.ValidTo == null)
            .OrderBy(e => e.ValidFrom).ThenBy(e => e.Id)
            .Select(e => new { e.FromEntityId, e.Type, e.ToEntityId }).ToListAsync(ct);
        var map = new Dictionary<(Guid, string), Guid>();
        foreach (var edge in edges)
        {
            map.TryAdd((edge.FromEntityId, edge.Type), edge.ToEntityId);
        }

        return map;
    }

    private sealed record Node(Guid Id, EntityType Type, string Key, string Name, string? Status);
}
