// File: TerminalNodeExecutor.cs
// Executor for the sample workflow's two terminal nodes ("Rejected", "Completed" -
// platform-flow-atlas.html §02) and any future graph's terminal node: a node with zero outgoing
// edges the interpreter's own GraphInterpreterService.GetNextStep already recognizes as "walk
// complete" the moment it is reached. This executor's only job is to produce a well-formed,
// idempotent NodeResult so the orchestrator has something to record as the run's final output
// (WorkflowRunOutput) - it performs no side effect of its own, which is also why it is trivially,
// unconditionally idempotent (this chunk's own Definition of Done: "every INodeExecutor is
// idempotent, or explicitly documents why it's safe not to be").
//
// The sample workflow has TWO distinct terminals with opposite meanings ("Rejected" vs
// "Completed") sharing this one node type/executor - distinguished purely by each node's own
// Properties["Outcome"] configuration (default "Succeeded"), never by a second executor type, so
// WorkflowRunOutput.Succeeded (derived from RoutingOutcome) still tells a caller which terminal a
// run actually reached.
//
// build-queue-dispatch (brief D6, amendment QD-A07): an End step MAY declare the result of a queue performer's run in an optional Result property (a JSON mapping, bindable;
// the orchestrator adds ResultResolved when it held bindings). When the outcome is a success and Result is set, the node's output is exactly { "queueItemResult": { ... } } (the
// resolved object) instead of the carried-forward previous output; the queue consumer reads ONLY that member and stores it, capped and redacted, on the successful queue item. The member
// is deliberately NOT called "result": agent outputs already carry a top-level "result", and a carried-forward output must never land on an item unless the author asked.
// Without Result (or on a Failed outcome) nothing changes. Still a pure function of the properties: no I/O, no clock.
namespace AgentPlatform.AgentRunner.Infrastructure.NodeExecutors;

using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentRunner.Application.Models;
using System.Text.Json;
using AgentPlatform.AgentRunner.Domain.Enums;

/// <summary>No-op executor for a graph's terminal ("Rejected"/"Completed"-style) nodes.</summary>
public sealed class TerminalNodeExecutor : INodeExecutor
{
    /// <summary>The node type this executor handles.</summary>
    public const string NodeType = "terminal";

    /// <inheritdoc/>
    public bool CanHandle(string nodeType) => string.Equals(nodeType, NodeType, StringComparison.Ordinal);

    /// <summary>
    /// Idempotently marks a terminal node reached, carrying forward whatever the preceding node
    /// already produced (so a run's final <c>OutputPayloadJson</c> still reflects real work,
    /// rather than being overwritten with nothing).
    /// </summary>
    /// <param name="context">The terminal node's context.</param>
    /// <param name="cancellationToken">Unused - this executor performs no I/O.</param>
    /// <returns>
    /// A <see cref="NodeResult"/> reporting the node's configured outcome (default
    /// <see cref="NodeExecutionStatus.Succeeded"/>; "Failed" for a rejection-style terminal).
    /// </returns>
    public Task<NodeResult> ExecuteAsync(NodeContext context, CancellationToken cancellationToken)
    {
        var configuredOutcome = context.Properties.TryGetValue("Outcome", out var outcomeText) ? outcomeText : nameof(NodeOutcome.Succeeded);

        // Constructed directly (not via NodeResult.Failed's factory, which requires a category) so
        // ErrorCategory stays null - reaching a "Rejected"-style terminal is a normal business
        // outcome, never a system error, per NodeOutcome.cs's own documented convention.
        var failedOutcome = string.Equals(configuredOutcome, nameof(NodeOutcome.Failed), StringComparison.OrdinalIgnoreCase);
        var output = context.PreviousOutputPayloadJson;
        if (!failedOutcome && DeclaredResult(context.Properties) is { } declared)
        {
            if (declared.Error is not null)
            {
                return Task.FromResult(NodeResult.Failed(context.NodeId, NodeErrorCategory.Validation, declared.Error));
            }

            output = declared.OutputJson;
        }

        var result = failedOutcome
            ? new NodeResult(context.NodeId, NodeExecutionStatus.Failed, output, $"Run ended at terminal node '{context.NodeId}'.", ErrorCategory: null, ErrorMessage: null, ExternalEventName: null)
            : NodeResult.Succeeded(context.NodeId, output, outputSummary: $"Reached terminal node '{context.NodeId}'.");

        return Task.FromResult(result);
    }

    /// <summary>The declared queue item result of an End step: its output JSON, or a plain error; null when the step declares none.</summary>
    /// <param name="properties">The node's (already binding-resolved) properties.</param>
    /// <returns>Null when Result is not set; otherwise either the output <c>{"queueItemResult":{...}}</c> or an error text (never a value).</returns>
    /// <remarks>
    /// Steps:
    /// 1. No Result (or white space) means nothing is declared.
    /// 2. Use the resolved copy the orchestrator made when the mapping held bindings; an authored mapping that still holds a binding was not resolved and is an error.
    /// 3. The value must parse as a JSON object; write it under "queueItemResult". Size and depth are judged later, by the queue consumer, which stores a RESULT_TOO_LARGE or RESULT_INVALID marker.
    /// </remarks>
    private static (string? OutputJson, string? Error)? DeclaredResult(IReadOnlyDictionary<string, string> properties)
    {
        if (!properties.TryGetValue("Result", out var authored) || string.IsNullOrWhiteSpace(authored))
        {
            return null;
        }

        var json = properties.TryGetValue("ResultResolved", out var resolved) && !string.IsNullOrWhiteSpace(resolved) ? resolved : authored;
        if (!properties.ContainsKey("ResultResolved") && json.Contains("{{", StringComparison.Ordinal))
        {
            return (null, "The End step's Result bindings were not resolved before the node ran.");
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return (null, "The End step's Result must be one JSON object.");
            }

            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream))
            {
                writer.WriteStartObject();
                writer.WritePropertyName("queueItemResult");
                document.RootElement.WriteTo(writer);
                writer.WriteEndObject();
            }

            return (System.Text.Encoding.UTF8.GetString(stream.ToArray()), null);
        }
        catch (JsonException)
        {
            return (null, "The End step's Result must be one JSON object.");
        }
    }
}
