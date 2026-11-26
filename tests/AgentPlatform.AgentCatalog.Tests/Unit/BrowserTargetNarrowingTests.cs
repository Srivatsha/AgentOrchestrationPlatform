// File: BrowserTargetNarrowingTests.cs
// build-agent-execution-performance (deliverable 3), no database. BrowserToolRules.NarrowTargetKinds keeps only the strictSelector branch of the target
// definition (the only kind the Browser Engine supports) and rewrites the description with the engine's real selector forms; a schema without that shape is
// returned unchanged; DeriveSchema stores the narrowed schema; WithModelHint appends the get_text / extract_table steering sentences once. The input is the
// REAL extract_table input schema from the BrowserAutomation connector manifest, found by walking up from the test output folder.

using System.Text.Json.Nodes;
using AgentPlatform.AgentCatalog.Domain.Rules;
using Xunit;

namespace AgentPlatform.AgentCatalog.Tests.Unit;

/// <summary>Narrowing of the browser target schema and the model-facing hints.</summary>
public sealed class BrowserTargetNarrowingTests
{
    /// <summary>Reads one operation's real catalog input schema from the BrowserAutomation manifest.</summary>
    /// <param name="operationKey">The operation key, for example extract_table.</param>
    /// <returns>The schema JSON text.</returns>
    private static string ManifestSchema(string operationKey)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "src", "AgentToolkit", "AgentPlatform.AgentToolkit.Infrastructure", "Manifests", "BrowserAutomation.connector.json")))
        {
            dir = dir.Parent;
        }

        Assert.NotNull(dir);
        var manifest = JsonNode.Parse(File.ReadAllText(Path.Combine(dir!.FullName, "src", "AgentToolkit", "AgentPlatform.AgentToolkit.Infrastructure", "Manifests", "BrowserAutomation.connector.json")))!;
        var operation = manifest["operations"]!.AsArray().Single(o => o!["key"]!.GetValue<string>() == operationKey)!;
        return operation["inputSchema"]!.ToJsonString();
    }

    /// <summary>The real extract_table schema is narrowed to the strictSelector branch with the engine's selector forms; everything else is preserved.</summary>
    [Fact]
    public void RealExtractTableSchema_IsNarrowedToStrictSelectorOnly()
    {
        var original = ManifestSchema("extract_table");
        Assert.Equal(4, JsonNode.Parse(original)!["$defs"]!["target"]!["oneOf"]!.AsArray().Count);

        var narrowed = JsonNode.Parse(BrowserToolRules.NarrowTargetKinds(original))!;

        var target = narrowed["$defs"]!["target"]!;
        var branches = target["oneOf"]!.AsArray();
        Assert.Single(branches);
        Assert.Equal("strictSelector", branches[0]!["required"]![0]!.GetValue<string>());
        var description = target["description"]!.GetValue<string>();
        Assert.Contains("strictSelector", description);
        Assert.Contains("text=", description);
        Assert.Contains("role=", description);
        Assert.Contains("testid=", description);
        Assert.Contains("frame=", description);
        foreach (var other in new[] { "fuzzySelector", "anchor", "image" })
        {
            Assert.DoesNotContain(other, target.ToJsonString());
        }

        // Narrowing only: the operation's other properties and required list are untouched.
        Assert.Equal(JsonNode.Parse(original)!["properties"]!.ToJsonString(), narrowed["properties"]!.ToJsonString());
        Assert.Equal(JsonNode.Parse(original)!["required"]!.ToJsonString(), narrowed["required"]!.ToJsonString());
    }

    /// <summary>Applying it twice gives the same text; a schema without the shape, and text that is not JSON, are returned unchanged.</summary>
    [Theory]
    [InlineData("{\"type\":\"object\",\"properties\":{}}")]
    [InlineData("{\"$defs\":{\"target\":{\"description\":\"d\"}}}")]
    [InlineData("{\"$defs\":{\"target\":{\"oneOf\":[{\"type\":\"object\",\"required\":[\"anchor\"]}]}}}")]
    [InlineData("not json")]
    public void SchemaWithoutTheShape_IsReturnedUnchanged(string schema)
    {
        Assert.Equal(schema, BrowserToolRules.NarrowTargetKinds(schema));
    }

    /// <summary>Narrowing is idempotent.</summary>
    [Fact]
    public void Narrowing_IsIdempotent()
    {
        var once = BrowserToolRules.NarrowTargetKinds(ManifestSchema("click"));

        Assert.Equal(once, BrowserToolRules.NarrowTargetKinds(once));
    }

    /// <summary>DeriveSchema (what a newly saved or regenerated browser tool stores) returns the narrowed schema, for every operation that carries a target.</summary>
    [Theory]
    [InlineData("click")]
    [InlineData("get_text")]
    [InlineData("extract_table")]
    [InlineData("type_into")]
    public void DeriveSchema_StoresTheNarrowedTarget(string operationKey)
    {
        var derived = JsonNode.Parse(BrowserToolRules.DeriveSchema(ManifestSchema(operationKey), new HashSet<string>(StringComparer.Ordinal)))!;

        Assert.Single(derived["$defs"]!["target"]!["oneOf"]!.AsArray());
        Assert.Empty(SecretLikeContent.FindPaths(derived.ToJsonString()));
    }

    /// <summary>The steering sentences are appended once to get_text and extract_table only, and the generated descriptions use the same text.</summary>
    [Fact]
    public void ModelHints_AreAppendedOnce_AndOnlyForTheTwoOperations()
    {
        var getText = BrowserToolRules.WithModelHint("Read the text of an element on the page.", "get_text");
        Assert.EndsWith(BrowserToolRules.GetTextDescription, getText);
        Assert.Equal(getText, BrowserToolRules.WithModelHint(getText, "get_text"));
        Assert.Contains("Do not target body or html", BrowserToolRules.GetTextDescription);

        var table = BrowserToolRules.WithModelHint("", "extract_table");
        Assert.Equal(BrowserToolRules.ExtractTableDescription, table);
        Assert.Contains("pagination {nextButton: {strictSelector}, maxPages}", table);

        Assert.Equal("Click an element.", BrowserToolRules.WithModelHint("Click an element.", "click"));
        Assert.Equal("x", BrowserToolRules.WithModelHint("x", null));
    }
}
