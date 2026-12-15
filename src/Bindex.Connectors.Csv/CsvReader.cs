using System.Text;

namespace Bindex.Connectors.Csv;

/// <summary>
/// A small RFC 4180 reader: quoted fields, doubled quotes inside quotes, and line breaks inside quotes.
/// Values are returned exactly as written (no trimming), so the profiler can see real-world mess.
/// </summary>
public static class CsvReader
{
    public static async IAsyncEnumerable<string[]> ReadRecordsAsync(TextReader reader, char delimiter = ',')
    {
        ArgumentNullException.ThrowIfNull(reader);

        var field = new StringBuilder();
        var record = new List<string>();
        var inQuotes = false;
        var sawAnything = false;
        var buffer = new char[8192];
        int read;
        char? pendingQuote = null;

        while ((read = await reader.ReadAsync(buffer.AsMemory())) > 0)
        {
            for (var i = 0; i < read; i++)
            {
                var c = buffer[i];

                if (pendingQuote is not null)
                {
                    pendingQuote = null;
                    if (c == '"')
                    {
                        field.Append('"'); // doubled quote inside a quoted field
                        continue;
                    }

                    inQuotes = false; // the previous quote closed the field; handle c normally below
                }

                if (inQuotes)
                {
                    if (c == '"')
                    {
                        pendingQuote = c;
                    }
                    else
                    {
                        field.Append(c);
                    }

                    continue;
                }

                if (c == '"' && field.Length == 0)
                {
                    inQuotes = true;
                    sawAnything = true;
                }
                else if (c == delimiter)
                {
                    record.Add(field.ToString());
                    field.Clear();
                    sawAnything = true;
                }
                else if (c == '\n')
                {
                    record.Add(field.ToString());
                    field.Clear();
                    yield return [.. record];
                    record.Clear();
                    sawAnything = false;
                }
                else if (c != '\r')
                {
                    field.Append(c);
                    sawAnything = true;
                }
            }
        }

        if (pendingQuote is not null)
        {
            inQuotes = false;
        }

        if (inQuotes)
        {
            throw new FormatException("The CSV ends inside a quoted field.");
        }

        if (sawAnything || field.Length > 0 || record.Count > 0)
        {
            record.Add(field.ToString());
            yield return [.. record];
        }
    }
}
