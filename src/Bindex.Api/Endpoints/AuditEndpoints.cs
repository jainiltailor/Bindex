using Bindex.Api.Auth;
using Bindex.Api.Contracts;
using Bindex.Data;
using Bindex.Data.Export;
using Bindex.Data.Queries;
using Bindex.Data.Sync;
using Microsoft.EntityFrameworkCore;

namespace Bindex.Api.Endpoints;

/// <summary>Read the audit log and verify its hash chain.</summary>
public static class AuditEndpoints
{
    public static RouteGroupBuilder MapAuditEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        var audit = api.MapGroup("/audit").WithTags("Audit");

        audit.MapGet("/", async (int? limit, long? beforeId, string? eventType, AuditQueries queries, CancellationToken ct) =>
            Results.Ok((await queries.RecentAsync(limit ?? 100, beforeId, eventType, ct)).Select(AuditEntryDto.Of)))
            .WithName("ListAuditEvents");

        audit.MapGet("/verify", async (long? expectedHeadId, string? expectedHeadHash, AuditLog log, CancellationToken ct) =>
        {
            if (expectedHeadId.HasValue != !string.IsNullOrWhiteSpace(expectedHeadHash))
            {
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["expectedHeadHash"] = ["Give both expectedHeadId and expectedHeadHash, or neither."],
                });
            }

            var expected = expectedHeadId is { } id ? new ChainHead(id, expectedHeadHash!.Trim()) : null;
            return Results.Ok(await log.VerifyAsync(expected, ct));
        })
            .WithName("VerifyAuditChain");

        audit.MapGet("/export", (string? format, DateTimeOffset? from, DateTimeOffset? to, AuditExporter exporter, TimeProvider clock) =>
        {
            if (!TryParseFormat(format, out var parsed))
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["format"] = ["Use 'csv' or 'ndjson'."] });
            }

            var stamp = clock.GetUtcNow().ToString("yyyyMMdd'T'HHmmss'Z'", System.Globalization.CultureInfo.InvariantCulture);
            var (contentType, extension) = parsed == AuditExportFormat.Csv ? ("text/csv", "csv") : ("application/x-ndjson", "ndjson");
            return Results.Stream(
                stream => exporter.WriteAsync(stream, parsed, from, to),
                contentType,
                $"bindex-audit-{stamp}.{extension}");
        }).RequireAuthorization(BindexPolicies.Audit).WithName("ExportAudit");

        audit.MapGet("/report", async (DateTimeOffset? from, DateTimeOffset? to, AuditExporter exporter, TimeProvider clock, CancellationToken ct) =>
            Results.Ok(await exporter.ReportAsync(from, to, clock.GetUtcNow(), ct)))
            .RequireAuthorization(BindexPolicies.Audit)
            .WithName("AuditRangeReport");

        // Retention: what has been archived, and running it now (it also runs daily in the worker when configured).
        audit.MapGet("/checkpoints", async (BindexDbContext db, CancellationToken ct) =>
            Results.Ok((await db.AuditCheckpoints.AsNoTracking().OrderBy(c => c.LastEventId).ToListAsync(ct)).Select(AuditCheckpointDto.Of)))
            .RequireAuthorization(BindexPolicies.Audit)
            .WithName("ListAuditCheckpoints");

        audit.MapPost("/retention/run", async (AuditRetention retention, TimeProvider clock, CancellationToken ct) =>
        {
            var result = await retention.RunAsync(clock.GetUtcNow(), ct);
            return Results.Ok(new AuditRetentionDto(result.Ran, result.Reason, result.Checkpoint is null ? null : AuditCheckpointDto.Of(result.Checkpoint)));
        }).RequireAuthorization(BindexPolicies.Admin).WithName("RunAuditRetention");

        return api;
    }

    private static bool TryParseFormat(string? text, out AuditExportFormat format)
    {
        format = AuditExportFormat.Csv;
        if (string.IsNullOrWhiteSpace(text) || text.Equals("csv", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (text.Equals("ndjson", StringComparison.OrdinalIgnoreCase) || text.Equals("jsonl", StringComparison.OrdinalIgnoreCase))
        {
            format = AuditExportFormat.Ndjson;
            return true;
        }

        return false;
    }
}
