using Bindex.Api.Contracts;
using Bindex.Data;
using Bindex.Data.Queries;
using Bindex.Pipeline;
using Microsoft.EntityFrameworkCore;

namespace Bindex.Api.Endpoints;

/// <summary>Policy findings: list them, summarise them, and evaluate the rules now.</summary>
public static class PolicyEndpoints
{
    public static RouteGroupBuilder MapPolicyEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        var policy = api.MapGroup("/policy").WithTags("Policy");

        policy.MapGet("/findings", async (string? status, string? rule, int? limit, BindexDbContext db, GraphQueries graph, CancellationToken ct) =>
        {
            if (status is not (null or "open" or "resolved" or "all"))
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["status"] = ["Use open, resolved or all."] });
            }

            var query = db.PolicyFindings.AsNoTracking();
            query = (status ?? "open") switch
            {
                "open" => query.Where(f => f.ResolvedAt == null),
                "resolved" => query.Where(f => f.ResolvedAt != null),
                _ => query,
            };
            if (!string.IsNullOrWhiteSpace(rule))
            {
                query = query.Where(f => f.RuleId == rule);
            }

            var findings = await query
                .OrderBy(f => f.Severity == "high" ? 0 : f.Severity == "medium" ? 1 : 2)
                .ThenByDescending(f => f.FirstSeenAt)
                .Take(Math.Clamp(limit ?? 200, 1, 1000))
                .ToListAsync(ct);
            var subjects = (await graph.GetEntitiesAsync([.. findings.Select(f => f.SubjectId).Distinct()], null, ct)).ToDictionary(e => e.Id, EntityDto.Of);
            return Results.Ok(findings.Select(f => new PolicyFindingDto(
                f.Id, f.RuleId, f.Severity, f.Message, subjects.GetValueOrDefault(f.SubjectId), f.SubjectId, f.FirstSeenAt, f.LastSeenAt, f.ResolvedAt)));
        }).WithName("ListPolicyFindings");

        policy.MapGet("/summary", async (BindexDbContext db, CancellationToken ct) =>
            Results.Ok(await db.PolicyFindings.AsNoTracking()
                .Where(f => f.ResolvedAt == null)
                .GroupBy(f => new { f.RuleId, f.Severity })
                .Select(g => new PolicySummaryDto(g.Key.RuleId, g.Key.Severity, g.Count()))
                .ToListAsync(ct)))
            .WithName("PolicySummary");

        policy.MapPost("/evaluate", async (PolicyAlerts alerts, TimeProvider clock, CancellationToken ct) =>
        {
            var result = await alerts.EvaluateAndAlertAsync(clock.GetUtcNow(), ct);
            return Results.Ok(new PolicyRunDto(result.At, result.New.Count, result.StillOpen, result.Resolved));
        }).WithName("EvaluatePolicies");

        return api;
    }
}
