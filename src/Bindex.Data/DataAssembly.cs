namespace Bindex.Data;

/// <summary>
/// Marker for the data-access assembly. The canonical store (entities, edges, grants,
/// source records and the audit log) is added here with EF Core and PostgreSQL.
/// </summary>
public static class DataAssembly
{
    public const string Name = "Bindex.Data";
}
