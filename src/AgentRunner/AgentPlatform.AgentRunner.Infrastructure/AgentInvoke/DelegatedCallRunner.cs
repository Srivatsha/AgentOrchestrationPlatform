// File: DelegatedCallRunner.cs
// build-agents-as-tools (queue step 17.1b-1; ADR 0007 sections 5, 8, 9 and 11.1). The delegate entry of PinnedToolBinding: what happens when a model calls one of the agent tools its binding offers.
// The tool name is generated from the callee's Agent Card (AgentCallToolNaming) and checked by the Harness against the binding's allow-list before this class is reached, so a name the model made up never gets here.
//
// THE GATES, in this order, each BEFORE the callee runs (a refusal is recorded directly as a refused row, audited as agent.delegated Denied, shown in the step's tree summary, and comes back to the caller as a
// structured tool error with the code in the JSON body and nothing else of the model's input):
//   1. DELEGATION_DEPTH     the callee would be deeper than min(tenant setting, hard maximum 3) levels below the step's own agent. (A call refused for going past the hard maximum itself would be at depth 4, which the
//                           RunAgentCalls table cannot hold (CHECK 0 to 3): it is audited and listed in the tree summary but has no row.)
//   2. DELEGATION_CYCLE     the callee's (agent, version) is already in the chain from the step's top agent down to the caller. A repeat of a SIBLING call (A calls B twice, one after the other) is not a cycle: only the chain counts.
//   3. AGENT_KIND_NOT_AVAILABLE   no transport adapter exists for the callee's Kind.
//   4. BUDGET_EXHAUSTED     the step's ONE shared allowance has no model turn or no tool call left for the callee.
//   5. AGENT_INPUT_MISMATCH the arguments do not satisfy the callee's input schema (the same validator agent.invoke uses for typed inputs).
// A call that passes is inserted as working, audited Granted, handed to the adapter chosen by the Kind (Local today), and its row is finished once: completed, or failed with a code (TIMED_OUT for a callee
// that ran out of time). A callee failure comes back as a tool error and does not fail the step by itself; only the step's own cancellation (the activity token, which covers the whole tree) stops everything.
// The result of a completed call is the callee's validated output, shortened by the Harness's existing tool-result window.
//
// Nothing here logs or stores a prompt, an input, an output or a secret: ids, names, codes, counts and times only.

using System.Diagnostics;
using System.Text.Json;
using AgentPlatform.AgentCatalog.Application.Delegation;
using AgentPlatform.AgentCatalog.Domain.Rules;
using AgentPlatform.AgentContracts;
using AgentPlatform.AgentHarness.Application.Models;
using AgentPlatform.AgentRunner.Infrastructure.AgentCalls;
using AgentPlatform.Observability.Application.Telemetry;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.AgentRunner.Infrastructure.AgentInvoke;

/// <summary>What one binding needs to offer and serve the delegate agents of one agent in a step's tree.</summary>
/// <param name="Cards">The callee cards by their generated tool name.</param>
/// <param name="Scope">What the whole tree of the step shares.</param>
/// <param name="Position">The agent that owns this binding.</param>
/// <param name="Transports">The adapters by Kind.</param>
/// <param name="Schemas">The JSON Schema validator for the callee's input schema.</param>
public sealed record DelegationRunContext(
    IReadOnlyDictionary<string, AgentCard> Cards,
    DelegationStepScope Scope,
    DelegationPosition Position,
    AgentCallTransportRegistry Transports,
    IJsonSchemaValidator Schemas);

/// <summary>Serves one delegated call: the gates, the record, the audit and the hand-off to the transport adapter.</summary>
public static class DelegatedCallRunner
{
    /// <summary>The longest callee summary text handed back to the caller.</summary>
    private const int MaxSummaryLength = 500;

    /// <summary>The most input-contract problem lines handed back to the caller.</summary>
    private const int MaxProblemLines = 3;

    /// <summary>Code when a callee ran out of time.</summary>
    public const string TimedOutCode = "TIMED_OUT";

    /// <summary>Code when the shared allowance has nothing left for the callee.</summary>
    public const string BudgetExhaustedCode = "BUDGET_EXHAUSTED";

    /// <summary>Code when the arguments do not satisfy the callee's input schema.</summary>
    public const string InputMismatchCode = "AGENT_INPUT_MISMATCH";

    /// <summary>Code when no adapter exists for the callee's Kind.</summary>
    public const string KindNotAvailableCode = AgentKinds.NotAvailableCode;

