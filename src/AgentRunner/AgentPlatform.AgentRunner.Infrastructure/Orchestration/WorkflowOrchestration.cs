// File: WorkflowOrchestration.cs
// THE deliverable this whole chunk exists to prove out: a real Durable Task Framework
// orchestration that interprets a workflow graph generically, by delegating every decision to
// Application's IGraphInterpreter and every side effect to a DTF activity. One instance of this
// class = one workflow run. Per component-technical-specification.md §7's CRITICAL note, RunTask
// must be deterministic: it contains zero direct I/O and zero non-deterministic calls (no
// DateTime.Now, no unseeded randomness, no direct HTTP/SQL). Everything that touches the outside
// world happens inside LoadGraphActivity/NodeExecutionActivity instead, whose recorded results
// DTF replays rather than re-executes after a process restart - the exact mechanism this chunk's
// mid-run-restart replay proof depends on.
//
// GATEWAY DISPATCH CONTRACT (constraints (a)/(b) from this chunk's pre-start review): this class
// is registered in DependencyInjection/AgentRunnerInfrastructureServiceCollectionExtensions.cs
// under a NameValueObjectCreator<TaskOrchestration>(OrchestrationName, OrchestrationVersion,
// instance) - NOT the DefaultObjectCreator build-walking-skeleton's own Tier 0 AddSkeletonWorkerHost
// used. DefaultObjectCreator registers a TaskOrchestration under its CLR type name; DTF's
// TaskHubClient.CreateOrchestrationInstanceAsync(string name, string version, ...) - the exact
// overload build-web-api-gateway's own DurableTaskWorkflowRunDispatcher calls - schedules by that
// declared name/version, not by CLR type. Registering under the wrong creator would leave every
// Gateway-scheduled run sitting unclaimed in DTF's queue forever; this was the precise mistake the
// pre-start review already caught and fixed for this chunk. OrchestrationName/OrchestrationVersion
// below are duplicated from AgentPlatform.WebApiGateway.Application.Interfaces.IWorkflowRunDispatcher's
// own fixed constants (see WorkflowRunInput.cs's header for why they are duplicated, not
// referenced, across this deployable boundary) - kept as internal consts here, right next to the
// orchestrator they name, plus asserted equal to the literal strings in this chunk's own
// integration test so a future edit to either side cannot silently drift without a failing test.
//
// THE GENERALIZED EXTERNAL-EVENT WAIT (how the human-approval node's pause works WITHOUT
// special-casing it - this chunk's own Do-not list: "Do not special-case the human-approval
// node's wait mechanism outside the same INodeExecutor contract every other node type uses"):
// §7 Step 6 describes this in terms of "the resolved node is a human-approval node." Read
// literally, that would mean the orchestrator's core loop has to know which NodeType means
// "pause" - exactly the special case the Do-not list forbids. This orchestrator instead reacts to
// NodeResult.Status == AwaitingExternalEvent, a status ANY INodeExecutor may return (see
// NodeResult.cs's own header) - the orchestrator has no idea, and does not care, that today only
// the human-approval executor happens to use it. When that status comes back, the orchestrator
// (not an activity - context.WaitForExternalEvent is a legal, deterministic-on-replay DTF
// scheduling primitive, not I/O) suspends until the named event resolves, then re-invokes the
// SAME node's NodeExecutionActivity a second time with the event's payload attached to
// NodeContext.ExternalEventPayloadJson, letting that same executor produce the node's real
// Succeeded/Failed routing outcome. This satisfies §7 Step 6's intent (the human-approval node
// really does pause the run) through a mechanism that is uniform across every node type, per this
// chunk's own Do-not list - not a contradiction of §7's prose, a more literal reading of its own
// "the same INodeExecutor contract every other node type uses" requirement elsewhere in this chunk's SKILL.md.
//
// REVISION CYCLE 1 FIX - THE EXTERNAL-EVENT RACE (found by Gamora, independently confirmed by
// Nebula and the Architect): this file's own earlier draft claimed "by the time replay reaches the
// point RunTask originally awaited this TCS, the corresponding history event has already been
// replayed and the TCS is already completed, so the await returns immediately." That claim is
// FALSE for the one case that actually matters in production: the FIRST time a given event is
// raised, not a replay of it. OnEvent is not only invoked for already-recorded history during
// replay - it is also invoked live, the instant a real "ApprovalResolved" event arrives over the
// wire, regardless of whether RunTask has reached its WaitForExternalEventAsync call yet. The
// classic engine does not serialize "RunTask reaches the await" before "OnEvent for that event
// fires" - a fast real-world caller (ApprovalTaskService.ResolveAsync, raising the event the
// instant a human resolves the task) can win that race easily, especially right after a process
// restart where RunTask has to replay its entire history (every earlier ScheduleTask) before it
// even reaches the WaitForExternalEvent call again. Trusting the old claim meant OnEvent's
// then-only check ("does _pendingExternalEventName match?") silently discarded the event -
// including when the field was still null - producing a SILENT, UNBOUNDED HANG: the
// hitl.ApprovalTasks row reads "Resolved" forever while the run never progresses, with no durable
// timer fallback and (previously) no logger anywhere in this class to even reveal it happened. The
// exact same race can drop a REPLAYED EventRaised history event too, so an already-resolved run
// can hang again after a second restart.
//
// THE FIX: buffer-then-consume. _pendingExternalEventWaits holds a TaskCompletionSource for every
// event name currently awaited; _bufferedExternalEvents holds the payload of any event OnEvent
// received for which nothing was awaiting yet. WaitForExternalEventAsync checks the buffer FIRST
// and returns an already-available payload synchronously if present - closing the race outright,
// not narrowing its window. OnEvent completes a matching pending wait if one exists, otherwise
// buffers the payload (and logs a warning - see OnEvent's own remarks for why logging there, and
// not in RunTask's body, does not compromise determinism) so a WaitForExternalEventAsync call that
// hasn't been reached yet picks it up the instant it is. Both dictionaries are keyed by
// (OrchestrationInstance.InstanceId, eventName), not event name alone: this orchestration object is
// registered as a DI singleton and handed to DTF via NameValueObjectCreator (see this chunk's own
// DI extensions header) as a single, reused instance, so without the instance-id component two
// DIFFERENT runs concurrently awaiting the same generic event name (e.g. two in-flight
// HumanApproval nodes in two different runs) could otherwise resolve or buffer into each other's
// wait. This also, by construction, supports a second, later approval node in the same run: each
// node's wait/event pair is scoped to this run's instance id and that occurrence's event name, and
// entries are removed from both dictionaries the moment they are consumed.

