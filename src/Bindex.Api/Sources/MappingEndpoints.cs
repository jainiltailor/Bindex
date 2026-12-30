using Bindex.Connectors;
using Bindex.Connectors.Profiling;
using Bindex.Core.Mapping;
using Bindex.Data;
using Bindex.Pipeline;
using Microsoft.EntityFrameworkCore;

namespace Bindex.Api.Sources;

/// <summary>Suggestions for every object of a source, plus a draft mapping built from the best one per object.</summary>
public sealed record SuggestionsDto(IReadOnlyList<ObjectSuggestion> Objects, string DraftYaml, IReadOnlyList<MappingError> DraftErrors);

/// <summary>Asks for a preview of a mapping against a source's real rows.</summary>
public sealed record PreviewRequest(string MappingYaml, int Limit = 20);

/// <summary>One entity a preview row produced, as it would be stored.</summary>
public sealed record PreviewEntityDto(
    string Type,
    string Key,
    IReadOnlyDictionary<string, string> MatchKeys,
    string DisplayName,
    string? Status,
    IReadOnlyDictionary<string, string?> Attributes,
    string SourceObject,
    string RowKey);

public sealed record PreviewIssueDto(string RulePath, string SourceObject, string RowKey, string Message);

/// <summary>The result of running a mapping over the first rows of each object it reads.</summary>
public sealed record PreviewDto(
    IReadOnlyList<MappingError> Errors,
    int RowsRead,
    IReadOnlyList<PreviewEntityDto> Entities,
    int Relationships,
    int Grants,
    IReadOnlyList<PreviewIssueDto> Issues);

/// <summary>Builds a mapping file from wizard choices: one or more entity rules for one source.</summary>
public sealed record DraftRequest(string Source, IReadOnlyList<EntityRule> Entities);

public sealed record DraftDto(string Yaml, IReadOnlyList<MappingError> Errors);

/// <summary>The guided mapping endpoints: suggest from profiles, preview on real rows, and write the YAML.</summary>
public static class MappingEndpoints
{
    private const int ProfileRows = 1000;
    private const int MaxObjects = 25;
    private const int MaxPreviewRows = 100;
    private const double DraftThreshold = 0.5;

    public static RouteGroupBuilder MapMappingEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);

        api.MapPost("/sources/{id:guid}/suggestions", async (Guid id, BindexDbContext db, ConnectorFactory connectors, CancellationToken ct) =>
        {
            var source = await db.Sources.AsNoTracking().SingleOrDefaultAsync(s => s.Id == id, ct);
            if (source is null)
            {
                return Results.NotFound();
            }

            var connector = connectors.Create(source);
            var schema = await connector.DiscoverSchemaAsync(ct);
            var suggestions = new List<ObjectSuggestion>();
            foreach (var target in schema.Objects.Take(MaxObjects))
            {
                var profiles = await ColumnProfiler.ProfileAsync(
                    connector.ExtractSnapshotAsync(target.Ref, new ExtractOptions(PageSize: ProfileRows), ct), ProfileRows, ct);
                suggestions.Add(MappingSuggester.Suggest(target, profiles));
            }

            var rules = suggestions
                .Where(s => s.Suggestions.Count > 0 && s.Suggestions[0].Confidence >= DraftThreshold)
                .Select(s => s.Suggestions[0].ToRule(s.SourceObject));
            var draft = MappingDraftWriter.Write(
                MappingDraftWriter.ForEntities(source.Name, rules),
                $"Draft mapping for {source.Name}, suggested from column profiles. Review every rule before saving.");
            var errors = MappingLoader.Load(draft, schema).Errors;
            return Results.Ok(new SuggestionsDto(suggestions, draft, errors));
        }).WithTags("Mapping").WithName("SuggestMapping");

        api.MapPost("/sources/{id:guid}/preview", async (Guid id, PreviewRequest request, BindexDbContext db, ConnectorFactory connectors, CancellationToken ct) =>
        {
            var source = await db.Sources.AsNoTracking().SingleOrDefaultAsync(s => s.Id == id, ct);
            if (source is null)
            {
                return Results.NotFound();
            }

            var connector = connectors.Create(source);
            var schema = await connector.DiscoverSchemaAsync(ct);
            var loaded = MappingLoader.Load(request.MappingYaml ?? string.Empty, schema);
            if (!loaded.Succeeded)
            {
                return Results.Ok(new PreviewDto(loaded.Errors, 0, [], 0, 0, []));
            }

            var limit = Math.Clamp(request.Limit, 1, MaxPreviewRows);
            var entities = new List<PreviewEntityDto>();
            var issues = new List<PreviewIssueDto>();
            int rows = 0, relationships = 0, grants = 0;
            foreach (var target in loaded.Mapping!.Objects.OrderBy(o => o.ToString(), StringComparer.Ordinal))
            {
                var read = 0;
                await foreach (var row in connector.ExtractSnapshotAsync(target, new ExtractOptions(PageSize: limit), ct))
                {
                    if (read++ >= limit)
                    {
                        break;
                    }

                    var output = MappingEngine.Apply(loaded.Mapping, row);
                    entities.AddRange(output.Entities.Select(e => new PreviewEntityDto(
                        e.Type.ToString(), e.Key, e.MatchKeys, e.DisplayName, e.Status, e.Attributes,
                        e.Origin.SourceObject.ToString(), e.Origin.RowKey)));
                    issues.AddRange(output.Issues.Select(i => new PreviewIssueDto(i.RulePath, i.Origin.SourceObject.ToString(), i.Origin.RowKey, i.Message)));
                    relationships += output.Relationships.Count;
                    grants += output.Grants.Count;
                }

                rows += Math.Min(read, limit);
            }

            return Results.Ok(new PreviewDto([], rows, entities, relationships, grants, issues));
        }).WithTags("Mapping").WithName("PreviewMapping");

        api.MapPost("/mappings/draft", (DraftRequest request) =>
        {
            if (string.IsNullOrWhiteSpace(request.Source))
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["source"] = ["A source name is needed."] });
            }

            var yaml = MappingDraftWriter.Write(MappingDraftWriter.ForEntities(request.Source, request.Entities ?? []));
            return Results.Ok(new DraftDto(yaml, MappingLoader.Load(yaml).Errors));
        }).WithTags("Mapping").WithName("DraftMapping");

        return api;
    }
}
