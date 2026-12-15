using Bindex.Connectors;
using Bindex.Core.Mapping;
using Bindex.Core.Model;

namespace Bindex.Core.Tests.Mapping;

public class MappingLoaderTests
{
    [Theory]
    [InlineData("camera_ops.yaml")]
    [InlineData("hr_export.yaml")]
    [InlineData("access_control.yaml")]
    public void DemoMappingsAreValid(string file)
    {
        var mapping = DemoFiles.Load(file);

        Assert.False(string.IsNullOrWhiteSpace(mapping.Source));
        Assert.NotEmpty(mapping.Objects);
    }

    [Fact]
    public void CompilesRulesWithTheirParts()
    {
        var mapping = DemoFiles.Load("camera_ops.yaml");

        var device = mapping.Entities.Single(e => e.Type == EntityType.Device);
        Assert.Equal(new SourceObjectRef("cam", "Cameras"), device.From);
        Assert.Equal(["serial"], device.Match.Keys);
        Assert.Equal(3, mapping.Relationships.Count);
        Assert.Null(mapping.Relationships.Single(r => r.Type == "RUNS").From.MatchName);
    }

    [Fact]
    public void ReportsMissingRequiredFields()
    {
        var result = MappingLoader.Load("""
            source: x
            entities:
              - type: User
                from: people
            """);

        Assert.False(result.Succeeded);
        Assert.Contains(result.Errors, e => e.Path == "entities[0]" && e.Message.Contains("key", StringComparison.Ordinal));
    }

    [Fact]
    public void RejectsUnknownEntityTypesAndFields()
    {
        var result = MappingLoader.Load("""
            source: x
            entities:
              - type: Printer
                from: people
                key: id
                colour: red
            """);

        Assert.False(result.Succeeded);
        Assert.Contains(result.Errors, e => e.Path.StartsWith("entities[0]", StringComparison.Ordinal));
    }

    [Fact]
    public void EndpointNeedsExactlyOneOfKeyOrMatch()
    {
        var result = MappingLoader.Load("""
            source: x
            relationships:
              - type: OWNS
                from_object: t
                from: { type: User, key: a, match: { login: b } }
                to: { type: Device, key: c }
            """);

        Assert.False(result.Succeeded);
    }

    [Fact]
    public void ReportsExpressionErrorsWithTheirPath()
    {
        var result = MappingLoader.Load("""
            source: x
            entities:
              - type: User
                from: people
                key: lower(email
                attributes:
                  team: shout(team)
            """);

        Assert.False(result.Succeeded);
        Assert.Contains(result.Errors, e => e.Path == "entities[0].key");
        Assert.Contains(result.Errors, e => e.Path == "entities[0].attributes.team" && e.Message.Contains("shout", StringComparison.Ordinal));
    }

    [Fact]
    public void ChecksObjectsAndColumnsAgainstTheDiscoveredSchema()
    {
        var schema = new SourceSchema(
            [new SourceObject(new SourceObjectRef(null, "people"), [new SourceColumn("email", "text", false, 1)], [], [], 10)],
            DateTimeOffset.UtcNow);

        var result = MappingLoader.Load("""
            source: x
            entities:
              - type: User
                from: people
                key: norm_email(email)
                display_name: full_name
              - type: Device
                from: laptops
                key: serial
            """, schema);

        Assert.False(result.Succeeded);
        Assert.Contains(result.Errors, e => e.Path == "entities[0]" && e.Message.Contains("full_name", StringComparison.Ordinal));
        Assert.Contains(result.Errors, e => e.Path == "entities[1]" && e.Message.Contains("laptops", StringComparison.Ordinal));
    }

    [Fact]
    public void InvalidYamlIsReportedNotThrown()
    {
        var result = MappingLoader.Load("source: [unclosed");

        Assert.False(result.Succeeded);
        Assert.Contains("Invalid YAML", result.Errors[0].Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("cam.Cameras", "cam", "Cameras")]
    [InlineData("hr_export", null, "hr_export")]
    public void ParsesObjectNames(string text, string? schema, string name)
    {
        Assert.Equal(new SourceObjectRef(schema, name), MappingLoader.ParseObject(text));
    }
}
