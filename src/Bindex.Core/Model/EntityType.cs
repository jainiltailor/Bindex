namespace Bindex.Core.Model;

/// <summary>
/// The kinds of canonical entity Bindex tracks. Every source row is mapped to one of these.
/// </summary>
public enum EntityType
{
    User = 1,
    Device = 2,
    Application = 3,
    Group = 4,
    Resource = 5,
}
