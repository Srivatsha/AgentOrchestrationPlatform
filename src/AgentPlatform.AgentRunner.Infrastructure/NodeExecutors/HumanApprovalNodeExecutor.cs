// File: HumanApprovalNodeExecutor.cs
// The "approval.human" node type - the sample workflow's "Human Approval" node
// (platform-flow-atlas.html §02: "HITL wait - pauses the run"). Per this chunk's own Do-not list
// ("Do not special-case the human-approval node's wait mechanism outside the same INodeExecutor
// contract every other node type uses"), this executor is a perfectly ordinary INodeExecutor -
// the pause itself is entirely WorkflowOrchestration.cs's generic AwaitingExternalEvent handling
// (see that file's own header), never special-cased here or in the interpreter's core loop.
//
// TWO-INVOCATION PROTOCOL (mirrors WorkflowOrchestration.cs's own remarks):
// - First invocation (NodeContext.ExternalEventPayloadJson == null): create the real approval
//   task via IApprovalTaskService.CreateAsync (a real HTTP call to ApprovalsHitl.Api - see
//   HttpApprovalTaskServiceClient.cs's own header for its current, disclosed authentication gap),
//   then return NodeResult.AwaitingExternalEvent so the orchestrator suspends.
// - Second invocation (ExternalEventPayloadJson populated, after the orchestrator's own
//   context.WaitForExternalEvent resolved): read the resolved decision code ("Approved"/
//   "Rejected", exactly as DurableTaskWorkflowEventPublisher.cs raises it) and produce the node's
//   real Succeeded routing outcome, carrying the decision forward as structured output for the
//   downstream "Approved?" decision node to branch on.
//
// IDEMPOTENCY: NOT idempotent on the first invocation, disclosed rather than silently assumed
// (same honest caveat ToolkitActionNodeExecutor/HarnessActionNodeExecutor document): if the host
// process crashes after CreateAsync's HTTP call succeeds but before DTF durably records this
// activity's AwaitingExternalEvent result, a replay re-invokes this executor from scratch and
// creates a SECOND approval task for the same node. The second invocation (after the wait
// resolves) IS idempotent - it is a pure read of the already-resolved event payload.
namespace AgentPlatform.AgentRunner.Infrastructure.NodeExecutors;

using System.Text.Json;

using AgentPlatform.ApprovalsHitl.Application.Interfaces;
using AgentPlatform.ApprovalsHitl.Application.Models;
using AgentPlatform.ApprovalsHitl.Domain.Enums;
using AgentPlatform.ApprovalsHitl.Domain.ValueObjects;
using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentRunner.Application.Models;
using AgentPlatform.AgentRunner.Domain.Enums;
using AgentPlatform.AgentRunner.Infrastructure.ExternalServices;
using AgentPlatform.AgentRunner.Infrastructure.Options;
using AgentPlatform.AgentRunner.Infrastructure.Orchestration;
using Microsoft.Extensions.Logging;

/// <summary>Executor for an <c>"approval.human"</c> node - a real HITL gate, paused via the orchestrator's generic external-event mechanism.</summary>
public sealed class HumanApprovalNodeExecutor : INodeExecutor
{
    /// <summary>
    /// The deserialization target for <see cref="Infrastructure.ExternalServices.DurableTaskWorkflowEventPublisher"/>'s
    /// own JSON object payload shape - a plain class with settable properties, not a
    /// <c>record</c>/positional type, specifically so <c>System.Text.Json</c> binds it by property
    /// name (case-insensitively, see <see cref="ParsePayload"/>'s own remarks) rather than requiring
    /// an exact constructor-parameter match.
    /// </summary>
    private sealed class ApprovalResolvedEventPayload
    {
        /// <summary>"Approved" or "Rejected".</summary>
        public string? DecisionCode { get; set; }

        /// <summary>The resolved approval task's id, as a string (parsed defensively - see <see cref="ParsePayload"/>).</summary>
        public string? ApprovalTaskId { get; set; }
    }

    /// <summary>The node type this executor handles.</summary>
    public const string NodeType = "approval.human";

    private readonly IApprovalTaskService _approvalTaskService;
    private readonly ILogger<HumanApprovalNodeExecutor> _logger;

    /// <summary>Creates the executor over the real Approvals task service.</summary>
    /// <param name="approvalTaskService">The real <see cref="IApprovalTaskService"/> (this chunk's own <see cref="HttpApprovalTaskServiceClient"/>).</param>
    /// <param name="logger">Structured logger for approval-gate lifecycle events.</param>
    public HumanApprovalNodeExecutor(IApprovalTaskService approvalTaskService, ILogger<HumanApprovalNodeExecutor> logger)
    {
        _approvalTaskService = approvalTaskService;
        _logger = logger;
    }

    /// <inheritdoc/>
    public bool CanHandle(string nodeType) => string.Equals(nodeType, NodeType, StringComparison.Ordinal);

    /// <inheritdoc/>
    public async Task<NodeResult> ExecuteAsync(NodeContext context, CancellationToken cancellationToken)
    {
        if (context.ExternalEventPayloadJson is not null)
        {
            return ResolveFromEventPayload(context);
        }

        var options = HumanApprovalNodeOptions.FromProperties(context.Properties);

        // The Approvals API call below is authenticated with a service token for THIS run's tenant.
        using var tenantScope = ServiceCallScope.ForTenant(context.TenantId);

        try
        {
            var taskId = await _approvalTaskService.CreateAsync(new CreateApprovalTaskRequest(
                new RunId(context.RunId),
                context.NodeId,
                options.AssigneeRule,
                TimeSpan.FromMinutes(options.SlaWindowMinutes))).ConfigureAwait(false);

            _logger.LogInformation("Node {NodeId}: created approval task {ApprovalTaskId}; awaiting resolution.", context.NodeId, taskId.Value);

            return NodeResult.AwaitingExternalEvent(context.NodeId, WorkflowOrchestration.ApprovalResolvedEventName, $"Awaiting human approval (task {taskId.Value}).");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Node {NodeId}: failed to create the approval task.", context.NodeId);
            return NodeResult.Failed(context.NodeId, NodeErrorCategory.Transient, $"Failed to create approval task: {ex.Message}");
        }
    }