using System.Collections.Generic;
using System.Threading.Tasks;
using AgentPlatform.AgentRunner.Application.Bindings;
using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentRunner.Application.Mapping;
using AgentPlatform.AgentRunner.Application.Models;
using DurableTask.Core;
using DurableTask.Core.Exceptions;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.AgentRunner.Infrastructure.Orchestration;

/// <summary>
/// Interprets a workflow graph as a Durable Task Framework orchestration: loads the graph via an
/// activity, then repeatedly asks <see cref="IGraphInterpreter"/> what to run next and schedules
/// that node's execution as an activity, until the walk reports completion.
/// </summary>
public sealed partial class WorkflowOrchestration : TaskOrchestration<WorkflowRunOutput, WorkflowRunInput>
{
    /// <summary>
    /// The orchestration name this class MUST be registered under (see this file's own header) -
    /// duplicated, not referenced, from <c>IWorkflowRunDispatcher.OrchestrationName</c>.
    /// </summary>
    public const string OrchestrationName = "AgentPlatform.WorkflowRun";

    /// <summary>The orchestration version this class MUST be registered under. See <see cref="OrchestrationName"/>.</summary>
    public const string OrchestrationVersion = "1.0";

    /// <summary>
    /// The DTF external-event name the human-approval node (and, generically, any future
    /// AwaitingExternalEvent-returning executor keyed to an Approvals-style resume) waits on.
    /// </summary>
    public const string ApprovalResolvedEventName = "ApprovalResolved";

    /// <summary>
    /// The DTF external event the Gateway raises to ask this run to stop (component spec section 22).
    /// Duplicated, not referenced, from the Gateway's DurableTaskWorkflowRunDispatcher across the deployable
    /// boundary, like the orchestration name; a test pins the two strings equal.
    /// </summary>
    public const string RunCancelRequestedEventName = "RunCancelRequested";

    /// <summary>
    /// The fixed text a cancelled run's output carries when its cleanup could not finish. Fixed on purpose: the
    /// exception detail never goes into the stored run output (it is logged instead).
    /// </summary>
    public const string CleanupFailedSummary = "The run was cancelled, but closing its approval tasks failed. They may still be pending.";

