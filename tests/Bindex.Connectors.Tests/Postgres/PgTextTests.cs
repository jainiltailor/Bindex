using Bindex.Connectors.Postgres;

namespace Bindex.Connectors.Tests.Postgres;

public class PgTextTests
{
    [Fact]
    public void QuotesIdentifiers()
    {
        Assert.Equal("\"ac\".\"grants\"", PgText.QualifiedName(new SourceObjectRef("ac", "grants")));
        Assert.Equal("\"we\"\"ird\"", PgText.Quote("we\"ird"));
    }

    [Fact]
    public void UsesRowValueComparisonForKeysetPaging()
    {
        var sql = PgText.KeysetPage(new SourceObjectRef("ac", "t"), ["a", "b", "c"], ["a", "b"], afterKey: true);

        Assert.Equal("SELECT \"a\", \"b\", \"c\" FROM \"ac\".\"t\" WHERE (\"a\", \"b\") > (@k0, @k1) ORDER BY \"a\", \"b\" LIMIT @pageSize;", sql);
    }

    [Fact]
    public void FirstPageHasNoFilter()
    {
        var sql = PgText.KeysetPage(new SourceObjectRef("ac", "t"), ["a"], ["a"], afterKey: false);

        Assert.Equal("SELECT \"a\" FROM \"ac\".\"t\" ORDER BY \"a\" LIMIT @pageSize;", sql);
    }
}
