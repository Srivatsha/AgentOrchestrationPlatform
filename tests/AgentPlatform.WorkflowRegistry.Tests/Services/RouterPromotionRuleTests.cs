// File: RouterPromotionRuleTests.cs
// The validate and publish gate for the Router step (build-router-step, 17.1a): PromotionGraphValidator knows agent.router, requires its pin, and RouterRules refuses what could never run:
// a Router with no fallback line (ROUTER_FALLBACK_MISSING; the server rule Studio mirrors), a fallback that is not a drawn line, fewer than two lines, bad or duplicate names, a missing
// description, a line on a connection that does not leave the step, a connection with no line, a line on a failure connection, a bad timeout, and a pinned agent that does not exist,
// is not published, is archived, has tools, or does not fit the Classifier / Router shape. A correct Router passes with no issue. Pure code over real graph documents and real pins.

using System.Text.Json;
using AgentPlatform.WorkflowRegistry.Application.Models;
using AgentPlatform.WorkflowRegistry.Application.Validation;
using AgentPlatform.WorkflowRegistry.Domain.Entities;
using AgentPlatform.WorkflowRegistry.Domain.Enums;
using Xunit;

namespace AgentPlatform.WorkflowRegistry.Tests.Services;

/// <summary>Promotion rules for the Router node.</summary>
public sealed class RouterPromotionRuleTests
{
    private static readonly (string, string)[] NoScopes = Array.Empty<(string, string)>();

    /// <summary>The Classifier / Router template's contract (a compact copy of its schemas).</summary>
    private const string TemplateInput = "{\"type\":\"object\",\"properties\":{\"item\":{},\"categories\":{\"type\":\"array\",\"minItems\":2,\"maxItems\":50,\"items\":{\"type\":\"object\",\"properties\":{\"id\":{\"type\":\"string\",\"pattern\":\"^[A-Za-z0-9_.-]{1,64}$\"},\"description\":{\"type\":\"string\",\"minLength\":1,\"maxLength\":1000}},\"required\":[\"id\",\"description\"],\"additionalProperties\":false}}},\"required\":[\"item\",\"categories\"],\"additionalProperties\":false}";

    private const string TemplateOutput = "{\"type\":\"object\",\"properties\":{\"category\":{\"type\":\"string\"},\"reason\":{\"type\":\"string\"},\"confidence\":{\"type\":\"number\"}},\"required\":[\"category\",\"reason\"],\"additionalProperties\":false}";

    private static readonly Guid AgentId = Guid.NewGuid();
    private static readonly Guid VersionId = Guid.NewGuid();

    private static GraphNode Node(string id, string type, params (string Key, string Value)[] properties) =>
        new(id, type, id, properties.ToDictionary(p => p.Key, p => p.Value));

    private static GraphEdge Edge(string id, string from, string to, EdgeConditionType condition = EdgeConditionType.Always) => new(id, from, to, condition);

    private static string Lines(params (string Edge, string Name, string Description)[] lines) =>
        JsonSerializer.Serialize(lines.Select(l => new { edgeId = l.Edge, name = l.Name, description = l.Description }));

    private static readonly (string Edge, string Name, string Description)[] ThreeLines =
    {
        ("e-invoice", "invoice", "An invoice."),
        ("e-complaint", "complaint", "A complaint."),
        ("e-other", "other", "Anything else."),
    };

    private static ResolvedAgentPin Pin(bool published = true, bool archived = false, string? input = TemplateInput, string? output = TemplateOutput, int tools = 0, Guid? agent = null) =>
        new(VersionId, agent ?? AgentId, published, archived,
            Enumerable.Range(0, tools).Select(_ => new ResolvedToolPin(Guid.NewGuid(), "t", true, "HttpApi", "invoke")).ToList(),
            InputSchemaJson: input, OutputSchemaJson: output);

    private static IReadOnlyDictionary<Guid, ResolvedAgentPin> Pins(ResolvedAgentPin? pin = null) => new Dictionary<Guid, ResolvedAgentPin> { [VersionId] = pin ?? Pin() };

