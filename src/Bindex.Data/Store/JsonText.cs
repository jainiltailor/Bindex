using System.Text.Json;
using System.Text.Json.Nodes;

namespace Bindex.Data.Store;

/// <summary>Helpers for JSON text stored in jsonb columns.</summary>
public static class JsonText
{
    /// <summary>True when two JSON texts hold the same data, ignoring whitespace and property order.</summary>
    public static bool SemanticallyEqual(string? left, string? right)
    {
        if (left is null || right is null)
        {
            return left is null && right is null;
        }

        return JsonNode.DeepEquals(JsonNode.Parse(left), JsonNode.Parse(right));
    }

    /// <summary>Serialises a dictionary of attribute values to a JSON object.</summary>
    public static string FromAttributes(IReadOnlyDictionary<string, string?> attributes) =>
        JsonSerializer.Serialize(attributes);
}