    /// <summary>
    /// The hard ceiling on node executions for a single run, independent of the graph author's own
    /// exit condition.
    /// </summary>
    /// <remarks>
    /// DELIBERATELY A CONST, NOT READ FROM <see cref="Options.AgentRunnerOptions"/> (§7 Step 5 says
    /// the ceiling comes "from configuration" - read literally, this is a documented divergence,
    /// not unnoticed drift). A const is the more replay-safe choice for a value every in-flight
    /// orchestration's deterministic body consults on every single iteration:
    /// - Configuration is NOT part of DTF's recorded history. If this value came from
    ///   IOptions&lt;AgentRunnerOptions&gt; and an operator edited appsettings.json (or any config
    ///   source) between an orchestration's original execution and a later replay of the same
    ///   instance (e.g. after a Worker restart, or on a different Worker machine with slightly
    ///   different configuration), IGraphInterpreter.GetNextStep could receive a DIFFERENT ceiling
    ///   on replay than it did originally - silently corrupting the deterministic walk for a reason
    ///   that is invisible in DTF's own history and nearly impossible to diagnose after the fact.
    /// - A const value is baked into the compiled OrchestrationVersion ("1.0" above) itself:
    ///   changing it is, correctly, a code change. Per this chunk's own versioning-strategy
    ///   deliverable ("new logic ships under a new version identifier; in-flight runs finish on the
    ///   old version"), raising or lowering the ceiling should ship as a new orchestration version,
    ///   exactly like any other change to this orchestrator's decision-making - not as a
    ///   configuration toggle an operator can flip under in-flight runs without a version bump.
    /// </remarks>
    public const int MaxGraphIterations = 100;

    private readonly IGraphInterpreter _graphInterpreter;
    private readonly ILogger<WorkflowOrchestration> _logger;

    // EXTERNAL-EVENT WAIT MECHANISM (correction to this file's own earlier draft, which assumed a
    // context.WaitForExternalEvent<T> helper method that does not exist on this package's
    // OrchestrationContext - Microsoft.Azure.DurableTask.Core 3.9.0 is the "classic" engine, not
    // the newer Microsoft.DurableTask SDK). The classic engine's own documented pattern (see
    // TaskOrchestration<TResult,TInput>.OnEvent) is: override OnEvent, and complete a
    // TaskCompletionSource keyed by the event name currently being awaited, which RunTask then
    // awaits directly. See this file's own header ("REVISION CYCLE 1 FIX") for why a bare
    // name-to-TCS map is NOT sufficient on its own, and for the buffer-then-consume fix applied
    // here instead.
    private readonly object _externalEventLock = new();
    private readonly Dictionary<(string InstanceId, string EventName), TaskCompletionSource<string>> _pendingExternalEventWaits = new();
    private readonly Dictionary<(string InstanceId, string EventName), string> _bufferedExternalEvents = new();

    // COOPERATIVE CANCEL (section 22). One completion source per in-flight instance, replaced at the start
    // of every episode of RunTask and completed by OnEvent when RunCancelRequested is delivered. The
    // singleton orchestration object is shared by every instance and survives across episodes, so the
    // reset at RunTask's start is what makes a replay see the signal arrive at the same history position
    // it did originally, never earlier because a previous episode had already set it.
    private readonly Dictionary<string, TaskCompletionSource<string>> _cancelSignals = new();

    /// <summary>Creates the orchestration with the pure graph-interpreting service it delegates routing decisions to.</summary>
    /// <param name="graphInterpreter">
    /// The stateless, side-effect-free interpreter port. Safe to call directly from this
    /// deterministic orchestrator body because every method is a pure function of its arguments -
    /// see IGraphInterpreter.cs's own header.
    /// </param>
    /// <param name="logger">
    /// Structured logger used ONLY from <see cref="OnEvent"/> (never from <see cref="RunTask"/>'s
    /// own body) - see <see cref="OnEvent"/>'s own remarks for why that split keeps the
    /// deterministic orchestrator body free of logging side effects while still surfacing a
    /// genuinely unmatched/buffered external event.
    /// </param>
    public WorkflowOrchestration(IGraphInterpreter graphInterpreter, ILogger<WorkflowOrchestration> logger)
    {
        _graphInterpreter = graphInterpreter;
        _logger = logger;
    }

