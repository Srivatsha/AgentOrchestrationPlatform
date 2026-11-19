// File: DataTransformNodeExecutor.cs
// The "data.transform" node type (agent contracts, ADR 0002): a deterministic JSON mapping with no model. It reshapes already-journaled node outputs and workflow
// variables into one new object, so one step's output can become the next step's typed input when the field names differ.
//
// DETERMINISM AND REPLAY: a PURE function of the node's properties. The orchestrator resolves the mapping's bindings (MappingEvaluator, in the orchestrator body,
// from node outputs DTF already recorded) and hands this executor the resolved copy under "MappingResolved". The executor does no I/O, reads no clock, no
// randomness, no configuration and no catalog, so a replay of the activity cannot differ. Adding this node type is additive: no existing node type, graph or
// orchestration decision changes, a graph promoted before this type existed cannot contain it, and an in-flight run replays exactly as before (so the
// orchestration version stays 1.0; see docs/extending-node-types-and-connectors.md, section 8).
//
// FAILURE: a mapping that is not valid, a declared output schema the mapped object breaks, or an unresolved binding is a Validation failure (never retried).
// A binding whose path is missing fails in the orchestrator before this executor runs, unless the leaf is marked {"$optional": "..."} in the mapping.
//
// OUTPUT: the mapped object itself, so a later binding reads it as {{nodes.<id>.output.<field>}}. The summary states a count only, never a value.

namespace AgentPlatform.AgentRunner.Infrastructure.NodeExecutors;

using System.Text.Json;
using AgentPlatform.AgentContracts;
using AgentPlatform.AgentRunner.Application.Bindings;
using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentRunner.Application.Models;
using AgentPlatform.AgentRunner.Domain.Enums;
using AgentPlatform.AgentRunner.Infrastructure.Options;

/// <summary>Executor for a <c>"data.transform"</c> node: a pure JSON mapping.</summary>
public sealed class DataTransformNodeExecutor : INodeExecutor
{
    /// <summary>The node type this executor handles.</summary>
    public const string NodeType = "data.transform";

    private readonly IJsonSchemaValidator _schemas;

    /// <summary>Creates the executor.</summary>
    /// <param name="schemas">The JSON Schema validator for the optional declared output schema (null: the shared BCL validator).</param>
    public DataTransformNodeExecutor(IJsonSchemaValidator? schemas = null) => _schemas = schemas ?? JsonSchemaValidator.Default;

    /// <inheritdoc/>
    public bool CanHandle(string nodeType) => string.Equals(nodeType, NodeType, StringComparison.Ordinal);

    /// <summary>Produces the mapped object.</summary>
    /// <param name="context">The node's context; only its Properties are read.</param>
    /// <param name="cancellationToken">Cancellation (unused: the work is a pure in-memory computation).</param>
    /// <returns>The mapped object as the node's output, or a Validation failure.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Read the options; a missing Mapping is a Validation failure.
    /// 2. Take the orchestrator's resolved mapping; when the mapping held no bindings there is none, so evaluate the literal mapping with an empty scope
    ///    (a mapping that does hold bindings but arrives unresolved is refused rather than evaluated here, because resolved data must never be scanned again).
    /// 3. When an output schema is declared, require it to be an acceptable schema and the object to satisfy it.
    /// 4. Return the object as the output with a count-only summary.
    /// </remarks>
    public Task<NodeResult> ExecuteAsync(NodeContext context, CancellationToken cancellationToken)
    {
        DataTransformNodeOptions options;
        try
        {
            options = DataTransformNodeOptions.FromProperties(context.Properties);
        }
        catch (InvalidOperationException ex)
        {
            return Task.FromResult(NodeResult.Failed(context.NodeId, NodeErrorCategory.Validation, ex.Message));
        }

        string mappedJson;
        if (options.MappingResolved is not null)
        {
            mappedJson = options.MappingResolved;
        }
        else if (BindingTemplate.ContainsBinding(options.Mapping))
        {
            return Task.FromResult(NodeResult.Failed(context.NodeId, NodeErrorCategory.Validation, "The mapping's bindings were not resolved before the node ran."));
        }
        else
        {
            var empty = new BindingScope(null, new Dictionary<string, RetainedOutput>(), new Dictionary<string, AssetBindingValue>(), null);
            if (!MappingEvaluator.TryEvaluate(options.Mapping, empty, out mappedJson, out var mappingError))
            {
                return Task.FromResult(NodeResult.Failed(context.NodeId, NodeErrorCategory.Validation, mappingError));
            }
        }

        if (options.OutputSchemaJson is not null)
        {
            var schemaProblems = _schemas.ValidateSchemaDocument(options.OutputSchemaJson);
            if (schemaProblems.Count > 0)
            {
                return Task.FromResult(NodeResult.Failed(context.NodeId, NodeErrorCategory.Validation, "The node's OutputSchemaJson is not an acceptable JSON Schema: " + schemaProblems[0].Message));
            }

            var problems = _schemas.Validate(options.OutputSchemaJson, mappedJson);
            if (problems.Count > 0)
            {
                var lines = string.Join("; ", ResultEnvelopeSchema.ToLines(problems).Take(5));
                return Task.FromResult(NodeResult.Failed(context.NodeId, NodeErrorCategory.Validation, $"The mapped object does not match the node's OutputSchemaJson ({problems.Count} problem(s)): {lines}"));
            }
        }

        using var document = JsonDocument.Parse(mappedJson);
        var fields = document.RootElement.ValueKind == JsonValueKind.Object ? document.RootElement.EnumerateObject().Count() : 0;
        return Task.FromResult(NodeResult.Succeeded(context.NodeId, mappedJson, $"Mapped {fields} field(s)."));
    }
}
