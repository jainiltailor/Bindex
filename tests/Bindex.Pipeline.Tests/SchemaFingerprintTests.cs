using Bindex.Connectors;
using Bindex.Core.Mapping;

namespace Bindex.Pipeline.Tests;

public class SchemaFingerprintTests
{
    private static readonly CompiledMapping Mapping = MappingLoader.Load("""
        source: s
        entities:
          - type: User
            from: people
            key: norm_email(email)
            display_name: name
        """).Mapping!;

    private static SourceSchema Schema(params SourceColumn[] columns) =>
        new([new SourceObject(new SourceObjectRef(null, "people"), columns, [], [], null)], DateTimeOffset.UtcNow);

    [Fact]
    public void ListsOnlyTheColumnsTheMappingReads()
    {
        var columns = SchemaFingerprint.ReferencedColumns(Mapping);

        Assert.Equal(["email", "name"], columns[new SourceObjectRef(null, "people")].Order(StringComparer.Ordinal));
    }

    [Fact]
    public void IgnoresUnrelatedColumns()
    {
        var before = SchemaFingerprint.Compute(Mapping, Schema(new SourceColumn("email", "text", false, 1), new SourceColumn("name", "text", true, 2)));
        var after = SchemaFingerprint.Compute(Mapping, Schema(new SourceColumn("email", "text", false, 1), new SourceColumn("name", "text", true, 2), new SourceColumn("extra", "int", true, 3)));

        Assert.Equal(before, after);
    }

    [Fact]
    public void ChangesWhenAMappedColumnIsRetypedOrMissing()
    {
        var baseline = SchemaFingerprint.Compute(Mapping, Schema(new SourceColumn("email", "text", false, 1), new SourceColumn("name", "text", true, 2)));

        Assert.NotEqual(baseline, SchemaFingerprint.Compute(Mapping, Schema(new SourceColumn("email", "varchar(50)", false, 1), new SourceColumn("name", "text", true, 2))));
        Assert.NotEqual(baseline, SchemaFingerprint.Compute(Mapping, Schema(new SourceColumn("email", "text", false, 1))));
    }
}
