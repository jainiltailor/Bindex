using Bindex.Api.Contracts;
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

        return api;
    }
}