    /// <summary>
    /// Runs one workflow instance to completion (or failure), interpreting its graph generically.
    /// </summary>
    /// <param name="context">The DTF orchestration context used to schedule activities, timers, sub-orchestrations and to wait on external events.</param>
    /// <param name="input">Which promoted workflow version to run and its input payload - the Gateway's own dispatch shape (see <see cref="WorkflowRunInput"/>).</param>
    /// <returns>The run's final outcome.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Schedule LoadGraphActivity to fetch the graph document for input.WorkflowVersionId - an
    ///    activity call, so its result is recorded in orchestration history and replayed (not
    ///    re-fetched) on restart.
    /// 2. Map the returned wire-shaped GraphDocumentDto into a validated Domain WorkflowGraphDocument.
    /// 3. A sub-workflow run (Depth &gt; 0) is refused up front if its graph holds a node outside
    ///    SubWorkflowAllowedNodeTypes (see WorkflowOrchestration.ControlFlow.cs). This is before any
    ///    asset lookup, so a refused child reads nothing.
    /// 4. Walk the graph from its start node with <see cref="WalkAsync"/> (see
    ///    WorkflowOrchestration.ControlFlow.cs): the one loop that executes ordinary nodes as
    ///    activities and the orchestration-level nodes (wait, fork/join, for-each, sub-workflow)
    ///    inline. The top-level walk has no stop nodes, so it only ends when the walk completes.
    /// 5. Report the last node executed and its outcome as the run's final output.
    /// 6. For a top-level run that is RunStatusAware, schedule RecordRunEndActivity last, with the
    ///    final status (and Failed, then rethrow, if the run faulted). The orchestrator does no I/O
    ///    itself; the activity writes execution.RunHistory.
    ///
    /// REPLAY COMPATIBILITY: a graph with none of the new node types and no retry/timeout policy
    /// produces exactly the same sequence of DTF commands as before this refactor (LoadGraph, then
    /// one NodeExecutionActivity per node, in the same order), so an in-flight run started on the
    /// previous build replays cleanly; for that reason the orchestration version stays "1.0". The
    /// new primitives are only ever issued on encountering a new node type. The final-status
    /// command (step 6) is issued only when the run's input says RunStatusAware, so a run in flight
    /// from before it existed keeps its old command sequence.
    /// </remarks>
    public override async Task<WorkflowRunOutput> RunTask(OrchestrationContext context, WorkflowRunInput input)
    {
        var instanceId = context.OrchestrationInstance.InstanceId;
        var cancelSignal = RegisterCancelSignal(instanceId);
        var recordsEnd = input.RunStatusAware && input.Depth == 0;
        var startedUtc = context.CurrentUtcDateTime;
        try
        {
            var output = await RunCoreAsync(context, input, instanceId, cancelSignal).ConfigureAwait(true);
            if (recordsEnd)
            {
                await RecordEndAsync(context, instanceId, FinalStatusOf(output), output, input.TraceParent, input.TraceState, startedUtc).ConfigureAwait(true);
            }

            return output;
        }
        catch (Exception ex) when (recordsEnd && ex is not (NonDeterministicOrchestrationException or OrchestrationFrameworkException))
        {
            // A fault: the engine will mark this instance Failed, so record the same for the run's row.
            // Not for a framework or non-determinism error, where scheduling another command is not safe.
            await RecordEndAsync(context, instanceId, RecordedRunStatus.Failed, output: null, input.TraceParent, input.TraceState, startedUtc).ConfigureAwait(true);
            throw;
        }
        finally
        {
            UnregisterCancelSignal(instanceId, cancelSignal);
        }
    }

    /// <summary>
    /// The final status a run's output stands for. It mirrors what the Gateway reads from the engine
    /// (<c>DurableTaskWorkflowRunDispatcher.MapStatus</c>): a Cancelled output is Cancelled, any other
    /// normal end is Completed (the output's Succeeded flag carries the success or failure of the path), except an output that
    /// names a failed step (FailedNodeId, only ever set for a FailureStopsRun run), which is Failed. Cancelled always wins.
    /// </summary>
    /// <param name="output">The run's output.</param>
    /// <returns>Cancelled or Completed.</returns>
    internal static RecordedRunStatus FinalStatusOf(WorkflowRunOutput output) =>
        output.Cancelled ? RecordedRunStatus.Cancelled
        : output.FailedNodeId is not null ? RecordedRunStatus.Failed
        : RecordedRunStatus.Completed;

    /// <summary>Schedules the activity that writes the run's final status.</summary>
    private static Task<bool> RecordEndAsync(OrchestrationContext context, string instanceId, RecordedRunStatus status, WorkflowRunOutput? output, string? traceParent, string? traceState, DateTime startedUtc) =>
        context.ScheduleTask<bool>(typeof(RecordRunEndActivity), new RunEndRecord(instanceId, status, output, traceParent, traceState, startedUtc));

