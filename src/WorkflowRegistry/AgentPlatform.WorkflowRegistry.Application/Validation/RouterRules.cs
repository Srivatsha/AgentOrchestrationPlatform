// File: RouterRules.cs
// The promotion (and validate) checks for the Router step "agent.router" (queue step 17.1a, ADR 0007 section 6), run by PromotionGraphValidator. The rules about the
// step's OWN data (lines, names, descriptions, the required fallback) are the shared pure RouterContract.Parse, so the server and Studio judge the same facts; this file adds
// what needs the graph and the Agent Catalog:
//   ROUTER_LINES_INVALID / ROUTER_LINES_TOO_FEW / ROUTER_LINES_TOO_MANY / ROUTER_LINE_NAME_INVALID / ROUTER_LINE_NAME_DUPLICATE / ROUTER_LINE_DESCRIPTION_MISSING
//   ROUTER_FALLBACK_MISSING / ROUTER_FALLBACK_UNKNOWN         from RouterContract.Parse (a Router without a fallback line cannot be validated or published).
//   ROUTER_LINE_EDGE_MISSING       a line drawn on a connection that does not leave this step.
//   ROUTER_EDGE_WITHOUT_LINE       an outgoing connection (other than an OnFailure one) that no line is drawn on: the agent could never choose it.
//   ROUTER_LINE_ON_FAILURE_EDGE    a line drawn on an OnFailure connection: a line is a choice, never a failure route.
//   ROUTER_TIMEOUT_INVALID         TimeoutSeconds that is not a whole number from 0 to 86,400.
//   AGENT_PIN_INVALID / AGENT_PIN_NOT_FOUND / AGENT_VERSION_NOT_PUBLISHED / AGENT_ARCHIVED   the pin, judged like an agent.invoke pin.
//   ROUTER_AGENT_UNFIT             the pinned agent does not fit the Classifier / Router shape (RouterContract.CheckAgentShape), or the drawn lines would not satisfy its input schema.
// What is NOT checked: what the model will answer; only a run can say, and a wrong or missing answer takes the fallback. Messages name the step and the rule, never a model value.

using AgentPlatform.AgentContracts;
using AgentPlatform.WorkflowRegistry.Application.Models;
using AgentPlatform.WorkflowRegistry.Domain.Entities;
using AgentPlatform.WorkflowRegistry.Domain.Enums;

namespace AgentPlatform.WorkflowRegistry.Application.Validation;

/// <summary>Promotion rules for the Router node.</summary>
public static class RouterRules
{
    /// <summary>The node type of the Router step.</summary>
    public const string RouterNodeType = RouterContract.NodeType;

    /// <summary>The longest per-step timeout, matching every other step's TimeoutSeconds ceiling.</summary>
    private const int MaxTimeoutSeconds = 86400;

