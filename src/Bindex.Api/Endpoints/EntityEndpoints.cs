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

        entities.MapGet("/{id:guid}/timeline", async (Guid id, int? limit, AuditQueries audit, CancellationToken ct) =>
            Results.Ok((await audit.TimelineAsync(id, limit ?? 200, ct)).Select(AuditEntryDto.Of)))
            .WithName("GetEntityTimeline");

        return api;
    }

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
