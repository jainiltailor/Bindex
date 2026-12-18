using System.Security.Cryptography;
using System.Text;
using Bindex.Core.Resolution;
using Bindex.Data.Store;
using Microsoft.EntityFrameworkCore;

namespace Bindex.Data.Sync;

public static class ReviewKinds
{
    public const string MatchConflict = "match-conflict";
    public const string AmbiguousEndpoint = "ambiguous-endpoint";
    public const string UnresolvedEndpoint = "unresolved-endpoint";
    public const string MappingIssue = "mapping-issue";
}

/// <summary>A review item as a sync sees it, before it is matched with what is already stored.</summary>
public sealed record ReviewCandidate(string Kind, string Description, string? Source = null, string? SourceObject = null, string? RowKey = null)
{
    public string Fingerprint =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\u001f', Kind, Description, Source, SourceObject, RowKey))));
}

/// <summary>What recording a sync's review items changed.</summary>
public sealed record ReviewRecordReport(int Opened, int StillOpen, int Resolved);

/// <summary>
/// Keeps the review queue in step with the latest sync: new problems open items, problems seen again
/// stay as they are (a dismissed item stays dismissed), and open items no longer seen are resolved.
/// </summary>
public sealed class ReviewTracker(BindexDbContext db)
{
    public static IReadOnlyList<ReviewCandidate> FromSnapshot(ResolvedSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return
        [
            .. snapshot.Identities.Conflicts.Select(c => new ReviewCandidate(ReviewKinds.MatchConflict, c.ToString())),
            .. snapshot.Links.Review.Select(r => new ReviewCandidate(r.Kind, r.Description, r.Origin.Source, r.Origin.SourceObject.ToString(), r.Origin.RowKey)),
            .. snapshot.MappingIssues.Select(i => new ReviewCandidate(ReviewKinds.MappingIssue, $"{i.RulePath}: {i.Message}", i.Origin.Source, i.Origin.SourceObject.ToString(), i.Origin.RowKey)),
        ];
    }

    public async Task<ReviewRecordReport> RecordAsync(IReadOnlyList<ReviewCandidate> candidates, DateTimeOffset at, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        var byFingerprint = candidates.GroupBy(c => c.Fingerprint).ToDictionary(g => g.Key, g => g.First());
        var stored = await db.ReviewItems.ToDictionaryAsync(r => r.Fingerprint, ct);
        int opened = 0, stillOpen = 0, resolved = 0;

        foreach (var (fingerprint, candidate) in byFingerprint)
        {
            if (stored.TryGetValue(fingerprint, out var item))
            {
                item.LastSeen = at;
                if (item.Status == ReviewStatus.Resolved)
                {
                    item.Status = ReviewStatus.Open; // the problem came back
                    item.ClosedAt = null;
                    opened++;
                }
                else if (item.Status == ReviewStatus.Open)
                {
                    stillOpen++;
                }
            }
            else
            {
                db.ReviewItems.Add(new ReviewRecord
                {
                    Id = Guid.CreateVersion7(at),
                    Kind = candidate.Kind,
                    Fingerprint = fingerprint,
                    Description = Truncate(candidate.Description, 2000),
                    Source = candidate.Source,
                    SourceObject = candidate.SourceObject,
                    RowKey = candidate.RowKey is null ? null : Truncate(candidate.RowKey, 500),
                    FirstSeen = at,
                    LastSeen = at,
                });
                opened++;
            }
        }

        foreach (var item in stored.Values.Where(i => i.Status == ReviewStatus.Open && !byFingerprint.ContainsKey(i.Fingerprint)))
        {
            item.Status = ReviewStatus.Resolved;
            item.ClosedAt = at;
            resolved++;
        }

        await db.SaveChangesAsync(ct);
        return new ReviewRecordReport(opened, stillOpen, resolved);
    }

    private static string Truncate(string text, int max) => text.Length <= max ? text : text[..(max - 1)] + "…";
}
