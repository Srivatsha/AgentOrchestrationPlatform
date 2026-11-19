// File: AgentInvokeNodeOptions.cs
// Strongly-typed view over an "agent.invoke" GraphNode's Properties bag. Property names are
// PascalCase like every other node type here (harness.turn uses SystemInstructions and TaskInput):
//   AgentId         - the agent the node pins (literal GUID, config, never bindable)
//   AgentVersionId  - the exact agent version the node pins (literal GUID, config, never bindable)
//   TaskInput       - optional task text; bindable. Falls back to the previous node's output.
//   InputBindings   - agent contracts (ADR 0002): for an agent whose version has an input schema, the typed input as a JSON object of field name to binding
//                     expression or literal (bindable; see MappingEvaluator). Validated against the input schema before the model is called.
//   InputBindingsResolved - added by the orchestrator when InputBindings held bindings: the mapping already resolved to one JSON object (never authored).
// The tenant is never read from node properties.

namespace AgentPlatform.AgentRunner.Infrastructure.Options;

/// <summary>The configuration of one agent.invoke node.</summary>
public sealed class AgentInvokeNodeOptions
{
    /// <summary>The agent the node pins.</summary>
    public Guid AgentId { get; init; }

    /// <summary>The exact agent version the node pins.</summary>
    public Guid AgentVersionId { get; init; }

    /// <summary>The task text, or null to use the previous node's output.</summary>
    public string? TaskInput { get; init; }

    /// <summary>The authored input mapping for an agent with an input schema, or null when the node has none.</summary>
    public string? InputBindings { get; init; }

    /// <summary>The input mapping after binding resolution, or null when the orchestrator resolved none (the mapping held no bindings, or there is no mapping).</summary>
    public string? InputBindingsResolved { get; init; }

    /// <summary>
    /// Reads the options from a node's properties.
    /// </summary>
    /// <param name="properties">The node's (already binding-resolved) properties.</param>
    /// <returns>The options.</returns>
    /// <exception cref="InvalidOperationException">Thrown when AgentId or AgentVersionId is missing or is not a literal GUID (a binding or the word latest is refused).</exception>
    /// <remarks>
    /// Steps:
    /// 1. Require AgentId and AgentVersionId, both parsed as GUIDs; anything else is a configuration error.
    /// 2. Read TaskInput, InputBindings and InputBindingsResolved as-is (a blank InputBindings counts as absent).
    /// </remarks>
    public static AgentInvokeNodeOptions FromProperties(IReadOnlyDictionary<string, string> properties)
    {
        if (!properties.TryGetValue("AgentId", out var agentText) || !Guid.TryParse(agentText, out var agentId))
        {
            throw new InvalidOperationException("An 'agent.invoke' node must pin an 'AgentId' (a GUID).");
        }

        if (!properties.TryGetValue("AgentVersionId", out var versionText) || !Guid.TryParse(versionText, out var versionId))
        {
            throw new InvalidOperationException("An 'agent.invoke' node must pin an exact 'AgentVersionId' (a GUID); 'latest' is not resolved.");
        }

        return new AgentInvokeNodeOptions
        {
            AgentId = agentId,
            AgentVersionId = versionId,
            TaskInput = properties.TryGetValue("TaskInput", out var taskInput) ? taskInput : null,
            InputBindings = properties.TryGetValue("InputBindings", out var bindings) && !string.IsNullOrWhiteSpace(bindings) ? bindings : null,
            InputBindingsResolved = properties.TryGetValue("InputBindingsResolved", out var resolved) && !string.IsNullOrWhiteSpace(resolved) ? resolved : null,
        };
    }
}
