namespace Bindex.Connectors;

/// <summary>Outcome of a connection test.</summary>
public sealed record ConnectionTestResult(bool Succeeded, string Message, TimeSpan Elapsed);

/// <summary>Identifies one table, view or file inside a source.</summary>
public sealed record SourceObjectRef(string? Schema, string Name)
{
    public override string ToString() => Schema is null ? Name : $"{Schema}.{Name}";
}

/// <summary>Everything discovered about a source's catalog.</summary>
public sealed record SourceSchema(IReadOnlyList<SourceObject> Objects, DateTimeOffset DiscoveredAt);

/// <summary>One table, view or file, with its columns and keys.</summary>
public sealed record SourceObject(
    SourceObjectRef Ref,
    IReadOnlyList<SourceColumn> Columns,
    IReadOnlyList<string> PrimaryKey,
    IReadOnlyList<SourceForeignKey> ForeignKeys,
    long? RowCount);

/// <summary>One column and its declared type.</summary>
public sealed record SourceColumn(string Name, string DataType, bool IsNullable, int Ordinal);

/// <summary>A foreign key the source declares.</summary>
public sealed record SourceForeignKey(
    string Name,
    IReadOnlyList<string> Columns,
    SourceObjectRef ReferencedObject,
    IReadOnlyList<string> ReferencedColumns);

/// <summary>Limits applied to every extraction so the source database is never overloaded.</summary>
public sealed record ExtractOptions(int PageSize = 5_000, TimeSpan? QueryTimeout = null)
{
    public TimeSpan EffectiveTimeout => QueryTimeout ?? TimeSpan.FromSeconds(30);
}

/// <summary>One extracted row: its primary-key values and every column value by name.</summary>
public sealed record SourceRow(
    SourceObjectRef Source,
    IReadOnlyDictionary<string, object?> Key,
    IReadOnlyDictionary<string, object?> Values);