    /// <summary>The body of <see cref="RunTask"/>; split out only so the cancel signal can be registered and released around it.</summary>
    private async Task<WorkflowRunOutput> RunCoreAsync(OrchestrationContext context, WorkflowRunInput input, string instanceId, Task cancelSignal)
    {
        var loadedGraph = await context.ScheduleTask<LoadedGraphDto>(typeof(LoadGraphActivity), input.WorkflowVersionId).ConfigureAwait(true);
        var graph = GraphDocumentMapper.ToDomain(loadedGraph.Graph);

        if (input.Depth > 0 && graph.Nodes.FirstOrDefault(n => !SubWorkflowAllowedNodeTypes.Contains(n.NodeType)) is { } refusedNode)
        {
                    var refusal = $"A sub-workflow cannot contain a '{refusedNode.NodeType}' node (node '{refusedNode.NodeId}'). Sub-workflows have no run identity of their own yet, so they are limited to data and flow-control nodes.";
            return new WorkflowRunOutput(
                refusedNode.NodeId,
                Succeeded: false,
                OutputSummary: refusal,
                OutputPayloadJson: null,
                FailedNodeId: input.FailureStopsRun ? refusedNode.NodeId : null,
                FailedNodeName: input.FailureStopsRun ? refusedNode.DisplayName : null,
                FailureReason: input.FailureStopsRun ? FailureReasonText(refusal) : null,
                FailureCategory: input.FailureStopsRun ? nameof(Domain.Enums.NodeErrorCategory.Validation) : null);
        }

        // DATA FLOW SETUP: find which node outputs and assets the graph's bindings name. A graph with no
        // bindings yields empty sets, schedules nothing extra and retains nothing - the same DTF
        // commands as before this feature existed (replay compatibility).
        NodeBindings.CollectReferences(graph.Nodes.Select(n => (n.NodeType, n.Properties)), out var referencedNodeIds, out var referencedAssets);

        var run = new RunScope(
            context,
            graph,
            loadedGraph.TenantId,
            loadedGraph.WorkflowId,
            RunId: input.ParentRunId ?? new Guid(context.OrchestrationInstance.InstanceId),
            InputPayloadJson: input.InputPayloadJson,
            Depth: input.Depth)
        {
            ReferencedNodeIds = referencedNodeIds,
            CancelSignal = cancelSignal,
            InstanceId = instanceId,
            CancellationAware = input.CancellationAware,
            TraceParent = input.TraceParent,
            TraceState = input.TraceState,
            FailureStopsRun = input.FailureStopsRun,
            FailureEdgeExclusive = input.FailureEdgeExclusive,
            RecordsRunHost = input.RecordsRunHost && input.Depth == 0,
            RunStartedUtc = context.CurrentUtcDateTime,
        };

        if (referencedAssets.Count > 0)
        {
            try
            {
                var lookup = await context.ScheduleTask<ResolveAssetsResult>(
                    typeof(ResolveAssetsActivity),
                    new ResolveAssetsRequest(loadedGraph.TenantId, loadedGraph.WorkflowId, referencedAssets.OrderBy(a => a, StringComparer.Ordinal).ToList())).ConfigureAwait(true);
                run.Assets = lookup.Assets;
            }
            catch (DurableTask.Core.Exceptions.TaskFailedException ex)
            {
                var lookupFailure = $"Could not look up the assets this workflow binds: {ex.InnerException?.Message ?? ex.Message}";
                var startNode = graph.GetStartNode();
                return new WorkflowRunOutput(
                    graph.StartNodeId,
                    Succeeded: false,
                    OutputSummary: lookupFailure,
                    OutputPayloadJson: null,
                    FailedNodeId: input.FailureStopsRun ? startNode.NodeId : null,
                    FailedNodeName: input.FailureStopsRun ? startNode.DisplayName : null,
                    FailureReason: input.FailureStopsRun ? FailureReasonText(lookupFailure) : null,
                    FailureCategory: input.FailureStopsRun ? nameof(Domain.Enums.NodeErrorCategory.Transient) : null);
            }
        }

        // RUN HOST (build-run-origin): the start record, only for a flagged top-level run, so an older run issues no extra command.
        await RecordRunHostAsync(run, "Start", waitKind: null).ConfigureAwait(true);

        var seed = NodeResult.Succeeded(graph.StartNodeId, outputPayloadJson: null, outputSummary: null);
        var end = await WalkAsync(run, _graphInterpreter.GetFirstStep(graph), seed, previousOutputPayloadJson: null, WalkStops.TopLevel, new IterationBudget()).ConfigureAwait(true);

        var lastResult = end.LastResult;

        // CANCELLED (section 22): a walker stopped on the cancel signal. A sub-workflow just reports it
        // upward (its parent cleans up); the top-level run cleans up here and ends Cancelled. The engine
        // records this as Completed - a cooperative end is a normal return - so the output's Cancelled
        // flag is the explicit signal the Gateway turns into the Cancelled status.
        if (run.Cancelled)
        {
            var cleanupNote = input.Depth == 0 ? await CleanUpCancelledRunAsync(run).ConfigureAwait(true) : null;
            return new WorkflowRunOutput(
                lastResult.NodeId,
                Succeeded: false,
                OutputSummary: cleanupNote ?? "The run was cancelled.",
                OutputPayloadJson: null,
                InlineSteps: run.InlineSteps,
                Cancelled: true,
                CancelReason: RunEndClassifier.CancellationRequested);
        }

        // REJECTION (section 22, C3; kept in RunEndClassifier so the rule is reviewable on its own).
        var finalNodeIsTerminal = graph.Nodes.Any(n => n.NodeId == lastResult.NodeId && n.NodeType == NodeExecutors.TerminalNodeExecutor.NodeType);
        var rejectionReason = RunEndClassifier.ClassifyRejection(run.ApprovalRejected, lastResult.GetRoutingOutcome(), finalNodeIsTerminal);

        // FAILED (build-run-failure-status): only for a FailureStopsRun run, and never when the rejection rule above already
        // made the run Cancelled (Cancelled beats Failed). Only an unhandled step failure makes the run Failed. A terminal node the
        // author configured to end Failed is a deliberate BUSINESS outcome, not a failed run (owner decision 2026-11-28): it falls
        // through to the normal return below, so the run is Completed with Succeeded=false and the terminal's summary as the
        // reason, which is the signal the queue consumer reads to fail the item as a business outcome.
        if (run.FailureStopsRun && rejectionReason is null && end.StoppedOnFailure)
        {
            var failedNode = graph.GetNode(lastResult.NodeId);
            var reason = FailureReasonText(lastResult.ErrorMessage ?? lastResult.OutputSummary);
            return new WorkflowRunOutput(
                lastResult.NodeId,
                Succeeded: false,
                OutputSummary: reason,
                OutputPayloadJson: lastResult.OutputPayloadJson,
                InlineSteps: run.InlineSteps,
                FailedNodeId: failedNode.NodeId,
                FailedNodeName: failedNode.DisplayName,
                FailureReason: reason,
                FailureCategory: lastResult.ErrorCategory?.ToString());
        }

        // A failed node carries its explanation in ErrorMessage (OutputSummary is null for a Failed
        // result), so fall back to it - otherwise a failed run would surface no reason at all.
        return new WorkflowRunOutput(
            lastResult.NodeId,
            lastResult.GetRoutingOutcome() == Domain.Enums.NodeOutcome.Succeeded,
            lastResult.OutputSummary ?? lastResult.ErrorMessage,
            lastResult.OutputPayloadJson,
            run.InlineSteps,
            Cancelled: rejectionReason is not null,
            CancelReason: rejectionReason);
    }

