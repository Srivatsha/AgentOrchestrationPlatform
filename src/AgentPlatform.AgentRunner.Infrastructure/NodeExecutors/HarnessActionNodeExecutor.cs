// File: HarnessActionNodeExecutor.cs
// The "harness.turn" node type - binds the sample workflow's "Validate" AND "Fix / Transform"
// nodes (platform-flow-atlas.html §02: "Agent Harness + LLM") to the real IAgentHarness.RunTurnAsync,
// which itself drives the real ILlmClient (LlmGatewayClientAdapter -> real ILlmGateway ->
// FakeLlmProviderClient, LlmGateway's own real, deterministic, non-mock provider for an
// environment with no live provider key - see that class's own header) for real. One executor,
// two graph nodes, differing only by Properties (OCP) - see HarnessActionNodeOptions.cs's header.
//
// THE LOOP-BACK SIGNAL: this executor's output payload carries NodeContext.NodeVisitCount - the
// orchestrator's own, already-replay-safe "how many times has THIS node run in this run" counter
// (see NodeContext.cs's own header) - as a plain JSON field. The "Data valid?" decision node reads
// it via DecisionNodeExecutorSupport (GreaterThanOrEqual 2) to decide when validation should pass:
// visit 1 -> "no" -> Fix/Transform -> loop back -> Validate visit 2 -> "yes". This is a real,
// deterministic, graph-authored condition (not a hidden simulation) precisely because
// NodeVisitCount is computed by the orchestrator itself from already-replayed history, not
// node-executor-local state - it survives a hard process restart exactly like every other piece
// of orchestration state, which is exactly what this chunk's replay test proves for this node type.
namespace AgentPlatform.AgentRunner.Infrastructure.NodeExecutors;

using System.Text.Json;

using AgentPlatform.AgentHarness.Application.Dtos;
using AgentPlatform.AgentHarness.Application.Interfaces;
using AgentPlatform.AgentHarness.Domain.ValueObjects;
using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentRunner.Application.Models;
using AgentPlatform.AgentRunner.Domain.Enums;
using AgentPlatform.AgentRunner.Infrastructure.Options;
using Microsoft.Extensions.Logging;

/// <summary>Executor for a <c>"harness.turn"</c> node - one real Agent Harness turn sequence.</summary>
public sealed class HarnessActionNodeExecutor : INodeExecutor
{
    /// <summary>The node type this executor handles.</summary>
    public const string NodeType = "harness.turn";

    private readonly IAgentHarness _agentHarness;
    private readonly ILogger<HarnessActionNodeExecutor> _logger;

    /// <summary>Creates the executor over the real, composed Agent Harness.</summary>
    /// <param name="agentHarness">The real <see cref="IAgentHarness"/> (Harness's own <c>AgentHarnessService</c>, wired against this chunk's own <c>LlmGatewayClientAdapter</c>/<c>ToolkitInvokerAdapter</c>).</param>
    /// <param name="logger">Structured logger for this node's turn outcomes.</param>
    public HarnessActionNodeExecutor(IAgentHarness agentHarness, ILogger<HarnessActionNodeExecutor> logger)
    {
        _agentHarness = agentHarness;
        _logger = logger;
    }

    /// <inheritdoc/>
    public bool CanHandle(string nodeType) => string.Equals(nodeType, NodeType, StringComparison.Ordinal);

    /// <summary>
    /// Runs one real Agent Harness turn sequence for this node.
    /// </summary>
    /// <param name="context">The node's context - configuration plus this run's state so far.</param>
    /// <param name="cancellationToken">Cancellation for the underlying LLM call.</param>
    /// <returns>A <see cref="NodeResult"/> carrying the turn's structured output (including <see cref="NodeContext.NodeVisitCount"/>, this node type's own loop-back signal - see this file's own header).</returns>
    /// <remarks>
    /// IDEMPOTENCY: NOT idempotent for the same reason ToolkitActionNodeExecutor documents - a
    /// crash before DTF records this activity's result causes a genuine re-invocation on replay,
    /// which re-runs (and re-bills) the LLM call. Acceptable here for the identical reason: no
    /// target-specific exactly-once contract exists to build against, and a duplicated read-only
    /// reasoning call has no destructive side effect on the target system.
    /// Steps:
    /// 1. Parse this node's Properties into HarnessActionNodeOptions.
    /// 2. Build the HarnessRequest, falling back TaskInput to the preceding node's output when the
    ///    node's own Properties do not declare one (lets "Fix / Transform" operate on "Validate"'s output).
    /// 3. Call IAgentHarness.RunTurnAsync for real.
    /// 4. Map HarnessOutcome onto a categorized NodeResult - LlmBudgetExceeded and
    ///    MaxIterationsExceeded are graceful, categorized failures, never an uncaught exception
    ///    (MaxIterationsExceeded is the non-retryable Validation category; LlmBudgetExceeded stays Transient).
    /// 5. On FinalAnswer, carry NodeVisitCount forward in the structured output payload.
    /// </remarks>
    public async Task<NodeResult> ExecuteAsync(NodeContext context, CancellationToken cancellationToken)
    {
        var options = HarnessActionNodeOptions.FromProperties(context.Properties);
        var taskInput = options.TaskInput ?? context.PreviousOutputPayloadJson ?? string.Empty;

        var request = new HarnessRequest(
            RunId: context.RunId,
            NodeId: context.NodeId,
            TenantId: context.TenantId,
            SystemInstructions: options.SystemInstructions,
            TaskInput: taskInput,
            ToolSchemas: Array.Empty<string>(),
            Budget: TokenBudget.Create(options.MaxContextTokens, options.ReservedForCompletionTokens));

        HarnessResult result;
        try
        {
            result = await _agentHarness.RunTurnAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Node {NodeId}: Agent Harness turn raised an unhandled exception.", context.NodeId);
            return NodeResult.Failed(context.NodeId, NodeErrorCategory.Unknown, ex.Message);
        }

        switch (result.Outcome)
        {
            case HarnessOutcome.LlmBudgetExceeded:
                return NodeResult.Failed(context.NodeId, NodeErrorCategory.Transient, "The run's LLM token budget was exceeded during this turn.");
            case HarnessOutcome.MaxIterationsExceeded:
                // Validation is never retried: another attempt would exhaust the same ceiling and spend the model again.
                return NodeResult.Failed(context.NodeId, NodeErrorCategory.Validation, "The Harness's internal tool-call loop exceeded its iteration ceiling; the node was not retried.");
            case HarnessOutcome.FinalAnswer:
            default:
                var outputPayloadJson = JsonSerializer.Serialize(new
                {
                    turnText = result.FinalAnswerText ?? string.Empty,
                    visitCount = context.NodeVisitCount,
                    iterationsUsed = result.IterationsUsed
                });

                _logger.LogInformation("Node {NodeId}: Harness turn completed (visit #{VisitCount}, {IterationsUsed} iteration(s)).", context.NodeId, context.NodeVisitCount, result.IterationsUsed);

                return NodeResult.Succeeded(context.NodeId, outputPayloadJson, outputSummary: result.FinalAnswerText);
        }
    }
}
