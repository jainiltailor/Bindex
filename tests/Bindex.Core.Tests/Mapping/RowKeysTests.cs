using Bindex.Connectors;
using Bindex.Core.Mapping;

namespace Bindex.Core.Tests.Mapping;

public class RowKeysTests
{
    private static readonly SourceObjectRef Object = new("dbo", "things");

    [Fact]
    public void SingleKeyIsUsedAsItIs()
    {
        Assert.Equal("VC-123456", RowKeys.For(Row(new() { ["serial"] = "VC-123456" })));
        Assert.Equal("a|b", RowKeys.For(Row(new() { ["id"] = "a|b" })));
    }

    [Fact]
    public void CompositeKeysWithSeparatorsInsideValuesDoNotCollide()
    {
        var left = RowKeys.For(Row(new() { ["a"] = "x|y", ["b"] = "z" }));
        var right = RowKeys.For(Row(new() { ["a"] = "x", ["b"] = "y|z" }));

        Assert.NotEqual(left, right);
        Assert.Equal("x\\|y|z", left);
    }

    [Fact]
    public void MissingAndEmptyPartsAreDifferent()
    {
        Assert.NotEqual(
            RowKeys.For(Row(new() { ["a"] = null, ["b"] = "1" })),
            RowKeys.For(Row(new() { ["a"] = string.Empty, ["b"] = "1" })));
    }

    [Fact]
    public void KeylessRowsAreIdentifiedByTheirValues()
    {
        var row = new SourceRow(Object, new Dictionary<string, object?>(), new Dictionary<string, object?> { ["name"] = "cam", ["site"] = "NTG-01" });

        Assert.Equal("cam|NTG-01", RowKeys.For(row));
    }

    [Fact]
    public void LongKeysBecomeAStableHashThatFitsTheStore()
    {
        var wide = Enumerable.Range(0, 40).ToDictionary(i => $"c{i}", i => (object?)new string('v', 30));
        var row = new SourceRow(Object, new Dictionary<string, object?>(), wide);

        var key = RowKeys.For(row);

        Assert.StartsWith("sha256:", key, StringComparison.Ordinal);
        Assert.Equal(71, key.Length);
        Assert.Equal(key, RowKeys.For(row));
    }

    private static SourceRow Row(Dictionary<string, object?> key) => new(Object, key, key);
}
