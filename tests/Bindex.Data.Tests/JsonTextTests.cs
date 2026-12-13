using Bindex.Data.Store;

namespace Bindex.Data.Tests;

public class JsonTextTests
{
    [Theory]
    [InlineData("{}", "{ }", true)]
    [InlineData("{\"a\":1,\"b\":2}", "{\"b\":2,\"a\":1}", true)]
    [InlineData("{\"a\":1}", "{\"a\":2}", false)]
    [InlineData("{\"a\":\"x\"}", "{\"a\":\"X\"}", false)]
    public void ComparesJsonBySemantics(string left, string right, bool expected)
    {
        Assert.Equal(expected, JsonText.SemanticallyEqual(left, right));
    }

    [Fact]
    public void NullOnlyEqualsNull()
    {
        Assert.True(JsonText.SemanticallyEqual(null, null));
        Assert.False(JsonText.SemanticallyEqual("{}", null));
    }
}
