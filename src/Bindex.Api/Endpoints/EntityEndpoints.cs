using Bindex.Api.Contracts;
using Bindex.Core.Model;
using Bindex.Data.Queries;

namespace Bindex.Api.Endpoints;

/// <summary>Search entities, read one as of any moment, walk its neighbourhood, list its grants and timeline.</summary>
public static class EntityEndpoints
{
    public static RouteGroupBuilder MapEntityEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        var entities = api.MapGroup("/entities").WithTags("Entities");

        entities.MapGet("/", async (string? q, string? type, int? limit, GraphQueries queries, CancellationToken ct) =>
        {
            if (!TryParseType(type, out var entityType))
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["type"] = [$"Unknown type '{type}'. Use one of: {string.Join(", ", Enum.GetNames<EntityType>())}."] });
            }

            var found = await queries.SearchAsync(q, entityType, Math.Clamp(limit ?? 50, 1, 200), ct);
            return Results.Ok(found.Select(EntityDto.Of));
        }).WithName("SearchEntities");

        entities.MapGet("/{id:guid}", async (Guid id, DateTimeOffset? asOf, GraphQueries queries, CancellationToken ct) =>
            await queries.GetEntityAsync(id, asOf, ct) is { } entity ? Results.Ok(EntityDto.Of(entity)) : Results.NotFound())
            .WithName("GetEntity");

        entities.MapGet("/{id:guid}/graph", async (Guid id, int? depth, int? maxNodes, DateTimeOffset? asOf, GraphQueries queries, CancellationToken ct) =>
        {
            var d = depth ?? 1;
            var max = maxNodes ?? 200;
            if (d is < 1 or > GraphQueries.MaxDepth || max is < 1 or > 500)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["depth"] = [$"depth must be 1 to {GraphQueries.MaxDepth} and maxNodes 1 to 500."] });
            }

            if (await queries.GetEntityAsync(id, asOf, ct) is null)
            {
                return Results.NotFound();
            }

            var graph = await queries.GetNeighbourhoodAsync(id, d, max, asOf, ct);
            return Results.Ok(new GraphDto(graph.FocalEntityId, [.. graph.Nodes.Select(EntityDto.Of)], [.. graph.Edges.Select(EdgeDto.Of)], graph.Truncated));
        }).WithName("GetEntityGraph");

        entities.MapGet("/{id:guid}/grants", async (Guid id, DateTimeOffset? asOf, GraphQueries queries, CancellationToken ct) =>
        {
            var grants = await queries.GetGrantsAsync(id, asOf, ct);
            var related = (await queries.GetEntitiesAsync([.. grants.SelectMany(g => new[] { g.PrincipalId, g.ResourceId }).Distinct()], asOf, ct))
                .ToDictionary(e => e.Id);
            return Results.Ok(grants.Select(g => new GrantDto(
                g.Id,
                related.TryGetValue(g.PrincipalId, out var p) ? EntityDto.Of(p) : null,
                g.Privilege,
                related.TryGetValue(g.ResourceId, out var r) ? EntityDto.Of(r) : null,
                g.Derivation, g.Confidence, g.ValidFrom, g.ValidTo)));
        }).WithName("GetEntityGrants");

        entities.MapGet("/{id:guid}/access", async (Guid id, DateTimeOffset? asOf, GraphQueries queries, AccessQueries access, CancellationToken ct) =>
        {
            var principal = await queries.GetEntityAsync(id, asOf, ct);
            if (principal is null)
            {
                return Results.NotFound();
            }

            var effective = await access.GetEffectiveAccessAsync(id, asOf, ct);
            var related = await RelatedAsync(
                queries,
                effective.Groups.Concat(effective.Grants.SelectMany(g => new[] { g.Grant.PrincipalId, g.Grant.ResourceId })),
                asOf,
                ct);
            return Results.Ok(new EffectiveAccessDto(
                EntityDto.Of(principal),
                [.. effective.Groups.Where(related.ContainsKey).Select(g => related[g]).OrderBy(g => g.DisplayName, StringComparer.OrdinalIgnoreCase)],
                [.. effective.Grants.Select(g => new EffectiveGrantDto(Grant(g.Grant, related), [.. g.Via.Where(related.ContainsKey).Select(v => related[v])], g.Wildcard))],
                effective.Truncated));
        }).WithName("GetEffectiveAccess");

        entities.MapGet("/{id:guid}/holders", async (Guid id, string? type, DateTimeOffset? asOf, GraphQueries queries, AccessQueries access, CancellationToken ct) =>
        {
            if (!TryParseType(type, out var entityType))
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["type"] = [$"Unknown entity type '{type}'."] });
            }

            var holders = await access.GetHoldersAsync(id, asOf, ct);
            var related = await RelatedAsync(
                queries,
                holders.SelectMany(h => h.Via.Append(h.EntityId).Append(h.Grant.PrincipalId).Append(h.Grant.ResourceId)),
                asOf,
                ct);
            return Results.Ok(holders
                .Where(h => related.TryGetValue(h.EntityId, out var e) && (entityType is null || e.Type == entityType))
                .Select(h => new AccessHolderDto(related[h.EntityId], Grant(h.Grant, related), [.. h.Via.Where(related.ContainsKey).Select(v => related[v])], h.Wildcard)));
        }).WithName("GetResourceHolders");

        entities.MapGet("/{id:guid}/timeline", async (Guid id, int? limit, AuditQueries audit, CancellationToken ct) =>
            Results.Ok((await audit.TimelineAsync(id, limit ?? 200, ct)).Select(AuditEntryDto.Of)))
            .WithName("GetEntityTimeline");

        // Native activity (sign-ins, check-outs) where the entity was the actor or the target.
        entities.MapGet("/{id:guid}/activity", async (Guid id, int? limit, GraphQueries queries, AuditQueries audit, CancellationToken ct) =>
            await queries.GetEntityAsync(id, null, ct) is null
                ? Results.NotFound()
                : Results.Ok(await audit.ActivityAsync(id, limit ?? 100, ct)))
            .WithName("GetEntityActivity");

        // "Why is this here?": the source rows behind an entity, edge or grant.
        entities.MapGet("/{id:guid}/sources", async (Guid id, GraphQueries queries, ProvenanceQueries provenance, CancellationToken ct) =>
            await queries.GetEntityAsync(id, null, ct) is null
                ? Results.NotFound()
                : Results.Ok((await provenance.GetEntitySourcesAsync(id, ct)).Select(SourceRowDto.Of)))
            .WithName("GetEntitySources");

        api.MapGet("/edges/{id:guid}/evidence", async (Guid id, ProvenanceQueries provenance, CancellationToken ct) =>
            await provenance.GetEdgeAsync(id, ct) is { } edge ? Results.Ok(LinkProvenanceDto.Of(edge)) : Results.NotFound())
            .WithTags("Provenance")
            .WithName("GetEdgeEvidence");

        api.MapGet("/grants/{id:guid}/evidence", async (Guid id, ProvenanceQueries provenance, CancellationToken ct) =>
            await provenance.GetGrantAsync(id, ct) is { } grant ? Results.Ok(LinkProvenanceDto.Of(grant)) : Results.NotFound())
            .WithTags("Provenance")
            .WithName("GetGrantEvidence");

        return api;
    }

    private static async Task<Dictionary<Guid, EntityDto>> RelatedAsync(
        GraphQueries queries, IEnumerable<Guid> ids, DateTimeOffset? asOf, CancellationToken ct) =>
        (await queries.GetEntitiesAsync([.. ids.Distinct()], asOf, ct)).ToDictionary(e => e.Id, EntityDto.Of);

    private static GrantDto Grant(GrantSnapshot g, Dictionary<Guid, EntityDto> related) =>
        new(g.Id, related.GetValueOrDefault(g.PrincipalId), g.Privilege, related.GetValueOrDefault(g.ResourceId), g.Derivation, g.Confidence, g.ValidFrom, g.ValidTo);

    private static bool TryParseType(string? text, out EntityType? type)
    {
        type = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            return true;
        }

        if (Enum.TryParse<EntityType>(text, ignoreCase: true, out var parsed) && Enum.IsDefined(parsed))
        {
            type = parsed;
            return true;
        }

        return false;
    }
}
