// File: DefaultGraphStructuralValidator.cs
// The concrete IGraphStructuralValidator this component wires up by default. Most structural
// rules (non-empty, unique ids, no dangling edges, full reachability from start) already live in
// WorkflowGraphDocument's own constructor - by the time a caller has one to pass here, those have
// already passed. This validator adds the checks that only make sense at the "about to persist a
// draft" boundary, not at "constructing a graph object in memory" - currently, a sane upper bound
// on graph size, guarding against a pathological payload nobody could have authored by hand.

using AgentPlatform.AgentCatalog.Domain.Rules;
using AgentPlatform.WorkflowRegistry.Application.Interfaces;
using AgentPlatform.WorkflowRegistry.Domain.Entities;
using AgentPlatform.WorkflowRegistry.Domain.Exceptions;

namespace AgentPlatform.WorkflowRegistry.Application.Validation;

/// <summary>Default <see cref="IGraphStructuralValidator"/> applying this component's
/// save-time-specific structural rules on top of Domain's own construction-time invariants.</summary>
public sealed class DefaultGraphStructuralValidator : IGraphStructuralValidator
{
    /// <summary>The maximum number of nodes a single graph document may declare.</summary>
    public const int MaxNodeCount = 2000;

    /// <summary>The maximum number of edges a single graph document may declare.</summary>
    public const int MaxEdgeCount = 8000;

    /// <summary>The largest InputBindings, Mapping or OutputSchemaJson text a node may carry, in UTF-8 bytes (agent contracts).</summary>
    public const int MaxContractJsonBytes = 64 * 1024;

    /// <summary>The save-time code for a node that authors a property only the orchestrator may add (the resolved copy of a mapping).</summary>
    public const string ReservedPropertyCode = "RESERVED_NODE_PROPERTY";

    /// <summary>The save-time code for a data.transform output schema that looks like it holds a secret.</summary>
    public const string SchemaSecretCode = "SCHEMA_SECRET_LIKE";

    /// <summary>Properties the orchestrator adds at run time next to a JSON mapping; an author must never set them (the executor would run a mapping other than the visible one).</summary>
    private static readonly string[] ReservedProperties = { "MappingResolved", "InputBindingsResolved" };

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Reject a node count above MaxNodeCount - a graph this large was not hand-authored and
    ///    is far more likely a malformed or malicious payload than a legitimate workflow.
    /// 2. Reject an edge count above MaxEdgeCount, for the same reason.
    /// 3. Every other structural rule (uniqueness, dangling references, reachability) has
    ///    already been enforced by the time this method is reached, because WorkflowGraphDocument
    ///    cannot be constructed otherwise - this method never re-checks what construction already
    ///    guaranteed.
    /// </remarks>
    public void Validate(WorkflowGraphDocument graph)
    {
        if (graph.Nodes.Count > MaxNodeCount)
        {
            throw new WorkflowGraphValidationException(
                $"Graph document declares {graph.Nodes.Count} nodes, exceeding the maximum of {MaxNodeCount}.");
        }

        if (graph.Edges.Count > MaxEdgeCount)
        {
            throw new WorkflowGraphValidationException(
                $"Graph document declares {graph.Edges.Count} edges, exceeding the maximum of {MaxEdgeCount}.");
        }

        // Agent contracts (ADR 0002): the JSON properties of agent.invoke (InputBindings) and data.transform (Mapping, OutputSchemaJson) are bounded at save, and a declared
        // OutputSchemaJson must be a schema the platform can enforce. Everything else about them is judged at promotion (autosave stores unfinished graphs on purpose).
        // Steps (agent contracts hardening): 1. no node may author the orchestrator-only resolved copies; 2. a transform's OutputSchemaJson gets the secret scan.
        foreach (var node in graph.Nodes)
        {
            foreach (var reserved in ReservedProperties.Where(node.Properties.ContainsKey))
            {
                throw new WorkflowGraphValidationException(
                    $"{ReservedPropertyCode}: node '{node.NodeId}' ({node.NodeType}) sets '{reserved}', which only the orchestrator may add at run time. Author the mapping in its own property instead.");
            }
        }

        foreach (var node in graph.Nodes.Where(n => n.NodeType is "agent.invoke" or "data.transform"))
        {
            foreach (var key in new[] { "InputBindings", "Mapping", "OutputSchemaJson" })
            {
                if (node.Properties.TryGetValue(key, out var text) && System.Text.Encoding.UTF8.GetByteCount(text) > MaxContractJsonBytes)
                {
                    throw new WorkflowGraphValidationException(
                        $"CONTRACT_PROPERTY_TOO_LARGE: node '{node.NodeId}' ({node.NodeType}) has a '{key}' larger than {MaxContractJsonBytes} bytes.");
                }
            }

            if (node.NodeType == "data.transform" && node.Properties.TryGetValue("OutputSchemaJson", out var secretSchema) && !string.IsNullOrWhiteSpace(secretSchema)
                && SecretLikeContent.FindPaths(secretSchema) is { Count: > 0 } secretPaths)
            {
                throw new WorkflowGraphValidationException(
                    $"{SchemaSecretCode}: node '{node.NodeId}' (data.transform) has an OutputSchemaJson that must not contain secrets; it looks like it does at: {string.Join(", ", secretPaths.Take(5))}.");
            }

            if (node.NodeType == "data.transform" && node.Properties.TryGetValue("OutputSchemaJson", out var schema) && !string.IsNullOrWhiteSpace(schema)
                && AgentPlatform.AgentContracts.JsonSchemaValidator.Default.ValidateSchemaDocument(schema) is { Count: > 0 } problems)
            {
                throw new WorkflowGraphValidationException(
                    $"INVALID_NODE_SCHEMA: node '{node.NodeId}' (data.transform) has an OutputSchemaJson that is not a usable JSON Schema: {problems[0].Message}");
            }
        }

        // build-connector-framework (C44): an artifactRef binding is accepted only by node types that can receive it.
        foreach (var node in graph.Nodes)
        {
            if (ArtifactBindingRule.Refused(node.NodeType, node.Properties) is { Count: > 0 } refused)
            {
                throw new WorkflowGraphValidationException(
                    $"{ArtifactBindingRule.NotSupportedCode}: node '{node.NodeId}' ({node.NodeType}) uses an artifactRef binding in '{refused[0]}', which this node type does not accept.");
            }
        }
    }
}