    /// <summary>
    /// Runs the cancelled run's cleanup in the execution plane: closes its pending approval tasks.
    /// </summary>
    /// <param name="run">The cancelled run.</param>
    /// <returns>A note for the run's output when cleanup could not finish; <see langword="null"/> when it did.</returns>
    /// <remarks>
    /// Credentials and sessions need no step here: each node executor opens its session inside its own
    /// activity and closes it (and so revokes its lease) in a finally before the activity returns, and the
    /// cancel check only runs BETWEEN activities - so by the time the run is cancelled no session of this
    /// run is open. What outlives an activity is an approval task, which this closes. The activity is retried
    /// a few times on failure; a cleanup that still fails does not stop the run from ending Cancelled, but it
    /// is stated in the output so the run does not silently claim a clean stop.
    /// </remarks>
    private async Task<string?> CleanUpCancelledRunAsync(RunScope run)
    {
        try
        {
            await run.Context.ScheduleWithRetry<RunCleanupResult>(
                typeof(RunCleanupActivity),
                new RetryOptions(TimeSpan.FromSeconds(2), 3) { BackoffCoefficient = 2.0 },
                new RunCleanupRequest(run.RunId, run.TenantId)).ConfigureAwait(true);
            return null;
        }
        catch (DurableTask.Core.Exceptions.TaskFailedException ex)
        {
            // The output is stored with the run and shown to its readers, so it carries a FIXED message only. The
            // failure detail (which can name internal hosts or contain upstream response text) goes to the log.
            if (!run.Context.IsReplaying)
            {
                _logger.LogWarning(ex, "Cleanup of cancelled run {RunId} failed after retries; its approval tasks may still be pending.", run.RunId);
            }

            return CleanupFailedSummary;
        }
    }

