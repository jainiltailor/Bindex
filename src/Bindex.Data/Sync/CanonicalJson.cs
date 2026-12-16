using System.Text.Json;
using System.Text.Json.Nodes;

namespace Bindex.Data.Sync;

/// <summary>
/// One fixed text form for JSON: object keys sorted ordinally, no whitespace. PostgreSQL's jsonb
/// re-orders keys and drops whitespace, so hashes are always computed over this form.
/// </summary>
public static class CanonicalJson
{
    public static string? Canonicalize(string? json)
    {
        if (json is null)
        {
            return null;
        }

        var node = JsonNode.Parse(json);
        return node is null ? "null" : Sort(node)!.ToJsonString(new JsonSerializerOptions { WriteIndented = false });
    }

    private static JsonNode? Sort(JsonNode? node) => node switch
    {
        JsonObject obj => new JsonObject(obj
            .OrderBy(kv => kv.Key, StringComparer.Ordinal)
            .Select(kv => KeyValuePair.Create(kv.Key, Sort(kv.Value?.DeepClone())))),
        JsonArray array => new JsonArray([.. array.Select(item => Sort(item?.DeepClone()))]),
        _ => node?.DeepClone(),
    };
}
