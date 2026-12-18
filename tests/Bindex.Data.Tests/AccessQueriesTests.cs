using Bindex.Core.Model;
using Bindex.Data.Queries;
using Bindex.Data.Store;
using Bindex.Data.Sync;
using Bindex.DemoEstate;
using Microsoft.EntityFrameworkCore;

namespace Bindex.Data.Tests;

public class AccessQueriesTests
{
    private static readonly DateTimeOffset Day1 = new(2026, 1, 5, 9, 0, 0, TimeSpan.Zero);

    [PostgresFact]
    public async Task NestedGroupsPassGrantsDownAndCyclesAreHarmless()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.CreateContext();
        var store = new GraphStore(db);
        var access = new AccessQueries(db);

        var user = await store.AddEntityAsync(EntityType.User, "ann@example.com", "Ann", Day1);
        var team = await store.AddEntityAsync(EntityType.Group, "team", "Team", Day1);
        var department = await store.AddEntityAsync(EntityType.Group, "department", "Department", Day1);
        var everyone = await store.AddEntityAsync(EntityType.Group, "everyone", "Everyone", Day1);
        var site = await store.AddEntityAsync(EntityType.Resource, "site:LDN-01", "Site LDN-01", Day1);
        var allSites = await store.AddEntityAsync(EntityType.Resource, "site:*", "All sites", Day1);

        await store.OpenEdgeAsync(AccessQueries.MembershipEdgeType, user.Id, team.Id, LinkDerivation.Explicit, Confidence.Certain, Day1);
        await store.OpenEdgeAsync(AccessQueries.MembershipEdgeType, team.Id, department.Id, LinkDerivation.Explicit, Confidence.Certain, Day1);
        await store.OpenEdgeAsync(AccessQueries.MembershipEdgeType, department.Id, everyone.Id, LinkDerivation.Explicit, Confidence.Certain, Day1);
        await store.OpenEdgeAsync(AccessQueries.MembershipEdgeType, everyone.Id, team.Id, LinkDerivation.Explicit, Confidence.Certain, Day1);
        await store.OpenGrantAsync(user.Id, "view", site.Id, LinkDerivation.Explicit, Confidence.Certain, Day1);
        await store.OpenGrantAsync(department.Id, "configure", site.Id, LinkDerivation.Explicit, Confidence.Certain, Day1);
        await store.OpenGrantAsync(everyone.Id, "view", allSites.Id, LinkDerivation.Explicit, Confidence.Certain, Day1);

        var effective = await access.GetEffectiveAccessAsync(user.Id);

        Assert.Equal([team.Id, department.Id, everyone.Id], effective.Groups);
        Assert.False(effective.Truncated);
        Assert.Collection(effective.Grants,
            direct => Assert.Empty(direct.Via),
            viaDepartment => Assert.Equal([team.Id, department.Id], viaDepartment.Via),
            viaEveryone =>
            {
                Assert.Equal([team.Id, department.Id, everyone.Id], viaEveryone.Via);
                Assert.True(viaEveryone.Wildcard);
            });

        var holders = await access.GetHoldersAsync(site.Id);
        var annHolds = holders.Where(h => h.EntityId == user.Id).ToList();
        Assert.Equal(3, annHolds.Count);
        Assert.Contains(annHolds, h => h.Grant.Privilege == "configure" && h.Via.SequenceEqual([team.Id, department.Id]));
        Assert.Contains(annHolds, h => h.Wildcard && h.Via.SequenceEqual([team.Id, department.Id, everyone.Id]));