    /// <summary>Produces this node's real routing outcome once the human's decision has resolved.</summary>
    /// <param name="context">The node's context, with <see cref="NodeContext.ExternalEventPayloadJson"/> populated.</param>
    /// <returns>
    /// A <see cref="NodeResult"/> always reporting <see cref="NodeExecutionStatus.Succeeded"/> - the
    /// approval PROCESS succeeded in obtaining a decision regardless of which way it went; the
    /// downstream "Approved?" decision node (not this executor) is what branches Approved-vs-Rejected.
    /// </returns>
    private NodeResult ResolveFromEventPayload(NodeContext context)
    {
        var (decisionCode, approvalTaskId) = ParsePayload(context.ExternalEventPayloadJson!);
        var decision = ApprovalDecisionExtensions.ParseCode(decisionCode);

        var outputPayloadJson = JsonSerializer.Serialize(new { decision = decision.ToCode() });

        // approvalTaskId (see this file's own header, "REVISION CYCLE 1") is logged for
        // correlation only - it is not yet consulted for anything decision-affecting, since the
        // sample workflow never has more than one approval task outstanding per node visit today.
        // It exists so a future revision CAN correlate the event to the specific task that was
        // resolved, rather than assuming there is only ever one, without a further wire-shape change.
        _logger.LogInformation(
            "Node {NodeId}: approval resolved as {Decision} (approval task {ApprovalTaskId}).",
            context.NodeId, decision, approvalTaskId);

        return NodeResult.Succeeded(context.NodeId, outputPayloadJson, outputSummary: $"Approval resolved: {decision}.");
    }

    /// <summary>
    /// Parses the raw external-event payload DTF hands <c>OnEvent</c>/<c>ExternalEventPayloadJson</c>
    /// with into a decision code and (if present) the resolved approval task's id.
    /// </summary>
    /// <param name="rawPayload">The raw payload as received.</param>
    /// <returns>The decision code, and the approval task id if the payload carried one (default <see cref="Guid.Empty"/> otherwise).</returns>
    /// <remarks>
    /// Accepts three shapes, newest first:
    /// 1. REVISION CYCLE 1's own shape: a JSON object carrying a decision code and task id - what
    ///    <see cref="Infrastructure.ExternalServices.DurableTaskWorkflowEventPublisher"/> now raises
    ///    (see that class's own header for why the task id was added). Parsed with
    ///    <c>PropertyNameCaseInsensitive = true</c> deliberately - this is NOT a cosmetic choice:
    ///    System.Text.Json's default <c>JsonSerializer.Serialize</c> (what that publisher class
    ///    uses, with no naming policy configured) emits the .NET record's own PascalCase property
    ///    names ("DecisionCode"/"ApprovalTaskId") verbatim, not camelCase - a case-SENSITIVE
    ///    <c>JsonElement.TryGetProperty("decisionCode", ...)</c> lookup here would silently fail to
    ///    match that real payload every single time, falling through to the raw-string branches
    ///    below and handing <see cref="ApprovalDecisionExtensions.ParseCode"/> the entire undecoded
    ///    JSON object - exactly the real, caught-by-this-chunk's-own-replay-test failure mode
    ///    ("Unknown Decision value") this case-insensitive parse exists to prevent. Found running
    ///    WorkflowReplayTests.cs for real against the actual publisher, not by static review alone.
    /// 2. The legacy bare code ("Approved").
    /// 3. The legacy JSON-quoted code ("\"Approved\""), kept for any already-in-flight run whose
    ///    event was raised by a pre-revision publisher before this executor's own replay reaches
    ///    this second invocation.
    /// Resolved defensively (never throwing on a shape mismatch, falling through to the next
    /// candidate instead) rather than assuming one shape and failing confusingly on another - this
    /// classic-engine wire shape is not fully specified by the package's own documentation.
    /// </remarks>
    private static (string DecisionCode, Guid ApprovalTaskId) ParsePayload(string rawPayload)
    {
        try
        {
            var parsed = JsonSerializer.Deserialize<ApprovalResolvedEventPayload>(
                rawPayload,
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

            if (parsed is not null && !string.IsNullOrEmpty(parsed.DecisionCode))
            {
                var approvalTaskId = Guid.TryParse(parsed.ApprovalTaskId, out var parsedTaskId) ? parsedTaskId : Guid.Empty;
                return (parsed.DecisionCode, approvalTaskId);
            }
        }
        catch (JsonException)
        {
            // Fall through - not a JSON object payload at all (the legacy bare/quoted-string shapes
            // below), not a programming error.
        }

        if (rawPayload.Length >= 2 && rawPayload[0] == '"' && rawPayload[^1] == '"')
        {
            try
            {
                return (JsonSerializer.Deserialize<string>(rawPayload) ?? rawPayload, Guid.Empty);
            }
            catch (JsonException)
            {
                // Fall through - treat as a literal string that merely happens to start/end with a quote.
            }
        }

        return (rawPayload, Guid.Empty);
    }
}
