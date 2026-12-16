using Bindex.Connectors;
using Bindex.Core.Mapping;
using Bindex.Core.Model;
using Bindex.Core.Resolution;

namespace Bindex.Core.Tests.Resolution;

public class LinkResolverTests
{
    private static readonly SourceRowRef Row = new("test", new SourceObjectRef(null, "t"), "1");

    private static MappedEntity Device(string mac, string serial, string? status = "active", string source = "test") =>
        new(EntityType.Device, mac, new Dictionary<string, string> { ["serial"] = serial }, mac, status,
            new Dictionary<string, string?>(), Row with { Source = source, RowKey = mac + serial });

    private static MappedEntity User(string email) =>
        new(EntityType.User, email, new Dictionary<string, string>(), email, null, new Dictionary<string, string?>(), Row);

    [Fact]
    public void AmbiguousMatchKeysGoToReview()
    {
        var identities = IdentityResolver.Resolve([Device("aa", "S1"), Device("bb", "S1"), User("u@x.com")]);
        var resolver = new LinkResolver(identities);

        var result = resolver.Resolve([], [new MappedGrant(
            new EndpointValue(EntityType.User, null, "u@x.com"), "view", new EndpointValue(EntityType.Device, "serial", "S1"), null, Row)]);

        Assert.Empty(result.Grants);
        var item = Assert.Single(result.Review);
        Assert.Equal("ambiguous-endpoint", item.Kind);
        Assert.Contains("aa", item.Description, StringComparison.Ordinal);
        Assert.Contains("bb", item.Description, StringComparison.Ordinal);
    }

    [Fact]
    public void UnknownKeysGoToReview()
    {
        var resolver = new LinkResolver(IdentityResolver.Resolve([Device("aa", "S1")]));

        var result = resolver.Resolve(
            [new MappedRelationship("ASSIGNED_TO", new EndpointValue(EntityType.Device, null, "aa"), new EndpointValue(EntityType.User, null, "ghost@x.com"), new Dictionary<string, string?>(), Row)],
            []);

        Assert.Empty(result.Relationships);
        Assert.Equal("unresolved-endpoint", Assert.Single(result.Review).Kind);
    }

    [Fact]
    public void DuplicateLinksMergeTheirEvidence()
    {
        var resolver = new LinkResolver(IdentityResolver.Resolve([Device("aa", "S1"), User("u@x.com")]));
        var link = new MappedRelationship("ASSIGNED_TO", new EndpointValue(EntityType.Device, null, "aa"),
            new EndpointValue(EntityType.User, null, "u@x.com"), new Dictionary<string, string?>(), Row);

        var result = resolver.Resolve([link, link with { Origin = Row with { RowKey = "2" } }], []);

        Assert.Equal(2, Assert.Single(result.Relationships).Evidence.Count);
    }

    [Fact]
    public void MoreTrustedSourcesWinSurvivorship()
    {
        var policy = new SurvivorshipPolicy { SourcePriority = ["assets", "cmdb"] };
        var fromCmdb = Device("aa", "S1", "retired", "cmdb") with { DisplayName = "cmdb name" };
        var fromAssets = Device("aa", "S1", "active", "assets") with { DisplayName = "asset name" };

        var device = Assert.Single(IdentityResolver.Resolve([fromCmdb, fromAssets], policy).Entities);

        Assert.Equal("asset name", device.DisplayName);
        Assert.Equal("active", device.Status);
        Assert.Equal("assets", device.PrimaryOrigin.Source);
    }

    [Fact]
    public void NothingIsMergedOnSimilarity()
    {
        var identities = IdentityResolver.Resolve([User("ava.shah@x.com"), User("ava.shah2@x.com")]);

        Assert.Equal(2, identities.Entities.Count);
    }
}
