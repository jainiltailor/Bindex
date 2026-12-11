namespace Bindex.Core.Model;

/// <summary>
/// How a relationship or grant was established. Ordered from most to least trusted.
/// </summary>
public enum LinkDerivation
{
    /// <summary>Taken from a mapped foreign key or binding table.</summary>
    Explicit = 1,

    /// <summary>Both ends sit in the same source row, or a value matches another entity's strong key.</summary>
    Implied = 2,

    /// <summary>Produced by an admin-defined rule or an activity pattern.</summary>
    Inferred = 3,

    /// <summary>Proposed by discovery; waits in the review queue and is never shown as fact.</summary>
    Suggested = 4,

    /// <summary>Created or confirmed by a person.</summary>
    Manual = 5,
}
