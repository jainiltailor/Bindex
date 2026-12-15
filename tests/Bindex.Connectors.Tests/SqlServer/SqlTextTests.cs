using Bindex.Connectors.SqlServer;

namespace Bindex.Connectors.Tests.SqlServer;

public class SqlTextTests
{
    private static readonly SourceObjectRef Cameras = new("cam", "Cameras");

    [Theory]
    [InlineData("Cameras", "[Cameras]")]
    [InlineData("Odd]Name", "[Odd]]Name]")]
    [InlineData("has space", "[has space]")]
    public void QuotesIdentifiers(string identifier, string expected)
    {
        Assert.Equal(expected, SqlText.Quote(identifier));
    }

    [Fact]
    public void QualifiesSchemaAndName()
    {
        Assert.Equal("[cam].[Cameras]", SqlText.QualifiedName(Cameras));
        Assert.Equal("[Cameras]", SqlText.QualifiedName(new SourceObjectRef(null, "Cameras")));
    }

    [Fact]
    public void FirstPageHasNoKeyFilter()
    {
        var sql = SqlText.KeysetPage(Cameras, ["CameraId", "Name"], ["CameraId"], afterKey: false);

        Assert.Equal("SELECT TOP (@pageSize) [CameraId], [Name] FROM [cam].[Cameras] ORDER BY [CameraId];", sql);
    }

    [Fact]
    public void NextPageStartsAfterTheLastKey()
    {
        var sql = SqlText.KeysetPage(Cameras, ["CameraId"], ["CameraId"], afterKey: true);

        Assert.Equal("SELECT TOP (@pageSize) [CameraId] FROM [cam].[Cameras] WHERE ([CameraId] > @k0) ORDER BY [CameraId];", sql);
    }

    [Fact]
    public void CompositeKeysCompareLexicographically()
    {
        var sql = SqlText.KeysetPage(Cameras, ["A", "B", "C"], ["A", "B"], afterKey: true);

        Assert.Equal(
            "SELECT TOP (@pageSize) [A], [B], [C] FROM [cam].[Cameras] WHERE ([A] > @k0) OR ([A] = @k0 AND [B] > @k1) ORDER BY [A], [B];",
            sql);
    }

    [Fact]
    public void KeysetPagingNeedsAKey()
    {
        Assert.Throws<ArgumentException>(() => SqlText.KeysetPage(Cameras, ["A"], [], afterKey: false));
    }

    [Fact]
    public void CatalogQueriesAreReadOnly()
    {
        foreach (var sql in new[] { SqlText.ObjectsAndColumns, SqlText.PrimaryKeys, SqlText.ForeignKeys })
        {
            Assert.StartsWith("SELECT", sql.TrimStart(), StringComparison.Ordinal);
            Assert.DoesNotContain("INSERT", sql, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("UPDATE", sql, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("DELETE", sql, StringComparison.OrdinalIgnoreCase);
        }
    }
}
