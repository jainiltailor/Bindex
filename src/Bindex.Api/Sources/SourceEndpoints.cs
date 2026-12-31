using System.Text.Json;
using System.Text.RegularExpressions;
using Bindex.Api.Contracts;
using Bindex.Connectors;
using Bindex.Connectors.Profiling;
using Bindex.Core.Mapping;
using Bindex.Data;
using Bindex.Data.Store;
using Bindex.Pipeline;
using Microsoft.EntityFrameworkCore;

namespace Bindex.Api.Sources;

public sealed record SourceDto(
    Guid Id,
    string Name,
    string Kind,
    string? ConnectionRef,
    JsonElement Settings,
    bool Enabled,
    int ScheduleMinutes,
    string? PausedReason,
    DateTimeOffset? LastSyncAt,
    string? LastStatus,
    string? LastError,
    string? MappingYaml)
{
    public static SourceDto Of(SourceSystem s, bool includeMapping) => new(
        s.Id, s.Name, s.Kind, s.ConnectionRef, Bindex.Api.Contracts.Json.Parse(s.Settings) ?? default, s.Enabled, s.ScheduleMinutes,
        s.PausedReason, s.LastSyncAt, s.LastStatus, s.LastError, includeMapping ? s.MappingYaml : null);
}

/// <summary>What a person submits to add or change a source. Connection strings are never accepted here.</summary>
public sealed record SourceRequest(
    string Name,
    string Kind,
    string? ConnectionRef,
    JsonElement? Settings,
    string MappingYaml,
    int ScheduleMinutes = 60,
    bool Enabled = true);

public sealed record DiscoveryDto(
    IReadOnlyList<SourceObject> Objects,
    IReadOnlyDictionary<string, IReadOnlyList<ColumnProfile>> Profiles,
    IReadOnlyList<MappingError> MappingErrors);

/// <summary>Register, test, inspect, resume and sync sources.</summary>
public static partial class SourceEndpoints
{
    private const int ProfileRows = 1000;
    private const int MaxProfiledObjects = 25;

    public static RouteGroupBuilder MapSourceEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        var sources = api.MapGroup("/sources").WithTags("Sources");

        sources.MapGet("/", async (BindexDbContext db, CancellationToken ct) =>
            Results.Ok((await db.Sources.AsNoTracking().OrderBy(s => s.CreatedAt).ToListAsync(ct)).Select(s => SourceDto.Of(s, false))))
            .WithName("ListSources");

        sources.MapGet("/{id:guid}", async (Guid id, BindexDbContext db, CancellationToken ct) =>
            await db.Sources.AsNoTracking().SingleOrDefaultAsync(s => s.Id == id, ct) is { } source
                ? Results.Ok(SourceDto.Of(source, true))
                : Results.NotFound())
            .WithName("GetSource");

        sources.MapPost("/", async (SourceRequest request, BindexDbContext db, TimeProvider time, CancellationToken ct) =>
        {
            if (Validate(request) is { } problems)
            {
                return Results.ValidationProblem(problems);
            }

            var existing = await db.Sources.SingleOrDefaultAsync(s => s.Name == request.Name, ct);
            if (existing is not null && existing.Kind != SourceSystem.UnregisteredKind)
            {
                return Results.Conflict(new { error = $"A source named '{request.Name}' already exists." });
            }

            // A name already seen in mapped data (but never registered) is adopted, so its provenance keeps its history.
            var source = existing ?? new SourceSystem { Id = Guid.CreateVersion7(), Name = request.Name, Kind = request.Kind, CreatedAt = time.GetUtcNow() };
            source.Kind = request.Kind;
            Apply(source, request);
            if (existing is null)
            {
                db.Sources.Add(source);
            }

            await db.SaveChangesAsync(ct);
            return Results.Created($"/api/sources/{source.Id}", SourceDto.Of(source, true));
        }).WithName("CreateSource");

