// File: CredentialScopeDeriver.cs
// Works out which credential scopes a graph needs, so promotion can declare them. Derived from the
// graph on the server and never accepted from a client: what the Credential Broker authorizes is
// then exactly what the approver saw in the version they promoted, which is the point of declaring.
//
// The defaults here must match the Runner's ToolkitActionNodeOptions and NotificationWebhookNodeExecutor,
// which this component cannot reference. A mismatch fails closed: the Broker refuses the undeclared scope.

using AgentPlatform.WorkflowRegistry.Application.Models;
using AgentPlatform.WorkflowRegistry.Domain.Entities;

namespace AgentPlatform.WorkflowRegistry.Application.Services;

/// <summary>Derives the credential scopes a workflow graph uses.</summary>
public static class CredentialScopeDeriver
{
    /// <summary>The node type whose pinned agent version's tool scopes are derived.</summary>
    public const string AgentInvokeNodeType = "agent.invoke";

    /// <summary>The node type whose pinned tool version's scope is derived (build-run-tool-step).</summary>
    public const string ToolRunNodeType = "tool.run";

    /// <summary>The node type whose connection's credential pair is derived (build-send-email-step).</summary>
    public const string EmailSendNodeType = "email.send";

    /// <summary>The connector a node uses when it names none.</summary>
    private const string DefaultTargetType = "HttpApi";

    /// <summary>The scope a node uses when it names none.</summary>
    private const string DefaultScopeName = "invoke";

    /// <summary>Lists the distinct (target type, scope) pairs the graph's nodes check out at run time.</summary>
    /// <param name="graph">The graph about to be promoted.</param>
    /// <param name="agentPins">The resolved agent versions the graph's <c>agent.invoke</c> nodes pin, keyed by agent version id; null when the caller has none (such nodes then contribute nothing).</param>
    /// <param name="toolRunPins">The tool versions the graph's tool.run nodes pin, keyed by tool version id.</param>
    /// <param name="mailboxPairs">The Active credential pair of each mailbox connection the graph's email.send nodes name.</param>
    /// <param name="capabilityPairs">The Active credential pair of each connection the pinned agents' capabilities (and their callees') name, keyed by connection id.</param>
    /// <returns>The pairs to declare; empty for a graph with no credentialed nodes.</returns>
    /// <remarks>
    /// Steps:
    /// 1. A toolkit.http node asks for its own connector and scope (defaults HttpApi / invoke); a
    ///    notify.webhook node always asks for HttpApi / invoke.
    /// 1b. A tool.run node asks for the credential scope of its pinned tool version (nothing when it is not resolved or the tool needs no credential).
    /// 1c. An email.send node asks for the Active credential pair of the mailbox connection it names (mailboxPairs; nothing when the connection is not resolved or has no pair).
    /// 2. An agent.invoke node asks for the credential scope of every tool version its pinned agent
    ///    version pins, the Active credential pair of every connection its declared capabilities name,
    ///    and the same for every agent version reachable through delegate pins (AgentScopeCollector, 3 levels).
    ///    The scope comes from the pinned versions and their connections, never from the node or the
    ///    model, so what the Credential Broker later authorizes is exactly what the approver saw.
    /// </remarks>
    public static IReadOnlyCollection<(string TargetType, string ScopeName)> Derive(
        WorkflowGraphDocument graph,
        IReadOnlyDictionary<Guid, ResolvedAgentPin>? agentPins = null,
        IReadOnlyDictionary<Guid, ResolvedToolPin>? toolRunPins = null,
        IReadOnlyDictionary<Guid, (string TargetType, string ScopeName)>? mailboxPairs = null,
        IReadOnlyDictionary<Guid, (string TargetType, string ScopeName)>? capabilityPairs = null)
    {
        var scopes = new HashSet<(string, string)>();
        foreach (var node in graph.Nodes)
        {
            switch (node.NodeType)
            {
                case "toolkit.http":
                    scopes.Add((PropertyOrDefault(node, "ConnectorType", DefaultTargetType), PropertyOrDefault(node, "ScopeName", DefaultScopeName)));
                    break;
                case "notify.webhook":
                    // Always delegates to an HttpApi/invoke call, whatever its properties say.
                    scopes.Add((DefaultTargetType, DefaultScopeName));
                    break;
                case AgentInvokeNodeType:
                    if (agentPins is not null
                        && node.Properties.TryGetValue("AgentVersionId", out var versionText)
                        && Guid.TryParse(versionText, out var versionId)
                        && agentPins.ContainsKey(versionId))
                    {
                        // The pinned agent's tools and capabilities, and those of every agent version it may call (delegate pins, at most 3 levels below).
                        scopes.UnionWith(AgentScopeCollector.Collect(versionId, agentPins, capabilityPairs));
                    }

                    break;
                case ToolRunNodeType:
                    // The scope comes from the pinned tool version, never from the node, so the Broker authorizes exactly what the approver saw.
                    if (toolRunPins is not null
                        && node.Properties.TryGetValue("ToolVersionId", out var toolVersionText)
                        && Guid.TryParse(toolVersionText, out var toolVersionId)
                        && toolRunPins.TryGetValue(toolVersionId, out var toolPin)
                        && toolPin.CredentialTargetType is not null
                        && toolPin.CredentialScopeName is not null)
                    {
                        scopes.Add((toolPin.CredentialTargetType, toolPin.CredentialScopeName));
                    }

                    break;
                case EmailSendNodeType:
                    // build-send-email-step: the pair is the named connection's Active credential pair (read for the workflow's own tenant), never anything the node or the model supplies.
                    if (mailboxPairs is not null
                        && node.Properties.TryGetValue("ConnectionId", out var connectionText)
                        && Guid.TryParse(connectionText, out var connectionId)
                        && mailboxPairs.TryGetValue(connectionId, out var pair))
                    {
                        scopes.Add(pair);
                    }

                    break;
            }
        }

        return scopes;
    }

    /// <summary>Reads a node property, treating blank as absent, the same way the Runner's options do.</summary>
    /// <param name="node">The node to read.</param>
    /// <param name="key">The property name.</param>
    /// <param name="fallback">The value to use when the property is missing or blank.</param>
    /// <returns>The property's value, or <paramref name="fallback"/>.</returns>
    private static string PropertyOrDefault(GraphNode node, string key, string fallback) =>
        node.Properties.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value) ? value : fallback;
}
