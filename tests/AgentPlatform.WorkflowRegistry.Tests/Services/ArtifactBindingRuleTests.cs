// File: ArtifactBindingRuleTests.cs
// The artifactRef input binding rule in the Registry (build-connector-framework D9, C44): a node property holding {"artifactRef":"..."} is accepted only by
// node types that accept it (agent.invoke), and refused with ARTIFACT_BINDING_NOT_SUPPORTED at draft save (the structural validator) and at
// promotion (PromotionGraphValidator). Pure code over real graph documents; the Runner suite proves the accepting set equals the node type descriptors.

using AgentPlatform.WorkflowRegistry.Application.Validation;
using AgentPlatform.WorkflowRegistry.Domain.Entities;
using AgentPlatform.WorkflowRegistry.Domain.Enums;
using AgentPlatform.WorkflowRegistry.Domain.Exceptions;
using Xunit;

namespace AgentPlatform.WorkflowRegistry.Tests.Services;

/// <summary>Draft and promotion refusal of artifactRef bindings.</summary>
public sealed class ArtifactBindingRuleTests
{
    private const string Reference = "{\"artifactRef\":\"{{nodes.fetch.output.artifactId}}\"}";

    private static WorkflowGraphDocument Graph(string nodeType, string property, string value) => new(
        "a",
        new[]
        {
            new GraphNode("a", nodeType, "Node", new Dictionary<string, string> { [property] = value, ["Url"] = "https://api.example.test/x", ["Method"] = "GET", ["AgentId"] = Guid.NewGuid().ToString(), ["AgentVersionId"] = Guid.NewGuid().ToString() }),
            new GraphNode("end", "terminal", null, new Dictionary<string, string>()),
        },
        new[] { new GraphEdge("e", "a", "end", EdgeConditionType.Always) });

    /// <summary>C44: only the exact shape is an artifact reference: one member named artifactRef with a string value.</summary>
    [Theory]
    [InlineData("{\"artifactRef\":\"3f2c1b0a-0000-0000-0000-000000000001\"}", true)]
    [InlineData("{ \"artifactRef\" : \"{{nodes.a.output.id}}\" }", true)]
    [InlineData("{\"artifactRef\":5}", false)]
    [InlineData("{\"artifactRef\":\"x\",\"other\":1}", false)]
    [InlineData("{\"artifactRefs\":\"x\"}", false)]
    [InlineData("artifactRef", false)]
    [InlineData("[\"artifactRef\"]", false)]
    [InlineData("", false)]
    public void OnlyTheExactShape_IsAnArtifactReference(string value, bool expected) =>
        Assert.Equal(expected, ArtifactBindingRule.IsArtifactRef(value));

    /// <summary>C44: a toolkit.http node with an artifactRef is refused at draft save and at promotion with the same code; an agent.invoke node is accepted at both.</summary>
    [Fact]
    public void OtherNodeTypes_AreRefusedAtDraftAndPromotion_AgentInvokeIsAccepted()
    {
        var refusedGraph = Graph("toolkit.http", "Body", Reference);
        var draft = Assert.Throws<WorkflowGraphValidationException>(() => new DefaultGraphStructuralValidator().Validate(refusedGraph));
        Assert.Contains(ArtifactBindingRule.NotSupportedCode, draft.Message, StringComparison.Ordinal);
        var promotion = PromotionGraphValidator.Validate(refusedGraph, Array.Empty<(string, string)>());
        Assert.Contains(promotion, issue => issue.Code == ArtifactBindingRule.NotSupportedCode && issue.NodeId == "a");

        var acceptedGraph = Graph("agent.invoke", "TaskInput", Reference);
        new DefaultGraphStructuralValidator().Validate(acceptedGraph);
        Assert.DoesNotContain(PromotionGraphValidator.Validate(acceptedGraph, Array.Empty<(string, string)>()), issue => issue.Code == ArtifactBindingRule.NotSupportedCode);

        foreach (var nodeType in new[] { "transform", "decision", "approval.human", "notify.webhook", "harness.turn" })
        {
            Assert.Throws<WorkflowGraphValidationException>(() => new DefaultGraphStructuralValidator().Validate(Graph(nodeType, "Anything", Reference)));
        }
    }
}