    /// <summary>Checks every Router node's lines, connections, timeout and pinned agent.</summary>
    /// <param name="graph">The graph about to be promoted or validated.</param>
    /// <param name="agentPins">The pins resolved for this tenant, keyed by agent version id; null or missing means the pin does not exist.</param>
    /// <returns>One issue per problem, each with the node id.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Parse the node's lines and fallback with the shared rule; every problem it reports is an issue (a blank fallback is ROUTER_FALLBACK_MISSING).
    /// 2. Compare the lines with the node's outgoing connections: each line's connection must leave the node, must not be OnFailure, and every other outgoing connection must carry a line.
    /// 3. Check TimeoutSeconds when set.
    /// 4. Check the pin like an agent step's (literal GUIDs, exists, Published, not archived, same agent), then the Classifier / Router shape, then that the drawn lines fit the agent's input schema.
    /// </remarks>
    public static IEnumerable<PromotionIssue> CheckRouterNodes(WorkflowGraphDocument graph, IReadOnlyDictionary<Guid, ResolvedAgentPin>? agentPins)
    {
        foreach (var node in graph.Nodes.Where(n => n.NodeType == RouterNodeType))
        {
            var set = RouterContract.Parse(node.Properties);
            foreach (var problem in set.Problems)
            {
                yield return new PromotionIssue(problem.Code, $"{Name(node)}: {problem.Message}", node.NodeId, problem.Code.StartsWith("ROUTER_FALLBACK", StringComparison.Ordinal) ? RouterContract.FallbackKey : RouterContract.LinesKey);
            }

            var outgoing = graph.GetOutgoingEdges(node.NodeId);
            foreach (var line in set.Lines)
            {
                var edge = outgoing.FirstOrDefault(e => string.Equals(e.EdgeId, line.EdgeId, StringComparison.Ordinal));
                if (edge is null)
                {
                    yield return new PromotionIssue("ROUTER_LINE_EDGE_MISSING", $"{Name(node)}: the line '{line.Name}' is not drawn on a connection that leaves this step.", node.NodeId, RouterContract.LinesKey);
                }
                else if (edge.ConditionType == EdgeConditionType.OnFailure)
                {
                    yield return new PromotionIssue("ROUTER_LINE_ON_FAILURE_EDGE", $"{Name(node)}: the line '{line.Name}' is drawn on a failure connection. A line is a choice; use a normal connection.", node.NodeId, RouterContract.LinesKey);
                }
            }

            // An unreadable Lines property was already reported above; judging connections against no lines would only add noise.
            if (set.Lines.Count > 0)
            {
                var drawn = set.Lines.Select(l => l.EdgeId).ToHashSet(StringComparer.Ordinal);
                foreach (var edge in outgoing.Where(e => e.ConditionType != EdgeConditionType.OnFailure && !drawn.Contains(e.EdgeId)))
                {
                    yield return new PromotionIssue("ROUTER_EDGE_WITHOUT_LINE", $"{Name(node)} has a connection to '{edge.ToNodeId}' with no line on it, so the agent could never choose it. Name it and describe it, or remove it.", node.NodeId, RouterContract.LinesKey);
                }
            }

            if (node.Properties.TryGetValue("TimeoutSeconds", out var timeout) && !string.IsNullOrWhiteSpace(timeout)
                && !(int.TryParse(timeout.Trim(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var seconds) && seconds <= MaxTimeoutSeconds))
            {
                yield return new PromotionIssue("ROUTER_TIMEOUT_INVALID", $"{Name(node)}: TimeoutSeconds must be a whole number from 0 to {MaxTimeoutSeconds}.", node.NodeId, "TimeoutSeconds");
            }

            foreach (var issue in CheckPin(node, set, agentPins))
            {
                yield return issue;
            }
        }
    }

    /// <summary>Checks one Router's pinned agent version.</summary>
    /// <param name="node">The Router node.</param>
    /// <param name="set">Its parsed lines.</param>
    /// <param name="agentPins">The resolved pins.</param>
    /// <returns>The problems with the pin.</returns>
    /// <remarks>
    /// Steps:
    /// 1. A blank AgentVersionId is the required-property rule's to report; a value that is not a GUID is AGENT_PIN_INVALID.
    /// 2. The version must resolve for this tenant, be Published, belong to the named agent and not be archived.
    /// 3. It must fit the Classifier / Router shape; when the lines are valid, a sample input built from them must satisfy the agent's own input schema (so a line count or description the agent refuses is caught here, not at run time).
    /// </remarks>
    private static IEnumerable<PromotionIssue> CheckPin(GraphNode node, RouterLineSet set, IReadOnlyDictionary<Guid, ResolvedAgentPin>? agentPins)
    {
        node.Properties.TryGetValue("AgentVersionId", out var versionText);
        node.Properties.TryGetValue("AgentId", out var agentText);
        if (string.IsNullOrWhiteSpace(versionText))
        {
            yield break;
        }

        if (!Guid.TryParse(versionText, out var versionId) || (!string.IsNullOrWhiteSpace(agentText) && !Guid.TryParse(agentText, out _)))
        {
            yield return new PromotionIssue("AGENT_PIN_INVALID", $"{Name(node)} must pin an exact agent version (a GUID), not a binding or 'latest'.", node.NodeId);
            yield break;
        }

        if (agentPins is null || !agentPins.TryGetValue(versionId, out var pin))
        {
            yield return new PromotionIssue("AGENT_PIN_NOT_FOUND", $"{Name(node)} pins an agent version that does not exist.", node.NodeId);
            yield break;
        }

        if (!pin.IsPublished)
        {
            yield return new PromotionIssue("AGENT_VERSION_NOT_PUBLISHED", $"{Name(node)} pins an agent version that is not published yet.", node.NodeId);
        }

        if (!string.IsNullOrWhiteSpace(agentText) && Guid.TryParse(agentText, out var agentId) && agentId != pin.AgentId)
        {
            yield return new PromotionIssue("AGENT_PIN_INVALID", $"{Name(node)} names an agent that the pinned version does not belong to.", node.NodeId);
        }

        if (pin.IsArchived)
        {
            yield return new PromotionIssue("AGENT_ARCHIVED", $"{Name(node)} pins a version of an agent that has been archived.", node.NodeId);
        }

        var shape = RouterContract.CheckAgentShape(pin.InputSchemaJson, pin.OutputSchemaJson, pin.Tools.Count);
        if (shape is not null)
        {
            yield return new PromotionIssue("ROUTER_AGENT_UNFIT", $"{Name(node)}: {shape}", node.NodeId);
            yield break;
        }

        if (set.IsValid)
        {
            var problems = JsonSchemaValidator.Default.Validate(pin.InputSchemaJson!, RouterContract.BuildInput("sample", set.Lines));
            if (problems.Count > 0)
            {
                yield return new PromotionIssue("ROUTER_AGENT_UNFIT", $"{Name(node)}: the lines do not fit the agent's input: {problems[0].Message}", node.NodeId, RouterContract.LinesKey);
            }
        }
    }

    /// <summary>The display name used in messages: the node's display name, else its id, in quotes.</summary>
    private static string Name(GraphNode node) => $"'{(string.IsNullOrWhiteSpace(node.DisplayName) ? node.NodeId : node.DisplayName)}'";
}