    /// <summary>
    /// Replaces the instance's cancel signal with a fresh, uncompleted one. Called at the start of every
    /// episode of RunTask; see the <c>_cancelSignals</c> field for why.
    /// </summary>
    /// <param name="instanceId">The orchestration instance id.</param>
    /// <returns>The task that completes when the cancel event is delivered.</returns>
    private Task RegisterCancelSignal(string instanceId)
    {
        // Deliberately WITHOUT RunContinuationsAsynchronously: OnEvent runs on the orchestration's own
        // synchronization context, and completing the source inline lets the awaiting RunTask continuation
        // be queued on that same context within the same event-processing step. An asynchronous
        // completion races the engine finishing the episode, and the continuation can then be dropped.
        var source = new TaskCompletionSource<string>();
        lock (_externalEventLock)
        {
            _cancelSignals[instanceId] = source;
        }

        return source.Task;
    }

    /// <summary>Releases the instance's cancel signal when its RunTask finishes (only if it is still the one this episode registered).</summary>
    private void UnregisterCancelSignal(string instanceId, Task signal)
    {
        lock (_externalEventLock)
        {
            if (_cancelSignals.TryGetValue(instanceId, out var current) && ReferenceEquals(current.Task, signal))
            {
                _cancelSignals.Remove(instanceId);
            }
        }
    }

    /// <summary>
    /// Drops a pending wait for an external event that the run no longer needs (it was cancelled while
    /// waiting), so nothing keeps a reference to it and a late event for it is simply buffered and ignored.
    /// </summary>
    private void AbandonExternalWait(OrchestrationContext context, string eventName)
    {
        lock (_externalEventLock)
        {
            _pendingExternalEventWaits.Remove((context.OrchestrationInstance.InstanceId, eventName));
        }
    }

    /// <summary>
    /// Suspends the orchestration until <paramref name="eventName"/> is raised for this instance -
    /// immediately, without suspending at all, if that event already arrived and was buffered by
    /// <see cref="OnEvent"/> before this call was reached (see this file's own header, "REVISION
    /// CYCLE 1 FIX", for the race this closes).
    /// </summary>
    /// <param name="context">The DTF orchestration context - used only for <c>OrchestrationInstance.InstanceId</c>, to scope this wait to this run.</param>
    /// <param name="eventName">The external event name to wait for (e.g. <see cref="ApprovalResolvedEventName"/>).</param>
    /// <returns>The raised event's string payload.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Check <see cref="_bufferedExternalEvents"/> first, under the same lock OnEvent uses: if
    ///    the event already arrived (e.g. a fast real-world caller raised it before RunTask's
    ///    replay even reached this line), consume and return it immediately - no suspension, no TCS
    ///    ever created for this occurrence.
    /// 2. Otherwise, register a fresh TaskCompletionSource in <see cref="_pendingExternalEventWaits"/>
    ///    keyed by (InstanceId, eventName) - OnEvent completes it when a matching event arrives.
    /// 3. Await the TCS's Task directly (not context.ScheduleTask) - this is a pure in-memory
    ///    suspension point on the orchestration's own synchronization context, not an activity.
    /// 4. Remove the entry from <see cref="_pendingExternalEventWaits"/> once resolved, so a later,
    ///    unrelated event of the same name (e.g. a second human-approval node later in the same
    ///    run) starts a fresh wait rather than ever observing a stale TCS.
    /// VISIBILITY: internal, not private (via this project's own InternalsVisibleTo grant to
    /// AgentPlatform.AgentRunner.Tests), solely so WorkflowOrchestrationExternalEventTests.cs can
    /// drive the exact event-arrives-before-wait-is-registered race deterministically and
    /// synchronously - forcing that precise interleaving through a real, multi-process DTF host
    /// (as WorkflowReplayTests.cs does for the rest of this chunk) would be inherently flaky, since
    /// it depends on timing DTF itself does not expose a hook to control. This does not change
    /// RunTask's own behavior or signature - RunTask still only ever calls this through its normal
    /// internal call path.
    /// </remarks>
    internal Task<string> WaitForExternalEventAsync(OrchestrationContext context, string eventName)
    {
        var key = (context.OrchestrationInstance.InstanceId, eventName);

        lock (_externalEventLock)
        {
            if (_bufferedExternalEvents.TryGetValue(key, out var bufferedPayload))
            {
                _bufferedExternalEvents.Remove(key);
                return Task.FromResult(bufferedPayload);
            }

            var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            _pendingExternalEventWaits[key] = tcs;
            return AwaitAndClearAsync(key, tcs);
        }

        async Task<string> AwaitAndClearAsync((string InstanceId, string EventName) waitKey, TaskCompletionSource<string> tcs)
        {
            var payload = await tcs.Task.ConfigureAwait(true);
            lock (_externalEventLock)
            {
                _pendingExternalEventWaits.Remove(waitKey);
            }

            return payload;
        }
    }