    /// <summary>A Router with the given properties and edges, then one end per target.</summary>
    private static WorkflowGraphDocument Graph(IEnumerable<(string Key, string Value)> routerProperties, params GraphEdge[] extraEdges)
    {
        var edges = new List<GraphEdge>
        {
            Edge("e-invoice", "route", "t1"),
            Edge("e-complaint", "route", "t2"),
            Edge("e-other", "route", "t3"),
        };
        edges.AddRange(extraEdges);
        var nodes = new List<GraphNode> { Node("route", "agent.router", routerProperties.ToArray()), Node("t1", "terminal"), Node("t2", "terminal"), Node("t3", "terminal") };
        if (extraEdges.Length > 0)
        {
            nodes.Add(Node("h", "terminal")); // an unreachable node is refused by the graph itself, so "h" exists only when an extra connection reaches it
        }

        return new WorkflowGraphDocument("route", nodes, edges);
    }

    private static List<(string Key, string Value)> Good(string? fallback = "other", string? lines = null)
    {
        var props = new List<(string, string)> { ("AgentId", AgentId.ToString()), ("AgentVersionId", VersionId.ToString()), ("Lines", lines ?? Lines(ThreeLines)) };
        if (fallback is not null)
        {
            props.Add(("FallbackLine", fallback));
        }

        return props;
    }

    private static IReadOnlyList<PromotionIssue> Issues(WorkflowGraphDocument graph, IReadOnlyDictionary<Guid, ResolvedAgentPin>? pins = null) =>
        PromotionGraphValidator.Validate(graph, NoScopes, pins ?? Pins());

    /// <summary>A correct Router passes with no issue, and the type is known (never UNKNOWN_NODE_TYPE).</summary>
    [Fact]
    public void CorrectRouter_Passes()
    {
        Assert.Empty(Issues(Graph(Good())));
    }

    /// <summary>A Router without a fallback is refused at validate and publish with ROUTER_FALLBACK_MISSING, whether the property is absent or blank.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void MissingFallback_IsRefused(string? fallback)
    {
        var props = Good(fallback: null);
        if (fallback is not null)
        {
            props.Add(("FallbackLine", fallback));
        }

        var issue = Assert.Single(Issues(Graph(props)));

        Assert.Equal("ROUTER_FALLBACK_MISSING", issue.Code);
        Assert.Equal("route", issue.NodeId);
        Assert.Equal("FallbackLine", issue.Field);
    }

    /// <summary>A fallback naming a line that is not drawn is refused.</summary>
    [Fact]
    public void FallbackNotDrawn_IsRefused() =>
        Assert.Contains(Issues(Graph(Good(fallback: "refund"))), i => i.Code == "ROUTER_FALLBACK_UNKNOWN");

    /// <summary>Fewer than two lines, bad names, duplicates and missing descriptions are each refused with their own code.</summary>
    [Fact]
    public void BadLines_AreRefused()
    {
        Assert.Contains(Issues(Graph(Good(lines: Lines(("e-invoice", "invoice", "An invoice.")), fallback: "invoice"))), i => i.Code == "ROUTER_LINES_TOO_FEW");
        Assert.Contains(Issues(Graph(Good(lines: Lines(("e-invoice", "in voice", "x"), ("e-complaint", "complaint", "y"), ("e-other", "other", "z"))))), i => i.Code == "ROUTER_LINE_NAME_INVALID");
        Assert.Contains(Issues(Graph(Good(lines: Lines(("e-invoice", "same", "x"), ("e-complaint", "same", "y"), ("e-other", "other", "z"))))), i => i.Code == "ROUTER_LINE_NAME_DUPLICATE");
        Assert.Contains(Issues(Graph(Good(lines: Lines(("e-invoice", "invoice", ""), ("e-complaint", "complaint", "y"), ("e-other", "other", "z"))))), i => i.Code == "ROUTER_LINE_DESCRIPTION_MISSING");
        Assert.Contains(Issues(Graph(Good(lines: "not json"))), i => i.Code == "ROUTER_LINES_INVALID");
    }

