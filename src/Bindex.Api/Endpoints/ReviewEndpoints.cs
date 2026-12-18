using Bindex.Data;
using Bindex.Data.Store;
using Bindex.Pipeline;
using Microsoft.EntityFrameworkCore;

namespace Bindex.Api.Endpoints;

public sealed record ReviewItemDto(
    Guid Id,
    string Kind,
    string Description,
    string? Source,
    string? SourceObject,
    string? RowKey,
    string Status,
    DateTimeOffset FirstSeen,
    DateTimeOffset LastSeen,
    DateTimeOffset? ClosedAt)
{
    public static ReviewItemDto Of(ReviewRecord r) =>
        new(r.Id, r.Kind, r.Description, r.Source, r.SourceObject, r.RowKey, r.Status, r.FirstSeen, r.LastSeen, r.ClosedAt);
}

public sealed record ReviewSummaryDto(string Kind, string Status, int Count);

/// <summary>The review queue, and on-demand discovery of hidden links.</summary>
public static class ReviewEndpoints
{
    public static RouteGroupBuilder MapReviewEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        var review = api.MapGroup("/review").WithTags("Review");

        review.MapGet("/", async (string? status, string? kind, int? limit, BindexDbContext db, CancellationToken ct) =>
        {
            var wanted = status ?? ReviewStatus.Open;
            var items = await db.ReviewItems.AsNoTracking()
                .Where(r => r.Status == wanted && (kind == null || r.Kind == kind))
                .OrderByDescending(r => r.LastSeen).ThenBy(r => r.Kind).ThenBy(r => r.Description)
                .Take(Math.Clamp(limit ?? 200, 1, 1000))
                .ToListAsync(ct);
            return Results.Ok(items.Select(ReviewItemDto.Of));
        }).WithName("ListReviewItems");

        review.MapGet("/summary", async (BindexDbContext db, CancellationToken ct) =>
            Results.Ok(await db.ReviewItems.AsNoTracking()
                .GroupBy(r => new { r.Kind, r.Status })
                .Select(g => new ReviewSummaryDto(g.Key.Kind, g.Key.Status, g.Count()))
                .ToListAsync(ct)))
            .WithName("ReviewSummary");

        review.MapPost("/{id:guid}/dismiss", (Guid id, BindexDbContext db, TimeProvider time, CancellationToken ct) =>
            SetStatus(id, ReviewStatus.Dismissed, db, time, ct)).WithName("DismissReviewItem");

        review.MapPost("/{id:guid}/reopen", (Guid id, BindexDbContext db, TimeProvider time, CancellationToken ct) =>
            SetStatus(id, ReviewStatus.Open, db, time, ct)).WithName("ReopenReviewItem");

        api.MapPost("/discovery/links", async (double? minContainment, LinkDiscovery discovery, CancellationToken ct) =>
        {
            var threshold = minContainment ?? 0.8;
            if (threshold is < 0.5 or > 1)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["minContainment"] = ["Use a value between 0.5 and 1."] });
            }

            var result = await discovery.RunAsync(options: new Core.Discovery.InclusionDependencyFinder.Options(MinContainment: threshold), ct: ct);
            return Results.Ok(new
            {
                result.ColumnsScanned,
                result.SourcesScanned,
                result.Failures,
                Suggestions = result.Suggestions.Select(s => new
                {
                    Dependent = s.Dependent.ToString(),
                    Referenced = s.Referenced.ToString(),
                    s.Containment,
                    s.DependentDistinct,
                    s.Matched,
                    s.UnmatchedExamples,
                    Explanation = s.Describe(),
                }),
            });
        }).WithTags("Review").WithName("DiscoverLinks");

        return api;
    }

    private static async Task<IResult> SetStatus(Guid id, string status, BindexDbContext db, TimeProvider time, CancellationToken ct)
    {
        var item = await db.ReviewItems.SingleOrDefaultAsync(r => r.Id == id, ct);
        if (item is null)
        {
            return Results.NotFound();
        }

        item.Status = status;
        item.ClosedAt = status == ReviewStatus.Open ? null : time.GetUtcNow();
        await db.SaveChangesAsync(ct);
        return Results.Ok(ReviewItemDto.Of(item));
    }
}