        // Everyone is a member of Team, so through the cycle it also reaches Department's grant, once.
        Assert.Single(holders, h => h.EntityId == everyone.Id && h.Grant.Privilege == "configure");
    }

    [PostgresFact]
    public async Task DemoEffectiveAccessMatchesTheGroundTruth()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.CreateContext();
        var (identities, links) = await DemoSnapshots.BuildAsync(day2: false);
        await new SnapshotApplier(db, new AuditLog(db)).ApplyAsync(identities, links, DemoSnapshots.Day1);
        var access = new AccessQueries(db);

        var truth = GroundTruth.Load(Writers.GroundTruthLinks(DemoSnapshots.Estate));
        var ids = await db.Entities.AsNoTracking().ToDictionaryAsync(e => e.Id, e => $"{e.Type}:{e.CanonicalKey}");
        var users = ids.Where(e => e.Value.StartsWith("User:", StringComparison.Ordinal)).ToList();
        Assert.Equal(truth.Users.Count, users.Count);

        var expectedHolders = new Dictionary<string, HashSet<string>>();
        var deepestPath = 0;
        foreach (var (id, user) in users)
        {
            var expectedGroups = truth.GroupsOf(user);
            var expectedGrants = truth.GrantsOf(user, expectedGroups);
            var effective = await access.GetEffectiveAccessAsync(id);
            deepestPath = Math.Max(deepestPath, effective.Grants.Select(g => g.Via.Count).DefaultIfEmpty().Max());

            Assert.Equal(expectedGroups.Order(), effective.Groups.Select(g => ids[g]).Order());
            Assert.Equal(expectedGrants.Order(), effective.Grants.Select(g => $"{g.Grant.Privilege} {ids[g.Grant.ResourceId]}").Distinct().Order());

            foreach (var grant in expectedGrants)
            {
                var resource = grant[(grant.IndexOf(' ', StringComparison.Ordinal) + 1)..];
                (expectedHolders.TryGetValue(resource, out var set) ? set : expectedHolders[resource] = []).Add(user);
            }
        }

        Assert.True(deepestPath >= 2, "the demo should exercise groups nested in groups");

        // Who can reach each site: everyone granted the site itself, plus everyone granted all sites.
        var allSites = expectedHolders.GetValueOrDefault("Resource:site:*") ?? [];
        foreach (var (id, site) in ids.Where(e => e.Value.StartsWith("Resource:site:", StringComparison.Ordinal) && !e.Value.EndsWith('*')))
        {
            var expected = (expectedHolders.GetValueOrDefault(site) ?? []).Union(allSites).Order();
            var holders = await access.GetHoldersAsync(id);
            Assert.Equal(expected, holders.Select(h => ids[h.EntityId]).Where(k => k.StartsWith("User:", StringComparison.Ordinal)).Distinct().Order());
        }
    }

    /// <summary>ground_truth_links.csv, keyed as "Type:key".</summary>
    private sealed record GroundTruth(
        IReadOnlySet<string> Users,
        ILookup<string, string> MemberOf,
        ILookup<string, (string Privilege, string Resource)> Grants)
    {
        public static GroundTruth Load(string csv)
        {
            var rows = csv.Split('\n', StringSplitOptions.RemoveEmptyEntries).Skip(1).Select(l => l.TrimEnd('\r').Split(',')).ToList();
            var memberOf = rows.Where(r => r[0] == "MEMBER_OF").ToLookup(r => $"{r[1]}:{r[2]}", r => $"{r[3]}:{r[4]}");
            var grants = rows.Where(r => r[0] == "GRANT").ToLookup(r => $"{r[1]}:{r[2]}", r => (r[5], $"{r[3]}:{r[4]}"));
            var users = DemoSnapshots.Estate.People.Select(p => $"User:{p.Email}").ToHashSet();
            return new GroundTruth(users, memberOf, grants);
        }

        public HashSet<string> GroupsOf(string principal)
        {
            var groups = new HashSet<string>();
            var frontier = new Queue<string>([principal]);
            while (frontier.TryDequeue(out var next))
            {
                foreach (var parent in MemberOf[next].Where(groups.Add))
                {
                    frontier.Enqueue(parent);
                }
            }

            groups.Remove(principal);
            return groups;
        }

        public HashSet<string> GrantsOf(string user, HashSet<string> groups) =>
            [.. groups.Append(user).SelectMany(p => Grants[p]).Select(g => $"{g.Privilege} {g.Resource}")];
    }
}
