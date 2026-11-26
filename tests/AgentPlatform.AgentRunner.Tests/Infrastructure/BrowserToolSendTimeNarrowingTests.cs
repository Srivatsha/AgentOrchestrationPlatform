// File: BrowserToolSendTimeNarrowingTests.cs
// build-agent-execution-performance (deliverable 3 and the window settings), no database: the schema document the Runner sends to the model for a pinned
// tool. A browser-engine tool is narrowed to strictSelector targets and gets the get_text / extract_table steering sentences at SEND time only (its stored
// version is untouched, so existing published tools benefit without a re-save); a non-browser tool is sent exactly as stored. Also the agent's effective
// tool-result window: version value, else tenant default, else 3. The browser input is the REAL extract_table schema from the BrowserAutomation manifest.

using System.Text.Json;
using System.Text.Json.Nodes;
using AgentPlatform.AgentCatalog.Application.Models;
using AgentPlatform.AgentCatalog.Domain.Enums;
using AgentPlatform.AgentRunner.Infrastructure.AgentInvoke;
using AgentPlatform.AgentRunner.Infrastructure.NodeExecutors;
using Xunit;

namespace AgentPlatform.AgentRunner.Tests.Infrastructure;

/// <summary>Send-time narrowing of browser tool schemas and the effective tool-result window.</summary>
public sealed class BrowserToolSendTimeNarrowingTests
{
    private static string ManifestSchema(string operationKey)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        var relative = Path.Combine("src", "AgentToolkit", "AgentPlatform.AgentToolkit.Infrastructure", "Manifests", "BrowserAutomation.connector.json");
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, relative)))
        {
            dir = dir.Parent;
        }

        Assert.NotNull(dir);
        var manifest = JsonNode.Parse(File.ReadAllText(Path.Combine(dir!.FullName, relative)))!;
        return manifest["operations"]!.AsArray().Single(o => o!["key"]!.GetValue<string>() == operationKey)!["inputSchema"]!.ToJsonString();
    }

    private static ToolVersionDefinition Tool(string connectorType, string? operationKey, string description, string schema) => new(
        Guid.NewGuid(), Guid.NewGuid(), null, "read_table", description, 1, DefinitionStatus.Published, connectorType, "{}", schema, ToolSideEffect.ReadOnly,
        null, null, Guid.NewGuid(), Guid.NewGuid(), DateTime.UtcNow, DateTime.UtcNow, "0000000000000000", ConnectorOperationKey: operationKey);

    /// <summary>An existing browser tool saved with the full target schema is sent narrowed, with the hint appended; its stored definition is not modified.</summary>
    [Fact]
    public void ExistingBrowserTool_IsSentNarrowedWithTheHint_StoredVersionUnchanged()
    {
        var stored = ManifestSchema("extract_table");
        var tool = Tool("BrowserAutomation", "extract_table", "Read a table on the page as rows.", stored);

        using var sent = JsonDocument.Parse(AgentInvokeNodeExecutor.BuildSchema(new PinnedTool(tool)));

        var branches = sent.RootElement.GetProperty("input_schema").GetProperty("$defs").GetProperty("target").GetProperty("oneOf");
        Assert.Equal(1, branches.GetArrayLength());
        Assert.Contains("strictSelector", branches[0].GetProperty("required")[0].GetString());
        var description = sent.RootElement.GetProperty("description").GetString()!;
        Assert.StartsWith("Read a table on the page as rows.", description);
        Assert.Contains("pagination {nextButton: {strictSelector}, maxPages}", description);
        Assert.DoesNotContain("fuzzySelector", sent.RootElement.GetProperty("input_schema").GetRawText());

        // Stored version, catalog version and the binder are unchanged: the definition still holds all four kinds.
        Assert.Equal(stored, tool.InputSchemaJson);
        Assert.Equal(4, JsonNode.Parse(tool.InputSchemaJson)!["$defs"]!["target"]!["oneOf"]!.AsArray().Count);
        Assert.Equal("Read a table on the page as rows.", tool.ToolDescription);
    }

    /// <summary>get_text gets its own hint; a tool of another browser operation is narrowed but its description is not changed.</summary>
    [Fact]
    public void GetTextHint_AndOtherOperationsKeepTheirDescription()
    {
        using var getText = JsonDocument.Parse(AgentInvokeNodeExecutor.BuildSchema(new PinnedTool(Tool("BrowserAutomation", "get_text", "Read the text of an element on the page.", ManifestSchema("get_text")))));
        Assert.Contains("Do not target body or html", getText.RootElement.GetProperty("description").GetString());

        using var click = JsonDocument.Parse(AgentInvokeNodeExecutor.BuildSchema(new PinnedTool(Tool("BrowserAutomation", "click", "Click an element on the page.", ManifestSchema("click")))));
        Assert.Equal("Click an element on the page.", click.RootElement.GetProperty("description").GetString());
        Assert.Equal(1, click.RootElement.GetProperty("input_schema").GetProperty("$defs").GetProperty("target").GetProperty("oneOf").GetArrayLength());
    }

    /// <summary>A non-browser tool is sent exactly as stored (schema and description).</summary>
    [Fact]
    public void NonBrowserTool_IsSentAsStored()
    {
        var schema = ManifestSchema("extract_table"); // same $defs shape, but the connector is not a browser one
        var tool = Tool("HttpApi", null, "Calls an API.", schema);

        using var sent = JsonDocument.Parse(AgentInvokeNodeExecutor.BuildSchema(new PinnedTool(tool)));

        Assert.Equal("Calls an API.", sent.RootElement.GetProperty("description").GetString());
        Assert.Equal(4, sent.RootElement.GetProperty("input_schema").GetProperty("$defs").GetProperty("target").GetProperty("oneOf").GetArrayLength());
    }

    /// <summary>The window an agent run uses: the version's own value, else the tenant default, else the platform default of 3 (0 is a real value meaning off).</summary>
    [Theory]
    [InlineData(null, null, 3)]
    [InlineData(null, 6, 6)]
    [InlineData(9, 6, 9)]
    [InlineData(0, 6, 0)]
    [InlineData(null, 0, 0)]
    public void EffectiveToolResultWindow_VersionThenTenantThenPlatformDefault(int? version, int? tenant, int expected)
    {
        var definition = new AgentVersionDefinition(
            Guid.NewGuid(), Guid.NewGuid(), null, "a", 1, DefinitionStatus.Published, "i", null, 5, 1000, Guid.NewGuid(), Guid.NewGuid(), DateTime.UtcNow, DateTime.UtcNow,
            Array.Empty<Guid>(), "0000000000000000", ToolResultWindow: version);

        var agent = new PinnedAgent(definition, Array.Empty<PinnedTool>(), new AgentToolCallLimits(8, 32), tenant);

        Assert.Equal(expected, agent.EffectiveToolResultWindow);
    }
}