    /// <summary>
    /// The classic Durable Task Framework hook invoked when an external event is raised for this
    /// orchestration instance (via <c>TaskHubClient.RaiseEventAsync</c> - see
    /// <c>DurableTaskWorkflowEventPublisher</c>). Replayed in original history order, on the same
    /// synchronization context <see cref="RunTask"/> itself runs on - see this file's own header,
    /// "REVISION CYCLE 1 FIX", for why this can ALSO fire live, before <see cref="RunTask"/> has
    /// reached the corresponding <see cref="WaitForExternalEventAsync"/> call, and why that is the
    /// exact case this method's buffering exists to handle.
    /// </summary>
    /// <param name="context">The DTF orchestration context.</param>
    /// <param name="name">The raised event's name.</param>
    /// <param name="input">The raised event's string payload.</param>
    /// <remarks>
    /// LOGGING HERE, NOT IN RunTask's BODY: this method is a DTF-invoked callback, not part of
    /// RunTask's own deterministic async method body - it never calls context.ScheduleTask or
    /// awaits anything non-deterministic, and it makes no decision RunTask's own replay depends on
    /// beyond completing/buffering a value either path already has to produce identically on
    /// replay. A log line emitted here is a side observation of that fact, never an input to it, so
    /// logging here cannot corrupt replay the way a logger call inside RunTask's own body could if
    /// it ever influenced control flow. This is the one place this chunk's own Do-not list
    /// ("zero direct I/O or non-determinism in the orchestrator function body") does not forbid a
    /// logger: the Do-not list targets RunTask's own body, not this callback.
    /// </remarks>
    public override void OnEvent(OrchestrationContext context, string name, string input)
    {
        var key = (context.OrchestrationInstance.InstanceId, name);

        lock (_externalEventLock)
        {
            // The cancel event is not an approval-style wait: it only completes the instance's cancel
            // signal (a repeat is ignored), and is never buffered or logged as an unmatched event.
            if (string.Equals(name, RunCancelRequestedEventName, StringComparison.Ordinal))
            {
                var found = _cancelSignals.TryGetValue(key.InstanceId, out var cancelSource);
                if (found)
                {
                    cancelSource!.TrySetResult(input);
                }

                _logger.LogInformation("OnEvent: RunCancelRequested for run {InstanceId}; signal registered for this episode: {Found}.", key.InstanceId, found);
                return;
            }

            if (_pendingExternalEventWaits.TryGetValue(key, out var tcs))
            {
                _pendingExternalEventWaits.Remove(key);
                tcs.TrySetResult(input);
                return;
            }

            // Nothing is currently awaiting this event for this run - either a genuinely unmatched/
            // stale event, or (the race this fix exists to close) the real resolution arrived before
            // RunTask's replay reached its WaitForExternalEventAsync call for it. Buffer it either
            // way, so a later-arriving wait for the SAME (InstanceId, eventName) key picks it up
            // immediately instead of losing it - see WaitForExternalEventAsync's own remarks.
            _bufferedExternalEvents[key] = input;
        }

        _logger.LogWarning(
            "OnEvent: no orchestration wait was registered yet for event {EventName} on run {InstanceId}; buffering its payload for the next WaitForExternalEventAsync call on this run (if any ever occurs).",
            name, context.OrchestrationInstance.InstanceId);
    }
}
