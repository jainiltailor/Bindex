using Bindex.Data.Sync;

namespace Bindex.Data.Tests;

public class CanonicalJsonTests
{
    [Fact]
    public void SortsKeysAndDropsWhitespace()
    {
        Assert.Equal("{\"a\":1,\"b\":{\"c\":2,\"d\":[3,{\"e\":4,\"f\":5}]}}",
            CanonicalJson.Canonicalize("{ \"b\": { \"d\": [3, {\"f\":5, \"e\":4}], \"c\": 2 }, \"a\": 1 }"));
    }

    [Fact]
    public void KeepsNull()
    {
        Assert.Null(CanonicalJson.Canonicalize(null));
        Assert.Equal("null", CanonicalJson.Canonicalize("null"));
    }
}
