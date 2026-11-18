// File: ToolRunPinStrictnessTests.cs
// Pure-logic test of the tool.run ToolId check in PromotionGraphValidator: a pin whose ToolId is unknown (null) cannot confirm the node's
// ToolId, so promotion refuses it exactly as the run does.

using AgentPlatform.WorkflowRegistry.Application.Models;
using AgentPlatform.WorkflowRegistry.Application.Validation;
using AgentPlatform.WorkflowRegistry.Domain.Entities;
using AgentPlatform.WorkflowRegistry.Domain.Enums;

namespace AgentPlatform.WorkflowRegistry.Tests.Services;

/// <summary>ToolId strictness of the tool.run promotion check.</summary>
public class ToolRunPinStrictnessTests
{
    /// <summary>A pin with no ToolId, or a different one, is TOOL_PIN_INVALID; the matching ToolId passes.</summary>
    [Fact]
    public void NodeToolId_MustMatchThePin_AndAnUnknownPinToolIdIsRefused()
    {
        var versionId = Guid.NewGuid();
        var toolId = Guid.NewGuid();
        var graph = new WorkflowGraphDocument(
            "r",
            new[]
            {
                new GraphNode("r", "tool.run", "Run", new Dictionary<string, string> { ["ToolId"] = toolId.ToString(), ["ToolVersionId"] = versionId.ToString() }),
                new GraphNode("end", "terminal", null, new Dictionary<string, string>())
            },
            new[] { new GraphEdge("e", "r", "end", EdgeConditionType.Always) });
        var allowed = new (string, string)[] { ("HttpApi", "invoke") };

        IReadOnlyDictionary<Guid, ResolvedToolPin> Pins(Guid? pinToolId) =>
            new Dictionary<Guid, ResolvedToolPin> { [versionId] = new ResolvedToolPin(versionId, "t", true, "HttpApi", "invoke", ToolId: pinToolId) };

        Assert.Contains(PromotionGraphValidator.Validate(graph, allowed, null, null, Pins(null)), i => i.Code == "TOOL_PIN_INVALID");
        Assert.Contains(PromotionGraphValidator.Validate(graph, allowed, null, null, Pins(Guid.NewGuid())), i => i.Code == "TOOL_PIN_INVALID");
        Assert.DoesNotContain(PromotionGraphValidator.Validate(graph, allowed, null, null, Pins(toolId)), i => i.Code == "TOOL_PIN_INVALID");
    }
}
