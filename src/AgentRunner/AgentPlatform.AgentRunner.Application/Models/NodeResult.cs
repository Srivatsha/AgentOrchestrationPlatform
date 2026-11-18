// File: NodeResult.cs
// The output of INodeExecutor.ExecuteAsync, and what flows back into the graph interpreter to
// pick the next edge. Status is deliberately three-valued (not just Domain.NodeOutcome's two),
// because this chunk's own Do-not list forbids special-casing the human-approval node's wait
// mechanism outside the ordinary INodeExecutor contract: AwaitingExternalEvent is a status ANY
// executor may return, not a human-approval-specific concept the orchestrator branches on by node
// type. WorkflowOrchestration.cs's own remarks document exactly how the orchestrator reacts to it
// generically. GetRoutingOutcome() is only meaningful once Status has resolved to Succeeded/Failed -
// see its own doc comment for why it throws otherwise, rather than returning a misleading default.
//
// GetRoutingOutcome() IS A METHOD, NOT A PROPERTY (found running this chunk's own replay test
// against a real, separately-hosted Worker process for the first time - exactly the class of
// defect this chunk's own tests exist to catch): DTF's classic engine (Microsoft.Azure.DurableTask.Core)
// serializes an activity's return value via Newtonsoft.Json to persist it as that activity's
// recorded result. Newtonsoft's default reflection-based serializer enumerates every public
// PROPERTY on the object being serialized - if this had been a property instead of a method, a
// perfectly valid NodeResult.AwaitingExternalEvent(...) return value would itself throw
// InvalidOperationException DURING serialization (Newtonsoft evaluating the property getter to
// decide what to write), turning every human-approval node's first invocation into a hard
// TaskFailedException that fails the whole run - never once caught by a unit test that only ever
// constructs and reads a NodeResult in-memory, without round-tripping it through DTF's own real
// serializer. Methods are invisible to both Newtonsoft.Json's and System.Text.Json's default
// reflection-based serialization (neither serializes methods, only properties/fields), which is
// what actually fixes this - not any serializer attribute, which would need a Newtonsoft.Json
// package reference this Application-layer project must never take (Domain/Application stay
// concrete-serializer-free; DTF's own Newtonsoft dependency belongs entirely to Infrastructure,
// per the Project structure convention).

using AgentPlatform.AgentRunner.Domain.Enums;

namespace AgentPlatform.AgentRunner.Application.Models;

/// <summary>How one <see cref="Interfaces.INodeExecutor.ExecuteAsync"/> call concluded.</summary>
public enum NodeExecutionStatus
{
    /// <summary>The node completed its work (or a decision node selected its "yes" branch).</summary>
    Succeeded,

    /// <summary>The node's work failed (or a decision node selected its "no" branch) - see <see cref="NodeResult.ErrorCategory"/> to distinguish the two.</summary>
    Failed,

    /// <summary>
    /// The node cannot determine an outcome yet and is asking the orchestrator to suspend via
    /// <c>context.WaitForExternalEvent(NodeResult.ExternalEventName)</c> until an external system
    /// raises that event. The orchestrator then re-invokes this same node's executor a second
    /// time, with the resolved event payload attached to <see cref="NodeContext.ExternalEventPayloadJson"/>.
    /// </summary>
    AwaitingExternalEvent
}

