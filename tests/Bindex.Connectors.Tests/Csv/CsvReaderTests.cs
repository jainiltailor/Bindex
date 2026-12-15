using Bindex.Connectors.Csv;

namespace Bindex.Connectors.Tests.Csv;

public class CsvReaderTests
{
    private static async Task<List<string[]>> Read(string text)
    {
        var records = new List<string[]>();
        await foreach (var record in CsvReader.ReadRecordsAsync(new StringReader(text)))
        {
            records.Add(record);
        }

        return records;
    }

    [Fact]
    public async Task ReadsSimpleRecords()
    {
        var records = await Read("a,b\n1,2\n");

        Assert.Equal(2, records.Count);
        Assert.Equal(["1", "2"], records[1]);
    }

    [Fact]
    public async Task HandlesQuotesDoubledQuotesAndLineBreaks()
    {
        var records = await Read("name,note\n\"Smith, J\",\"said \"\"hi\"\"\nthen left\"\n");

        Assert.Equal(["Smith, J", "said \"hi\"\nthen left"], records[1]);
    }

    [Fact]
    public async Task KeepsEmptyFieldsAndTrailingSpaces()
    {
        var records = await Read("a,b,c\r\n1,,\" x \"\r\n");

        Assert.Equal(["1", "", " x "], records[1]);
    }

    [Fact]
    public async Task ReadsLastRecordWithoutTrailingNewline()
    {
        var records = await Read("a\n1\n2");

        Assert.Equal(3, records.Count);
        Assert.Equal(["2"], records[2]);
    }

    [Fact]
    public async Task UnterminatedQuoteIsAnError()
    {
        await Assert.ThrowsAsync<FormatException>(() => Read("a\n\"oops\n"));
    }
}
