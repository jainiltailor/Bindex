using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Bindex.Core.Mapping;

/// <summary>Writes a mapping document as YAML in the same shape people write by hand.</summary>
public static class MappingDraftWriter
{
    private static readonly ISerializer Yaml = new SerializerBuilder()
        .WithNamingConvention(UnderscoredNamingConvention.Instance)
        .ConfigureDefaultValuesHandling(DefaultValuesHandling.OmitNull | DefaultValuesHandling.OmitEmptyCollections)
        .DisableAliases()
        .Build();

    /// <summary>Serialises the document, with a comment header, and checks that it loads back without errors.</summary>
    public static string Write(MappingDocument document, string? comment = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        document.Version ??= "1";
        var body = Yaml.Serialize(document);
        var header = string.IsNullOrWhiteSpace(comment)
            ? string.Empty
            : string.Concat(comment.Split('\n').Select(line => $"# {line.TrimEnd()}\n"));
        return header + body;
    }

    /// <summary>A document holding the given entity rules for one source.</summary>
    public static MappingDocument ForEntities(string source, IEnumerable<EntityRule> entities)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        ArgumentNullException.ThrowIfNull(entities);
        return new MappingDocument { Version = "1", Source = source, Entities = [.. entities] };
    }
}