    /// <summary>Serves one call to a delegate agent.</summary>
    /// <param name="context">The binding's delegation context.</param>
    /// <param name="card">The callee's card (looked up by the generated tool name).</param>
    /// <param name="request">The tool call from the caller's model.</param>
    /// <param name="logger">Logger (NLog behind ILogger); ids, codes and exception types only.</param>
    /// <param name="cancellationToken">The activity token: it covers the whole tree and is never turned into a result.</param>
    /// <returns>The tool result: the callee's output, or a structured refusal or failure.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Work out the callee's depth and its deterministic call id (the same call of a re-run attempt gets the same id).
    /// 2. Run the gates in order (depth, cycle, kind adapter, allowance, input). A refusal: write the refused row, audit Denied, add the tree node, return a Refused tool error.
    /// 3. Otherwise audit Granted (a host without audit throws here, before anything is stored or called), insert the working row, and call the adapter with a usage tally of its own.
    /// 4. A cancellation finishes the row as failed (CANCELLED) and rethrows; any other exception becomes a failed result (CALL_ERROR) logged by type.
    /// 5. Finish the row once with the state, the code and the callee's own tokens and cost, add the tree node, and map the result to the tool result. An adapter that refused the call (the run-time read-only check,
    ///    DELEGATE_NOT_READ_ONLY) finishes the row as refused and adds a Denied audit record after the Granted one, and the caller gets a Refused tool error.
    /// </remarks>
    public static async Task<ToolInvocationResult> InvokeAsync(
        DelegationRunContext context, AgentCard card, ToolInvocationRequest request, ILogger logger, CancellationToken cancellationToken)
    {
        var scope = context.Scope;
        var caller = context.Position;
        var depth = caller.Depth + 1;
        var callId = AgentCallIds.Child(scope.RunId, scope.NodeId, caller.CallId, request.ToolCallId);
        var started = DateTime.UtcNow;
        var start = new AgentCallStart(scope.RunId, scope.NodeId, callId, caller.CallId, scope.TenantId, scope.ProjectId, card.AgentId, card.AgentVersionId, card.Kind, depth, started);
        using var activity = PlatformTelemetry.Source.StartActivity("agent.call");
        activity?.SetTag(TelemetryAttributeNames.PlatformAgentKind, card.Kind);
        activity?.SetTag(TelemetryAttributeNames.PlatformDelegationDepth, depth);

        var transport = context.Transports.Find(card.Kind);
        var refusal = Gate(context, card, request.ArgumentsJson, depth, transport is not null, out var detail);
        if (refusal is not null)
        {
            activity?.SetTag(TelemetryAttributeNames.PlatformOutcome, "refused");
            logger.LogWarning("Node {NodeId}: a call to agent version {CalleeVersionId} at depth {Depth} was refused with {Code}; the callee did not run.", scope.NodeId, card.AgentVersionId, depth, refusal);
            if (depth <= DelegationLimits.HardMaxDepth)
            {
                await scope.Recorder.RecordRefusedAsync(start, refusal, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                // The table holds depths 0 to 3 only (migration 0086 CHECK), so a call refused for going past the hard maximum has no row; it is still audited and shown in the step's tree summary.
                logger.LogInformation("Node {NodeId}: the refused call at depth {Depth} is past the hard maximum and is not stored as a row (audited and in the tree summary).", scope.NodeId, depth);
            }

            await scope.Audit.RecordAsync(AuditRecord(context, card, depth, refusal), cancellationToken).ConfigureAwait(false);
            scope.Tree.Add(callId, caller.CallId, card.Name, card.Version, card.Kind, depth, AgentCallStates.Refused, refusal, 0, 0, 0m, 0);
            return Refused(request, refusal, detail ?? MessageFor(refusal, scope.MaxDepth));
        }

        // The grant is audited BEFORE the row and the callee exist: a host with no audit (fail-closed default) stops here and nothing is called unaudited.
        await scope.Audit.RecordAsync(AuditRecord(context, card, depth, null), cancellationToken).ConfigureAwait(false);
        await scope.Recorder.StartAsync(start, cancellationToken).ConfigureAwait(false);
        var usage = new HarnessUsageTally();
        var clock = Stopwatch.StartNew();
        AgentCallResult result;
        try
        {
            result = await transport!.CallAsync(new AgentCallRequest(scope, caller, callId, request.ToolCallId, card, request.ArgumentsJson, usage), cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            await FinishAsync(scope, callId, AgentCallStates.Failed, "CANCELLED", usage, CancellationToken.None).ConfigureAwait(false);
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning("Node {NodeId}: the call to agent version {CalleeVersionId} raised {ExceptionType}; it is returned to the caller as a failed call.", scope.NodeId, card.AgentVersionId, ex.GetType().Name);
            result = AgentCallResult.Failed("CALL_ERROR");
        }

        clock.Stop();
        await FinishAsync(scope, callId, result.State, result.RefusalCode, usage, cancellationToken).ConfigureAwait(false);
        if (result.State == AgentCallStates.Refused && result.RefusalCode is not null)
        {
            // The adapter refused after the call was admitted (the run-time read-only check): the Granted audit above stands as the admission, and this Denied record is the final decision.
            await scope.Audit.RecordAsync(AuditRecord(context, card, depth, result.RefusalCode), cancellationToken).ConfigureAwait(false);
        }
        else if (result.State == AgentCallStates.Failed)
        {
            // An admitted call that failed: one closing record (outcome Error) with the real cause, so the audit says why and not only that the call began.
            await scope.Audit.RecordAsync(AuditRecord(context, card, depth, result.RefusalCode ?? "AGENT_FAILED", failed: true), cancellationToken).ConfigureAwait(false);
        }

        scope.Tree.Add(callId, caller.CallId, card.Name, card.Version, card.Kind, depth, result.State, result.RefusalCode, usage.InputTokens, usage.OutputTokens, usage.CostUsd, clock.ElapsedMilliseconds);
        activity?.SetTag(TelemetryAttributeNames.PlatformOutcome, result.State);
        return ToToolResult(request, result);
    }

    /// <summary>Runs the five gates in order.</summary>
    /// <param name="context">The binding's delegation context.</param>
    /// <param name="card">The callee's card.</param>
    /// <param name="argumentsJson">The caller's arguments.</param>
    /// <param name="depth">The callee's depth.</param>
    /// <param name="hasAdapter">True when an adapter exists for the callee's Kind.</param>
    /// <param name="detail">Receives extra plain text for the input mismatch (paths and fixed text only), else null.</param>
    /// <returns>The refusal code, or null when every gate passes.</returns>
    /// <remarks>Steps: depth, then cycle on the chain (agent id and version id both equal), then the adapter, then the allowance (at least one turn and one tool call), then the callee's input schema.</remarks>
    internal static string? Gate(DelegationRunContext context, AgentCard card, string argumentsJson, int depth, bool hasAdapter, out string? detail)
    {
        detail = null;
        if (depth > Math.Min(context.Scope.MaxDepth, DelegationLimits.HardMaxDepth))
        {
            return DelegationCodes.Depth;
        }

        if (context.Position.Chain.Any(l => l.AgentId == card.AgentId && l.AgentVersionId == card.AgentVersionId))
        {
            return DelegationCodes.Cycle;
        }

        if (!hasAdapter)
        {
            return KindNotAvailableCode;
        }

        if (context.Scope.Allowance.RemainingTurns < 1 || context.Scope.Allowance.RemainingToolCalls < 1)
        {
            return BudgetExhaustedCode;
        }

        var problems = context.Schemas.Validate(card.InputSchemaJson, argumentsJson);
        if (problems.Count > 0)
        {
            detail = MessageFor(InputMismatchCode, context.Scope.MaxDepth) + " " + string.Join("; ", ResultEnvelopeSchema.ToLines(problems).Take(MaxProblemLines));
            return InputMismatchCode;
        }

        return null;
    }

    /// <summary>The fixed plain sentence for a refusal or failure code.</summary>
    /// <param name="code">The code.</param>
    /// <param name="maxDepth">The depth limit of this step.</param>
    /// <returns>A sentence that holds no input, name or secret.</returns>
    internal static string MessageFor(string code, int maxDepth) => code switch
    {
        DelegationCodes.Depth => $"The call was refused: agents may call other agents at most {maxDepth} level(s) deep in this step.",
        DelegationCodes.Cycle => "The call was refused: that agent is already part of this chain of calls.",
        BudgetExhaustedCode => "The call was refused: this step has used up the model turns or tool calls it is allowed to spend.",
        InputMismatchCode => "The call was refused: the input does not match the called agent's input contract.",
        KindNotAvailableCode => "The call was refused: this kind of agent cannot be called yet.",
        TimedOutCode => "The called agent ran out of time and gave no answer.",
        DelegationCodes.NotReadOnly => "The call was refused: the called agent may only read and decide, and it is not read-only now.",
        DelegationCodes.Unverified => "The call was refused: the called agent could not be checked to be read-only, so it was not run.",
        CalleeFailureClassifier.LoginRefusedCode => "The called agent could not sign in to its data source, so it gave no answer.",
        CalleeFailureClassifier.IterationLimitCode => "The called agent used all the model turns it was allowed without finishing, so it gave no answer.",
        CalleeFailureClassifier.OutputMismatchCode => "The called agent's answer did not match its output contract, so it was not used.",
        "LLM_BUDGET_EXCEEDED" => "The called agent stopped because the model usage budget was used up.",
        "CONTEXT_LIMIT" => "The called agent's task was too large for its model's context, so it gave no answer.",
        "MODEL_CALL_FAILED" => "The called agent could not reach its model, so it gave no answer.",
        CalleeFailureClassifier.ReportedFailedCode => "The called agent reported that it could not do the task.",
        _ => "The called agent did not return a valid answer."
    };

    /// <summary>Builds the audit record of one call's decision.</summary>
    /// <param name="context">The binding's delegation context.</param>
    /// <param name="card">The callee's card.</param>
    /// <param name="depth">The callee's depth.</param>
    /// <param name="refusal">The refusal code, or null when granted.</param>
    /// <returns>The record (ids, kind, depth and code only).</returns>
    private static AgentDelegationAuditRecord AuditRecord(DelegationRunContext context, AgentCard card, int depth, string? refusal, bool failed = false) =>
        new(context.Scope.TenantId, context.Scope.ProjectId, context.Scope.RunId, context.Scope.NodeId, context.Position.Self.AgentId, context.Position.Self.AgentVersionId, card.AgentId, card.AgentVersionId, card.Kind, depth, refusal, failed);

    /// <summary>Finishes a call row with the callee's own usage.</summary>
    /// <param name="scope">The step's scope.</param>
    /// <param name="callId">The call.</param>
    /// <param name="state">The terminal state.</param>
    /// <param name="code">The code, or null.</param>
    /// <param name="usage">The callee's own tally.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>A task that completes when written (or logged).</returns>
    private static Task FinishAsync(DelegationStepScope scope, Guid callId, string state, string? code, HarnessUsageTally usage, CancellationToken cancellationToken) =>
        scope.Recorder.FinishAsync(new AgentCallFinish(scope.RunId, scope.NodeId, callId, state, code, usage.InputTokens, usage.OutputTokens, usage.CostUsd, DateTime.UtcNow), cancellationToken);

    /// <summary>Maps the contract's result to the tool result the caller's model reads.</summary>
    /// <param name="request">The tool call.</param>
    /// <param name="result">The adapter's result.</param>
    /// <returns>For a completed result the data part (and the short text part); otherwise a structured error. A callee failure is a tool error the caller can read, never a platform fault, so the caller's loop goes on.</returns>
    private static ToolInvocationResult ToToolResult(ToolInvocationRequest request, AgentCallResult result)
    {
        if (result.State == AgentCallStates.Completed && result.Data is not null)
        {
            using var data = JsonDocument.Parse(result.Data.Json);
            // The summary is free text written by the callee's model: it travels under a field name that marks it untrusted, capped, and never as an instruction.
            var summary = result.Text?.Text;
            if (summary is { Length: > MaxSummaryLength })
            {
                summary = summary[..MaxSummaryLength];
            }

            return new ToolInvocationResult(request.ToolCallId, true, JsonSerializer.Serialize(new { state = AgentCallStates.Completed, result = data.RootElement, untrustedSummary = summary }), ToolInvocationErrorKind.None);
        }

        var code = result.RefusalCode ?? "AGENT_FAILED";
        if (result.State == AgentCallStates.Refused)
        {
            return Refused(request, code, MessageFor(code, 0));
        }

        return new ToolInvocationResult(
            request.ToolCallId,
            false,
            JsonSerializer.Serialize(new { error = code, state = result.State, message = MessageFor(code, 0) }),
            code == TimedOutCode ? ToolInvocationErrorKind.Timeout : ToolInvocationErrorKind.TargetRejected);
    }

    /// <summary>Builds the refused tool result.</summary>
    /// <param name="request">The tool call.</param>
    /// <param name="code">The refusal code.</param>
    /// <param name="message">The plain message.</param>
    /// <returns>A failed result of kind Refused with the code in the JSON body.</returns>
    private static ToolInvocationResult Refused(ToolInvocationRequest request, string code, string message) =>
        new(request.ToolCallId, false, JsonSerializer.Serialize(new { error = code, state = AgentCallStates.Refused, message }), ToolInvocationErrorKind.Refused);
}
