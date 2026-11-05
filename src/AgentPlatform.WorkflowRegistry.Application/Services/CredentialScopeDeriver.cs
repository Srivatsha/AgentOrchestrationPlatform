// File: CredentialScopeDeriver.cs
// Works out which credential scopes a graph needs, so promotion can declare them. Derived from the
// graph on the server and never accepted from a client: what the Credential Broker authorizes is
// then exactly what the approver saw in the version they promoted, which is the point of declaring.
//
// The defaults here must match the Runner's ToolkitActionNodeOptions and NotificationWebhookNodeExecutor,
// which this component cannot reference. A mismatch fails closed: the Broker refuses the undeclared scope.

using AgentPlatform.WorkflowRegistry.Domain.Entities;

namespace AgentPlatform.WorkflowRegistry.Application.Services;

/// <summary>Derives the credential scopes a workflow graph uses.</summary>
public static class CredentialScopeDeriver
{
    /// <summary>The connector a node uses when it names none.</summary>
    private const string DefaultTargetType = "HttpApi";

    /// <summary>The scope a node uses when it names none.</summary>
    private const string DefaultScopeName = "invoke";

    /// <summary>Lists the distinct (target type, scope) pairs the graph's nodes check out at run time.</summary>
    /// <param name="graph">The graph about to be promoted.</param>
    /// <returns>The pairs to declare; empty for a graph with no credentialed nodes.</returns>
    public static IReadOnlyCollection<(string TargetType, string ScopeName)> Derive(WorkflowGraphDocument graph)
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