    /// <summary>A line drawn on a connection that does not leave the step, and a connection that no line is drawn on, are both refused; an OnFailure connection needs no line.</summary>
    [Fact]
    public void LinesMustMatchTheStepsConnections()
    {
        var wrongEdge = Lines(("e-invoice", "invoice", "x"), ("e-complaint", "complaint", "y"), ("e-gone", "other", "z"));
        Assert.Contains(Issues(Graph(Good(lines: wrongEdge))), i => i.Code == "ROUTER_LINE_EDGE_MISSING");
        Assert.Contains(Issues(Graph(Good(), Edge("e-extra", "route", "h"))), i => i.Code == "ROUTER_EDGE_WITHOUT_LINE");
        Assert.Empty(Issues(Graph(Good(), Edge("e-failure", "route", "h", EdgeConditionType.OnFailure))));
        var onFailureLine = Lines(("e-invoice", "invoice", "x"), ("e-complaint", "complaint", "y"), ("e-failure", "other", "z"));
        var graph = Graph(Good(lines: onFailureLine), Edge("e-failure", "route", "h", EdgeConditionType.OnFailure));
        Assert.Contains(Issues(graph), i => i.Code == "ROUTER_LINE_ON_FAILURE_EDGE");
    }

    /// <summary>TimeoutSeconds must be a whole number from 0 to 86,400.</summary>
    [Theory]
    [InlineData("30", false)]
    [InlineData("0", false)]
    [InlineData("-1", true)]
    [InlineData("1.5", true)]
    [InlineData("86401", true)]
    [InlineData("soon", true)]
    public void TimeoutSeconds_IsChecked(string value, bool refused)
    {
        var props = Good();
        props.Add(("TimeoutSeconds", value));

        Assert.Equal(refused, Issues(Graph(props)).Any(i => i.Code == "ROUTER_TIMEOUT_INVALID"));
    }

    /// <summary>The pin is judged like an agent step's: missing, unpublished, archived and mismatched agents are refused; a missing AgentVersionId is the required-property rule's.</summary>
    [Fact]
    public void ThePin_IsChecked()
    {
        Assert.Contains(Issues(Graph(Good()), new Dictionary<Guid, ResolvedAgentPin>()), i => i.Code == "AGENT_PIN_NOT_FOUND");
        Assert.Contains(Issues(Graph(Good()), Pins(Pin(published: false))), i => i.Code == "AGENT_VERSION_NOT_PUBLISHED");
        Assert.Contains(Issues(Graph(Good()), Pins(Pin(archived: true))), i => i.Code == "AGENT_ARCHIVED");
        Assert.Contains(Issues(Graph(Good()), Pins(Pin(agent: Guid.NewGuid()))), i => i.Code == "AGENT_PIN_INVALID");
        var props = Good().Where(p => p.Key != "AgentVersionId").ToList();
        Assert.Contains(Issues(Graph(props)), i => i.Code == "MISSING_REQUIRED_PROPERTY" && i.NodeId == "route");
    }

    /// <summary>An agent that does not fit the Classifier / Router shape (no schemas, wrong fields, a required extra field, tools) is refused with ROUTER_AGENT_UNFIT; lines the agent's input refuses are caught too.</summary>
    [Fact]
    public void TheAgentShape_IsChecked()
    {
        Assert.Contains(Issues(Graph(Good()), Pins(Pin(input: null, output: null))), i => i.Code == "ROUTER_AGENT_UNFIT");
        Assert.Contains(Issues(Graph(Good()), Pins(Pin(input: "{\"type\":\"object\",\"properties\":{\"text\":{\"type\":\"string\"}}}"))), i => i.Code == "ROUTER_AGENT_UNFIT");
        Assert.Contains(Issues(Graph(Good()), Pins(Pin(output: "{\"type\":\"object\",\"properties\":{\"verdict\":{\"type\":\"string\"}}}"))), i => i.Code == "ROUTER_AGENT_UNFIT");
        Assert.Contains(Issues(Graph(Good()), Pins(Pin(tools: 1))), i => i.Code == "ROUTER_AGENT_UNFIT");
        var tight = TemplateInput.Replace("\"maxItems\":50", "\"maxItems\":2");
        Assert.Contains(Issues(Graph(Good()), Pins(Pin(input: tight))), i => i.Code == "ROUTER_AGENT_UNFIT" && i.Field == "Lines");
    }
}
