// File: ReadTablePromotionRuleTests.cs
// The promotion gate for the file.read_table node type (build-tabular-file-reading T2): PromotionGraphValidator knows the type (an unknown type is refused, never waved through) and
// requires ArtifactId; a blank ArtifactId is refused like a missing one; a node with an ArtifactId binding and every optional property left out passes. Studio mirrors this rule
// (readTableNodeType, slice T4). Pure code over real graph documents.

using AgentPlatform.WorkflowRegistry.Application.Validation;
using AgentPlatform.WorkflowRegistry.Domain.Entities;
using AgentPlatform.WorkflowRegistry.Domain.Enums;
using Xunit;

namespace AgentPlatform.WorkflowRegistry.Tests.Services;

/// <summary>Promotion refusal of a Read table node without its file.</summary>
public sealed class ReadTablePromotionRuleTests
{
    private static WorkflowGraphDocument Graph(Dictionary<string, string> properties) => new(
        "read",
        new[]
        {
            new GraphNode("read", "file.read_table", "Read table", properties),
            new GraphNode("end", "terminal", null, new Dictionary<string, string>()),
        },
        new[] { new GraphEdge("e", "read", "end", EdgeConditionType.Always) });

    /// <summary>The type is known and ArtifactId is required: missing and blank are MISSING_REQUIRED_PROPERTY for that node, and the type is never UNKNOWN_NODE_TYPE.</summary>
    [Theory]
    [InlineData(false, "")]
    [InlineData(true, "")]
    [InlineData(true, "   ")]
    public void MissingOrBlankArtifactId_IsRefused(bool present, string value)
    {
        var properties = new Dictionary<string, string> { ["Sheet"] = "Invoices" };
        if (present)
        {
            properties["ArtifactId"] = value;
        }

        var issues = PromotionGraphValidator.Validate(Graph(properties), Array.Empty<(string, string)>());

        Assert.Contains(issues, i => i.Code == "MISSING_REQUIRED_PROPERTY" && i.NodeId == "read" && i.Message.Contains("ArtifactId", StringComparison.Ordinal));
        Assert.DoesNotContain(issues, i => i.Code == "UNKNOWN_NODE_TYPE");
    }

    /// <summary>A node with only an ArtifactId binding (every other option defaulted) and one with every option set both pass the gate.</summary>
    [Fact]
    public void ArtifactIdBinding_Passes_WithOrWithoutOptions()
    {
        var minimal = PromotionGraphValidator.Validate(Graph(new Dictionary<string, string> { ["ArtifactId"] = "{{input.attachments[0].artifactId}}" }), Array.Empty<(string, string)>());
        var full = PromotionGraphValidator.Validate(
            Graph(new Dictionary<string, string>
            {
                ["ArtifactId"] = "{{item.artifactId}}", ["Format"] = "xlsx", ["Sheet"] = "Invoices", ["HeaderRow"] = "1", ["Delimiter"] = "auto", ["Encoding"] = "auto",
                ["ColumnTypes"] = "Amount = number", ["DecimalSeparator"] = "dot", ["DateFormat"] = "dd/MM/yyyy", ["Columns"] = "Amount", ["MaxRows"] = "500",
                ["IfMoreRows"] = "fail", ["OnBadRow"] = "skip", ["SkipEmptyRows"] = "true",
            }),
            Array.Empty<(string, string)>());

        Assert.Empty(minimal);
        Assert.Empty(full);
    }
}
