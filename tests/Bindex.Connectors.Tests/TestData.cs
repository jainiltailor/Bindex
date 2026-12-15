namespace Bindex.Connectors.Tests;

internal static class TestData
{
    public static string PathOf(string fileName) => Path.Combine(AppContext.BaseDirectory, "TestData", fileName);

    public static async Task<List<SourceRow>> ToListAsync(this IAsyncEnumerable<SourceRow> rows)
    {
        var list = new List<SourceRow>();
        await foreach (var row in rows)
        {
            list.Add(row);
        }

        return list;
    }
}
