using Bindex.Api.Auth;
using Bindex.Api.Contracts;
using Bindex.Data.Export;
using Bindex.Data.Queries;
using Bindex.Data.Sync;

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

        audit.MapGet("/verify", async (AuditLog log, CancellationToken ct) => Results.Ok(await log.VerifyAsync(ct)))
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
