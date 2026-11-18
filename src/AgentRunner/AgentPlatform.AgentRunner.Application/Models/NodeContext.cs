// File: NodeContext.cs
// The input every INodeExecutor.ExecuteAsync receives - and, one layer out, the payload
// Infrastructure's NodeExecutionActivity actually schedules and DTF replays. Kept flat/JSON-
// friendly (a DTF activity input round-trips through JSON serialization) per the same reasoning
// build-walking-skeleton's own NodeExecutionRequest documents.
//
// SECURITY (A02 / this chunk's own Definition of Done - "NodeContext never carries a raw
// credential"): every field here is either graph-authored configuration (Properties, already
// public/non-secret workflow definition data) or run-scoped correlation identifiers. A node that
// needs a credential (a toolkit/session-backed action node) obtains one at the moment of use via
// the real Credential Broker (through Agent Runtime's ISessionProvider), never by reading a
// secret out of this record - see AgentRunner.Infrastructure.ExternalServices.HttpApiSessionProvider.
//
// NodeVisitCount/PreviousOutputPayloadJson/ExternalEventPayloadJson are this chunk's own additions
// beyond the walking skeleton's NodeExecutionRequest, added specifically to support: (a) the
// sample workflow's Validate/Fix loop-back needing a deterministic, replay-safe signal for "has
// this node already run for this run" without depending on any node-executor-local state (which
// would not survive a process restart - see WorkflowOrchestration.cs's own remarks for why this
// must be computed by the orchestrator itself, from already-replayed activity results, never a
// counter an executor keeps in memory); (b) letting a downstream node (a decision node) read the
// immediately-preceding node's structured output without a separate run-context store; and (c)
// the generalized "any node can ask the orchestrator to wait for an external event" mechanism
// this chunk's own WorkflowOrchestration.cs remarks document in full (the human-approval node's
// resume path, without special-casing that node type in the orchestrator's core loop).

namespace AgentPlatform.AgentRunner.Application.Models;

/// <summary>Everything an <see cref="Interfaces.INodeExecutor"/> needs to execute exactly one node.</summary>
/// <param name="RunId">The workflow run this execution belongs to.</param>
/// <param name="TenantId">The owning tenant, for downstream tenant-scoped calls (LLM Gateway budget, Credential Broker).</param>
/// <param name="NodeId">The node's identifier, echoed back in the result for correlation/logging.</param>
/// <param name="NodeType">The discriminator used by <see cref="Interfaces.INodeExecutorRegistry"/> to resolve the right executor.</param>
/// <param name="Properties">The node's type-specific configuration, copied verbatim from the graph document.</param>
/// <param name="NodeVisitCount">
/// How many times this specific <paramref name="NodeId"/> has been the orchestrator's current
/// node so far in this run, including this visit (1 on first visit, 2 the first time a loop-back
/// edge revisits it, and so on). Computed deterministically by the orchestrator from its own
/// already-replayed activity history - never node-executor-local state - so it survives a process
/// restart exactly like every other piece of orchestration state.
/// </param>
/// <param name="PreviousOutputPayloadJson">
/// The immediately-preceding executed node's <see cref="NodeResult.OutputPayloadJson"/>, or
/// <c>null</c> for the graph's start node. Lets a decision node branch on the prior node's
/// structured output without a separate run-context store.
/// </param>
/// <param name="ExternalEventPayloadJson">
/// <c>null</c> on a node's first invocation. Populated by the orchestrator, as JSON, only on the
/// second invocation of a node whose first-invocation <see cref="NodeResult"/> requested
/// <see cref="NodeResult.ExternalEventName"/> and the orchestrator's own
/// <c>context.WaitForExternalEvent</c> call has since resolved.
/// </param>
/// <param name="Attempt">Which attempt this is (1 for the first), for a node with a retry policy; 1 otherwise. Optional and
/// last so an input recorded before this field existed still deserializes. DTF's JsonDataConverter does NOT apply the parameter default for a missing property: it yields 0, which is safe because the activity writes Running only for Attempt > 1 and Retrying only for Attempt < MaxAttempts (see NodeContextBackCompatTests).</param>
/// <param name="MaxAttempts">How many attempts the node's retry policy allows in total (1 when it has none). Lets the
/// activity tell a failure that will be retried (the run is Retrying) from the last one.</param>
public sealed record NodeContext(
    Guid RunId,
    Guid TenantId,
    string NodeId,
    string NodeType,
    IReadOnlyDictionary<string, string> Properties,
    int NodeVisitCount,
    string? PreviousOutputPayloadJson,
    string? ExternalEventPayloadJson,
    int Attempt = 1,
    int MaxAttempts = 1,
    string? TraceParent = null,
    string? TraceState = null,
    DateTime? RunStartedUtc = null);