        sources.MapPut("/{id:guid}", async (Guid id, SourceRequest request, BindexDbContext db, CancellationToken ct) =>
        {
            var source = await db.Sources.SingleOrDefaultAsync(s => s.Id == id, ct);
            if (source is null)
            {
                return Results.NotFound();
            }

            if (Validate(request) is { } problems)
            {
                return Results.ValidationProblem(problems);
            }

            if (request.Name != source.Name || request.Kind != source.Kind)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["name"] = ["A source's name and kind cannot change. Add a new source instead."] });
            }

            if (request.MappingYaml != source.MappingYaml)
            {
                source.SchemaFingerprint = null; // a new mapping reads new columns: take a fresh fingerprint
            }

            Apply(source, request);
            await db.SaveChangesAsync(ct);
            return Results.Ok(SourceDto.Of(source, true));
        }).WithName("UpdateSource");

        sources.MapDelete("/{id:guid}", async (Guid id, BindexDbContext db, CancellationToken ct) =>
            await db.Sources.Where(s => s.Id == id).ExecuteDeleteAsync(ct) > 0 ? Results.NoContent() : Results.NotFound())
            .WithName("DeleteSource");

        sources.MapPost("/{id:guid}/test", async (Guid id, BindexDbContext db, ConnectorFactory connectors, CancellationToken ct) =>
        {
            var source = await db.Sources.AsNoTracking().SingleOrDefaultAsync(s => s.Id == id, ct);
            if (source is null)
            {
                return Results.NotFound();
            }

            try
            {
                return Results.Ok(await connectors.Create(source).TestConnectionAsync(ct));
            }
            catch (InvalidOperationException ex)
            {
                return Results.Ok(new ConnectionTestResult(false, ex.Message, TimeSpan.Zero));
            }
        }).WithName("TestSource");

        sources.MapPost("/{id:guid}/discover", async (Guid id, BindexDbContext db, ConnectorFactory connectors, CancellationToken ct) =>
        {
            var source = await db.Sources.AsNoTracking().SingleOrDefaultAsync(s => s.Id == id, ct);
            if (source is null)
            {
                return Results.NotFound();
            }

            var connector = connectors.Create(source);
            var schema = await connector.DiscoverSchemaAsync(ct);
            var profiles = new Dictionary<string, IReadOnlyList<ColumnProfile>>(StringComparer.Ordinal);
            foreach (var target in schema.Objects.Take(MaxProfiledObjects))
            {
                profiles[target.Ref.ToString()] = await ColumnProfiler.ProfileAsync(
                    connector.ExtractSnapshotAsync(target.Ref, new ExtractOptions(PageSize: ProfileRows), ct), ProfileRows, ct);
            }

            var mappingErrors = source.MappingYaml is null ? [] : MappingLoader.Load(source.MappingYaml, schema).Errors;
            return Results.Ok(new DiscoveryDto(schema.Objects, profiles, mappingErrors));
        }).WithName("DiscoverSource");

        sources.MapPost("/{id:guid}/resume", async (Guid id, BindexDbContext db, CancellationToken ct) =>
        {
            var source = await db.Sources.SingleOrDefaultAsync(s => s.Id == id, ct);
            if (source is null)
            {
                return Results.NotFound();
            }

            source.PausedReason = null;
            source.SchemaFingerprint = null; // the reviewed schema becomes the new baseline
            source.LastStatus = null;
            await db.SaveChangesAsync(ct);
            return Results.Ok(SourceDto.Of(source, false));
        }).WithName("ResumeSource");

        api.MapPost("/sync", async (SyncRunner runner, CancellationToken ct) => Results.Ok(await runner.RunAsync(ct: ct)))
            .WithTags("Sources").WithName("SyncNow");

        return api;
    }

    private static Dictionary<string, string[]>? Validate(SourceRequest request)
    {
        var problems = new Dictionary<string, string[]>();
        if (string.IsNullOrWhiteSpace(request.Name) || !NameRegex().IsMatch(request.Name))
        {
            problems["name"] = ["Use 1 to 64 lower-case letters, digits or underscores."];
        }

        if (!ConnectorFactory.SupportedKinds.Contains(request.Kind))
        {
            problems["kind"] = [$"Kind must be one of: {string.Join(", ", ConnectorFactory.SupportedKinds)}."];
        }
        else if (request.Kind == "csv")
        {
            try
            {
                var settings = ConnectorFactory.ReadCsvSettings(request.Settings?.GetRawText() ?? "{}");
                if (string.IsNullOrWhiteSpace(settings.Path))
                {
                    problems["settings"] = ["CSV sources need settings.path."];
                }
            }
            catch (JsonException ex)
            {
                problems["settings"] = [ex.Message];
            }
        }
        else if (request.Kind == "rest")
        {
            try
            {
                var settings = ConnectorFactory.ReadRestSettings(request.Settings?.GetRawText() ?? "{}");
                if (!Uri.TryCreate(settings.BaseUrl, UriKind.Absolute, out var url) || (url.Scheme != Uri.UriSchemeHttps && !settings.AllowHttp))
                {
                    problems["settings"] = ["REST sources need settings.base_url, an https:// address."];
                }
                else if (settings.Objects is not { Count: > 0 } || settings.Objects.Any(o => string.IsNullOrWhiteSpace(o.Name) || o.Key is not { Count: > 0 }))
                {
                    problems["settings"] = ["REST sources need settings.objects, each with a name, a path and key fields."];
                }
            }
            catch (JsonException ex)
            {
                problems["settings"] = [ex.Message];
            }
        }
        else if (request.Kind == "entra")
        {
            try
            {
                var settings = ConnectorFactory.ReadEntraSettings(request.Settings?.GetRawText() ?? "{}");
                if (string.IsNullOrWhiteSpace(settings.TenantId) || string.IsNullOrWhiteSpace(settings.ClientId))
                {
                    problems["settings"] = ["Entra ID sources need settings.tenant_id and settings.client_id."];
                }
                else
                {
                    _ = Bindex.Connectors.Rest.EntraIdPreset.TokenEndpoint(settings);
                }
            }
            catch (Exception ex) when (ex is JsonException or ArgumentException)
            {
                problems["settings"] = [ex.Message];
            }

            if (string.IsNullOrWhiteSpace(request.ConnectionRef))
            {
                problems["connectionRef"] = ["Entra ID sources need a connectionRef: the configuration key that holds the app's client secret."];
            }
        }
        else if (string.IsNullOrWhiteSpace(request.ConnectionRef))
        {
            problems["connectionRef"] = ["Database sources need a connectionRef: the configuration key that holds the connection string."];
        }

        if (request.ScheduleMinutes is < 5 or > 10_080)
        {
            problems["scheduleMinutes"] = ["Schedule must be between 5 minutes and 7 days."];
        }

        var mapping = MappingLoader.Load(request.MappingYaml ?? string.Empty);
        if (!mapping.Succeeded)
        {
            problems["mappingYaml"] = [.. mapping.Errors.Select(e => e.ToString())];
        }
        else if (mapping.Mapping!.Source != request.Name)
        {
            problems["mappingYaml"] = [$"The mapping's 'source' ({mapping.Mapping.Source}) must equal the source name ({request.Name})."];
        }

        return problems.Count == 0 ? null : problems;
    }

    private static void Apply(SourceSystem source, SourceRequest request)
    {
        source.ConnectionRef = string.IsNullOrWhiteSpace(request.ConnectionRef) ? null : request.ConnectionRef;
        source.Settings = request.Settings?.GetRawText() ?? "{}";
        source.MappingYaml = request.MappingYaml;
        source.ScheduleMinutes = request.ScheduleMinutes;
        source.Enabled = request.Enabled;
    }

    [GeneratedRegex("^[a-z0-9_]{1,64}$")]
    private static partial Regex NameRegex();
}