/// <summary>The outcome of one node's execution, ready for the graph interpreter to route on.</summary>
/// <param name="NodeId">The node this result belongs to, echoed from the originating <see cref="NodeContext"/>.</param>
/// <param name="Status">How this execution concluded.</param>
/// <param name="OutputPayloadJson">The node's structured output as JSON, available to the next node via <see cref="NodeContext.PreviousOutputPayloadJson"/>. Null when there is nothing structured to carry forward.</param>
/// <param name="OutputSummary">A short, human-readable, already-trimmed summary of what the node produced - never a raw multi-KB payload.</param>
/// <param name="ErrorCategory">Populated only when <see cref="Status"/> is <see cref="NodeExecutionStatus.Failed"/> for a genuine failure (never set for a decision node's ordinary "no" branch).</param>
/// <param name="ErrorMessage">A human-readable failure summary, safe to log - populated only alongside <see cref="ErrorCategory"/>.</param>
/// <param name="ExternalEventName">Populated only when <see cref="Status"/> is <see cref="NodeExecutionStatus.AwaitingExternalEvent"/> - the DTF external-event name the orchestrator should wait on.</param>
public sealed record NodeResult(
    string NodeId,
    NodeExecutionStatus Status,
    string? OutputPayloadJson,
    string? OutputSummary,
    NodeErrorCategory? ErrorCategory,
    string? ErrorMessage,
    string? ExternalEventName)
{
    /// <summary>
    /// Projects this result onto the graph interpreter's two-valued routing vocabulary.
    /// </summary>
    /// <returns><see cref="NodeOutcome.Succeeded"/> or <see cref="NodeOutcome.Failed"/>, matching <see cref="Status"/>.</returns>
    /// <exception cref="InvalidOperationException">
    /// Thrown when <see cref="Status"/> is still <see cref="NodeExecutionStatus.AwaitingExternalEvent"/> -
    /// the orchestrator must never ask for a routing decision before resolving the wait; doing so
    /// would silently corrupt the graph walk rather than surfacing the programming error loudly.
    /// </exception>
    /// <remarks>A method, deliberately never a property - see this file's own header for why that distinction is load-bearing for DTF's own Newtonsoft.Json-based activity-result serialization.</remarks>
    public NodeOutcome GetRoutingOutcome() => Status switch
    {
        NodeExecutionStatus.Succeeded => NodeOutcome.Succeeded,
        NodeExecutionStatus.Failed => NodeOutcome.Failed,
        _ => throw new InvalidOperationException(
            $"NodeResult for node '{NodeId}' has Status={Status}; GetRoutingOutcome() is only defined once the external-event wait has resolved to Succeeded or Failed.")
    };

    /// <summary>Builds a successful result.</summary>
    /// <param name="nodeId">The node this result belongs to.</param>
    /// <param name="outputPayloadJson">Structured output for the next node, or null.</param>
    /// <param name="outputSummary">A short, human-readable summary, or null.</param>
    /// <returns>A <see cref="NodeResult"/> with <see cref="Status"/> set to <see cref="NodeExecutionStatus.Succeeded"/>.</returns>
    public static NodeResult Succeeded(string nodeId, string? outputPayloadJson, string? outputSummary) =>
        new(nodeId, NodeExecutionStatus.Succeeded, outputPayloadJson, outputSummary, null, null, null);

    /// <summary>Builds a failed result, always categorized - never left for an exception to escape uncategorized.</summary>
    /// <param name="nodeId">The node this result belongs to.</param>
    /// <param name="category">Why the node failed.</param>
    /// <param name="errorMessage">A human-readable, log-safe failure summary.</param>
    /// <param name="outputPayloadJson">Structured output to carry forward even on failure (e.g. a decision node's "no" branch data), or null.</param>
    /// <returns>A <see cref="NodeResult"/> with <see cref="Status"/> set to <see cref="NodeExecutionStatus.Failed"/>.</returns>
    public static NodeResult Failed(string nodeId, NodeErrorCategory category, string errorMessage, string? outputPayloadJson = null) =>
        new(nodeId, NodeExecutionStatus.Failed, outputPayloadJson, null, category, errorMessage, null);

    /// <summary>Builds a result asking the orchestrator to suspend on an external event.</summary>
    /// <param name="nodeId">The node this result belongs to.</param>
    /// <param name="externalEventName">The DTF external-event name to wait on.</param>
    /// <param name="outputSummary">A short, human-readable summary of what this node is waiting for, or null.</param>
    /// <returns>A <see cref="NodeResult"/> with <see cref="Status"/> set to <see cref="NodeExecutionStatus.AwaitingExternalEvent"/>.</returns>
    public static NodeResult AwaitingExternalEvent(string nodeId, string externalEventName, string? outputSummary) =>
        new(nodeId, NodeExecutionStatus.AwaitingExternalEvent, null, outputSummary, null, null, externalEventName);
}
