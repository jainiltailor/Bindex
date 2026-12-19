using System.Globalization;
using Bindex.Data.Export;

// Verifies an NDJSON audit export offline, without access to the Bindex database.
// Usage: bindex-audit-verify <export.ndjson> [--anchor <hex>]
//   --anchor  the hash the slice must continue from (the last hash of the previous export), if known.

if (args.Length == 0 || args[0] is "-h" or "--help")
{
    Console.WriteLine("Usage: bindex-audit-verify <export.ndjson> [--anchor <hex>]");
    return 2;
}

var path = args[0];
string? expectedAnchor = null;
for (var i = 1; i < args.Length - 1; i++)
{
    if (args[i] == "--anchor")
    {
        expectedAnchor = args[i + 1].ToLowerInvariant();
    }
}

if (!File.Exists(path))
{
    await Console.Error.WriteLineAsync($"File not found: {path}");
    return 2;
}

var records = new List<AuditExportRecord>();
try
{
    using var reader = File.OpenText(path);
    await foreach (var record in AuditExporter.ReadNdjsonAsync(reader))
    {
        records.Add(record);
    }
}
catch (Exception ex) when (ex is FormatException or System.Text.Json.JsonException)
{
    await Console.Error.WriteLineAsync($"Not a valid audit export: {ex.Message}");
    return 2;
}

var result = AuditExporter.VerifySlice(records);
var anchorOk = expectedAnchor is null || string.Equals(result.AnchorHash, expectedAnchor, StringComparison.Ordinal);

Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Records checked : {result.RecordsChecked}"));
Console.WriteLine($"Anchor hash     : {result.AnchorHash ?? "(empty export)"}");
Console.WriteLine($"Last hash       : {result.LastHash ?? "(none)"}");

if (!result.IsValid)
{
    Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"RESULT          : BROKEN at event {result.FirstBrokenEventId}"));
    return 1;
}

if (!anchorOk)
{
    Console.WriteLine("RESULT          : BROKEN (slice does not continue from the expected anchor)");
    return 1;
}

Console.WriteLine("RESULT          : VALID");
return 0;
