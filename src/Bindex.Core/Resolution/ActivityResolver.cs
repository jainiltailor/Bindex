using Bindex.Core.Mapping;
using Bindex.Core.Model;

namespace Bindex.Core.Resolution;

/// <summary>An activity event whose actor (and target, if any) resolved to canonical entities.</summary>
public sealed record ResolvedActivity(
    string EventKey,
    DateTimeOffset OccurredAt,
    string EventType,
    EntityRef Actor,
    EntityRef? Target,
    IReadOnlyDictionary<string, string?> Details,
    SourceRowRef Origin);

/// <summary>Settings for turning repeated activity into inferred relationships.</summary>
/// <param name="WindowDays">How far back from the newest event to look.</param>
/// <param name="MinActiveDays">Distinct days with activity needed before a link is inferred.</param>
public sealed record ActivityInferenceOptions(int WindowDays = 30, int MinActiveDays = 5)
{
    public const string UsesType = "USES";

    /// <summary>Confidence given to a link inferred from activity.</summary>
    public static readonly Confidence Confidence = new(0.8);
}

/// <summary>
/// Resolves activity events against the identities, and infers <c>USES</c> links from them: a person active on the same
/// device or application on enough distinct days in the window. Inferred links carry the events behind them as evidence.
/// </summary>
public static class ActivityResolver
{
    private const int MaxEvidence = 20;

    public static (IReadOnlyList<ResolvedActivity> Activities, IReadOnlyList<ReviewItem> Review) Resolve(
        LinkResolver links, IEnumerable<MappedActivity> activities)
    {
        ArgumentNullException.ThrowIfNull(links);
        ArgumentNullException.ThrowIfNull(activities);
        var resolved = new List<ResolvedActivity>();
        var review = new List<ReviewItem>();
        foreach (var activity in activities)
        {
            var actor = links.ResolveEndpoint(activity.Actor);
            if (actor.Entity is null)
            {
                review.Add(new ReviewItem(
                    actor.Status == EndpointStatus.Ambiguous ? "ambiguous-endpoint" : "unresolved-endpoint",
                    $"'{activity.EventType}' activity: no single entity for {activity.Actor}", activity.Origin));
                continue;
            }

            EntityRef? target = null;
            if (activity.Target is not null)
            {
                var found = links.ResolveEndpoint(activity.Target);
                target = found.Entity;
            }

            resolved.Add(new ResolvedActivity(activity.EventKey, activity.OccurredAt, activity.EventType, actor.Entity, target, activity.Details, activity.Origin));
        }

        return (resolved, review);
    }

    public static IReadOnlyList<ResolvedRelationship> InferUses(IReadOnlyCollection<ResolvedActivity> activities, ActivityInferenceOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(activities);
        options ??= new ActivityInferenceOptions();
        if (activities.Count == 0)
        {
            return [];
        }

        var newest = activities.Max(a => a.OccurredAt);
        var from = newest.AddDays(-options.WindowDays);
        return
        [
            .. activities
                .Where(a => a.Target is not null && a.OccurredAt > from)
                .GroupBy(a => (a.Actor, Target: a.Target!))
                .Select(g => (g.Key, Days: g.Select(a => DateOnly.FromDateTime(a.OccurredAt.UtcDateTime)).Distinct().Count(), Events: g.OrderByDescending(a => a.OccurredAt).ToList()))
                .Where(x => x.Days >= options.MinActiveDays)
                .OrderBy(x => x.Key.Actor.Key, StringComparer.Ordinal)
                .ThenBy(x => x.Key.Target.Key, StringComparer.Ordinal)
                .Select(x => new ResolvedRelationship(
                    ActivityInferenceOptions.UsesType,
                    x.Key.Actor,
                    x.Key.Target,
                    LinkDerivation.Inferred,
                    ActivityInferenceOptions.Confidence,
                    new Dictionary<string, string?>(StringComparer.Ordinal) { ["rule"] = "uses-from-activity" },
                    [.. x.Events.Take(MaxEvidence).Select(e => e.Origin)])),
        ];
    }
}
