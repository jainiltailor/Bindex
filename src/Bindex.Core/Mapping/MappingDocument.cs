#pragma warning disable CA2227 // Settable collections let the YAML deserialiser fill these plain document types.
namespace Bindex.Core.Mapping;

/// <summary>A mapping file exactly as written in YAML. <see cref="MappingLoader"/> validates and compiles it.</summary>
public sealed class MappingDocument
{
    public string? Version { get; set; }
    public string Source { get; set; } = string.Empty;
    public List<EntityRule> Entities { get; set; } = [];
    public List<RelationshipRule> Relationships { get; set; } = [];
    public List<GrantRule> Grants { get; set; } = [];
    public List<ActivityRule> Activity { get; set; } = [];
}

/// <summary>Turns rows of one source object into canonical entities.</summary>
public sealed class EntityRule
{
    public string Type { get; set; } = string.Empty;
    public string From { get; set; } = string.Empty;
    public string Key { get; set; } = string.Empty;
    public Dictionary<string, string> Match { get; set; } = [];
    public string? DisplayName { get; set; }
    public string? Status { get; set; }
    public Dictionary<string, string> Attributes { get; set; } = [];
    public string? Where { get; set; }
}

/// <summary>One end of a relationship or grant: an entity found by its canonical key or by a named match key.</summary>
public sealed class EndpointRule
{
    public string Type { get; set; } = string.Empty;
    public string? Key { get; set; }
    public Dictionary<string, string>? Match { get; set; }
}

/// <summary>Turns rows of one source object into relationships between entities.</summary>
public sealed class RelationshipRule
{
    public string Type { get; set; } = string.Empty;
    public string FromObject { get; set; } = string.Empty;
    public EndpointRule From { get; set; } = new();
    public EndpointRule To { get; set; } = new();
    public Dictionary<string, string> Properties { get; set; } = [];
    public string? Where { get; set; }
}

/// <summary>Turns rows of one source object into permission grants.</summary>
public sealed class GrantRule
{
    public string FromObject { get; set; } = string.Empty;
    public EndpointRule Principal { get; set; } = new();
    public string Privilege { get; set; } = string.Empty;
    public EndpointRule Resource { get; set; } = new();
    public string? Scope { get; set; }
    public string? Where { get; set; }
}

/// <summary>Turns rows of an activity log (sign-ins, configuration changes) into native audit events.</summary>
public sealed class ActivityRule
{
    public string FromObject { get; set; } = string.Empty;
    public string Key { get; set; } = string.Empty;
    public string OccurredAt { get; set; } = string.Empty;
    public string EventType { get; set; } = string.Empty;
    public EndpointRule Actor { get; set; } = new();
    public EndpointRule? Target { get; set; }
    public Dictionary<string, string> Details { get; set; } = [];
    public string? Where { get; set; }
}
