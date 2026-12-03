// File: WorkflowOrchestration.ControlFlow.cs
// The graph-walking loop and the orchestration-level node types (wait.timer, parallel.fork /
// parallel.join, loop.foreach, workflow.call) plus the per-node retry/timeout policy. Split out of
// WorkflowOrchestration.cs (a partial class) purely for size; the determinism rules in that file's
// header apply here verbatim - no I/O, no wall clock, no Task.Delay/Thread.Sleep, no logger in
// anything RunTask awaits. Time only ever comes from context.CurrentUtcDateTime and
// context.CreateTimer (durable timers), concurrency only from Task.WhenAll/WhenAny over DTF tasks.
//
// WHY THESE ARE NOT INodeExecutors: an INodeExecutor runs inside an activity, where there is no
// OrchestrationContext - so it cannot create a durable timer, fan out, or start a sub-orchestration.
// They therefore live here, keyed by ControlNodeTypes. Everything else still goes through the
// generic NodeExecutionActivity -> INodeExecutorRegistry path, untouched.
//
// ============================== SEMANTICS (the contract Studio authors against) ==============================
//
// WAIT (wait.timer): Duration + Unit -> one durable timer. Output = the previous node's output,
//   passed through unchanged (a wait is transparent to data flow).
//
// FORK / JOIN (parallel.fork / parallel.join):
//   * A fork's BRANCHES are its outgoing edges whose condition is Always or OnSuccess; an OnFailure
//     edge is NOT a branch, it is the fork-level failure route (see below). 2..MaxForkBranches
//     branches are required.
//   * Every branch is walked concurrently (Task.WhenAll) from the fork's previous output, until it
//     arrives at a parallel.join node. A branch stops BEFORE executing the join.
//   * The join is a barrier: execution continues past it only once ALL branches have arrived at
//     the SAME join. Its output is {"branches":[{"nodeId":"<last node of branch>","output":<json|null>}...]}
//     in fork-edge order, and its outgoing edges are then followed normally.
//   * A BRANCH FAILS when it ends (no eligible edge) with a failed last node, ends at a terminal
//     without reaching the join while a sibling did, or runs into a different join / an enclosing
//     for-each. A failure handled inside the branch (an OnFailure edge that carries on to the join)
//     is NOT a branch failure.
//   * FAILURE POLICY - wait-all, then fail: DTF activities cannot be cancelled, so siblings of a
//     failed branch are always allowed to finish. After all branches settle, if any failed the
//     FORK fails as a whole: the run follows the fork's OnFailure edge if it has one, otherwise the
//     run ends Failed with a message naming every failed branch. The join is not executed.
//   * A fork with NO join is allowed: every branch then runs to its own terminal; the run ends
//     Succeeded only if all branches ended Succeeded.
//   * LIMITATION: approval.human inside parallel branches is not supported (two concurrent waits on
//     the single "ApprovalResolved" event name of the same run are indistinguishable); the second
//     such node fails fast instead of hanging. See ExecutePlainNodeAsync.
//
// FOR-EACH (loop.foreach): iterates a body over a JSON array.
//   * Source = previous | input (the previous node's output, or the run's input payload); Path = a
//     dotted path to the array (see CollectionPathReader). MaxItems (default 50, hard ceiling 500):
//     a larger collection FAILS the node - it is never silently truncated.
//   * EDGES: the OnSuccess edge is the BODY entry; the body loops back to the for-each node (a
//     normal edge), which ends that iteration. The Always edge is what runs AFTER the loop; an
//     OnFailure edge handles a failed loop.
//   * Items run sequentially. Each iteration's first node receives
//     {"item":..,"index":i,"count":n} (+ the item's own top-level properties when it is an object).
//   * An iteration fails if its body ends in a failed node with no handler; the loop then stops
//     (fail-fast) and the for-each node fails. Output = {"count":n,"items":[<each iteration's last output>...]}.
//   * Each iteration has its own MaxGraphIterations budget, so a 50-item loop is not cut off by the
//     run-wide ceiling; total work is bounded by MaxItems * MaxGraphIterations.
//
// SUB-WORKFLOW (workflow.call): TargetWorkflowId -> ResolveSubWorkflowActivity -> promoted version ->
//   CreateSubOrchestrationInstance(WorkflowOrchestration itself). Input = the previous node's output
//   (falling back to the run input). A child has no execution.RunHistory row, so it would act under
//   the PARENT's RunId: the parent's credential scopes would authorize it, audit could not tell them
//   apart, and a child's LLM node could share a transcript with the parent's. Until children get
//   their own run identity, a child may only hold SubWorkflowAllowedNodeTypes, which never reach
//   the Credential Broker or an LLM. Deliberately an allow-list, so a node type added later is
//   refused until someone decides otherwise. workflow.call is not on it, so calls don't nest.
//   Guards: a workflow may not call itself, the target must be promoted in the same tenant AND
//   project (see ISubWorkflowVersionResolver), and a run has a limit on calls (MaxWorkflowCallsPerRun).
//   Child failure = node failure (route with OnFailure); output = the child's output.
//
// RUN-WIDE BUDGET: per-level limits multiply (fork branches x for-each items x calls), so each
//   orchestration has a total node limit: MaxNodesPerRun at the top level, MaxNodesPerSubWorkflow in a
//   child. Children count separately, so the most one started run can execute is
//   MaxNodesPerRun + MaxWorkflowCallsPerRun x MaxNodesPerSubWorkflow. Over its limit, each further node
//   fails at once, so failure routes still run and the walk ends. Counters are orchestrator state, so
//   replay reproduces them.
//
// RETRY / TIMEOUT: honoured for every ordinary action node (toolkit.http, harness.turn, notify.webhook, ...; not decision/terminal/approval). Retries use a
//   durable timer with exponential backoff (BackoffSeconds * 2^(n-1), capped); a Validation-category
//   failure is never retried (it cannot succeed on a second try). TimeoutSeconds is per attempt: a
//   durable timer races the activity; losing the race fails the attempt as Transient. The underlying
//   activity cannot be cancelled and may still finish its side effect - use idempotent targets.
//   DTF also will not mark an instance Completed while an activity it scheduled is still open, so
//   after a timeout the run CONTINUES immediately (the OnFailure route executes at once) but its
//   terminal status is only reported once the abandoned activity actually returns.
//   This is implemented as an explicit loop rather than DTF's ScheduleWithRetry because executors
//   report failure as a NodeResult, not an exception, and the retry decision needs the result's
//   ErrorCategory.

using System.Text;
using System.Text.Json;
using AgentPlatform.AgentRunner.Application.Bindings;
using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentRunner.Application.Models;
using AgentPlatform.AgentRunner.Application.Services;
using AgentPlatform.AgentRunner.Domain.Entities;
using AgentPlatform.AgentRunner.Domain.Enums;
using AgentPlatform.AgentRunner.Infrastructure.NodeExecutors;
using AgentPlatform.AgentRunner.Infrastructure.Options;
using DurableTask.Core;
using DurableTask.Core.Exceptions;

namespace AgentPlatform.AgentRunner.Infrastructure.Orchestration;

public sealed partial class WorkflowOrchestration
{
    /// <summary>Deepest allowed chain of workflow.call nodes (top-level run = depth 0). Const for the same replay-safety reason as <see cref="MaxGraphIterations"/>.</summary>
    public const int MaxSubWorkflowDepth = 5;

    /// <summary>Most branches one fork may fan out to.</summary>
    public const int MaxForkBranches = 20;

    /// <summary>Most inline steps one run reports. A for-each around a transform could otherwise grow the recorded output by thousands of rows.</summary>
    public const int MaxInlineSteps = 200;

    /// <summary>Most nodes a top-level run may execute itself, across every branch, iteration and loop-back.</summary>
    public const int MaxNodesPerRun = 10_000;

    /// <summary>Most nodes one sub-workflow may execute. Lower than a run's, because a run may start many of them.</summary>
    public const int MaxNodesPerSubWorkflow = 1_000;

    /// <summary>Most sub-workflows one run may start. Each is a separate orchestration on the shared worker.</summary>
    public const int MaxWorkflowCallsPerRun = 100;

    /// <summary>The only node types a sub-workflow may hold; see this file's header (SUB-WORKFLOW).</summary>
    private static readonly HashSet<string> SubWorkflowAllowedNodeTypes = new(StringComparer.Ordinal)
    {
        DecisionNodeExecutor.NodeType,
        TerminalNodeExecutor.NodeType,
        ControlNodeTypes.Transform,
        ControlNodeTypes.Wait,
        ControlNodeTypes.Fork,
        ControlNodeTypes.Join,
        ControlNodeTypes.ForEach
    };

    /// <summary>
    /// Node types that never take a retry/timeout policy: a decision is a pure local evaluation, a
    /// terminal ends the run, and approval.human suspends on an external event (its own SLA window
    /// is its timeout). Every other ordinary node is an "action" and honours the policy keys.
    /// </summary>
    private static readonly HashSet<string> NoPolicyNodeTypes = new(StringComparer.Ordinal)
    {
        DecisionNodeExecutor.NodeType,
        TerminalNodeExecutor.NodeType,
        HumanApprovalNodeExecutor.NodeType,
        // build-send-email-step: a send is NEVER retried by the platform (no duplicate emails); the node offers no retry keys and ignores them if a hand-edited graph carries them.
        EmailSendNodeExecutor.NodeType,
        // build-router-step (17.1a): a Router is never retried by the platform; when the agent cannot decide it takes its fallback line, and its own TimeoutSeconds is applied inside the activity.
        AgentRouterNodeExecutor.NodeType,
    };

    /// <summary>Everything about one run that every walker (main walk, fork branches, loop bodies) shares.</summary>
    private sealed record RunScope(
        OrchestrationContext Context,
        WorkflowGraphDocument Graph,
        Guid TenantId,
        Guid? WorkflowId,
        Guid RunId,
        string InputPayloadJson,
        int Depth)
    {
        /// <summary>Per-node visit counters, shared across the whole run so NodeVisitCount keeps increasing across loop iterations and branches.</summary>
        public Dictionary<string, int> VisitCounts { get; } = new();

        /// <summary>
        /// Completes when the RunCancelRequested event reaches this instance. Created per episode at the
        /// start of RunTask and completed by OnEvent in history order, so a replay reaches the same
        /// decision at the same point (see WorkflowOrchestration.RegisterCancelSignal).
        /// </summary>
        public Task CancelSignal { get; init; } = new TaskCompletionSource<string>().Task;

        /// <summary>True once the cancel event has been delivered to this instance.</summary>
        public bool IsCancelRequested => CancelSignal.IsCompleted;

        /// <summary>This orchestration instance's id; the root of the explicit ids given to its sub-workflow children.</summary>
        public string InstanceId { get; init; } = string.Empty;

        /// <summary>The W3C traceparent copied from the run input; handed to activities only (never read as ambient state here).</summary>
        public string? TraceParent { get; init; }

        /// <summary>The W3C tracestate copied from the run input.</summary>
        public string? TraceState { get; init; }

        /// <summary>The orchestration clock's time when this episode of the run began (deterministic on replay); the run span's start.</summary>
        public DateTime RunStartedUtc { get; init; }

        /// <summary>True when this run was started by a build that supports cancel propagation (see WorkflowRunInput.CancellationAware).</summary>
        public bool CancellationAware { get; init; }

        /// <summary>
        /// True when this run stops on an unhandled step failure (see WorkflowRunInput.FailureStopsRun). False keeps the
        /// pre-build-run-failure-status walk exactly, so a run already in flight replays unchanged.
        /// </summary>
        public bool FailureStopsRun { get; init; }

        /// <summary>
        /// True when a genuine failure with an OnFailure edge follows only that edge (see WorkflowRunInput.FailureEdgeExclusive).
        /// False keeps first-eligible-edge-in-declaration-order, so a run already in flight replays unchanged.
        /// </summary>
        public bool FailureEdgeExclusive { get; init; }

        /// <summary>True for a flagged top-level run that records where it executes (see WorkflowRunInput.RecordsRunHost).</summary>
        public bool RecordsRunHost { get; init; }

        /// <summary>The last sequence given to a run-host record; advanced synchronously, in call order, so replay assigns the same numbers.</summary>
        public int HostSequence { get; set; }

        /// <summary>Set when a walker stopped because of the cancel signal; the top level then cleans up and ends the run Cancelled.</summary>
        public bool Cancelled { get; set; }

        /// <summary>Set when an approval node of this run resumed with a Rejected decision (see RunEndClassifier).</summary>
        public bool ApprovalRejected { get; set; }

        /// <summary>Counter for deterministic sub-workflow instance ids. Advanced synchronously, in call order.</summary>
        public int SubWorkflowSequence { get; set; }

        /// <summary>External-event names currently being awaited by some walker of this run - used to refuse a second concurrent wait on the same name.</summary>
        public HashSet<string> ActiveExternalWaits { get; } = new();

        /// <summary>
        /// Node ids some bindable property references (computed once from the graph). Only these
        /// outputs are retained, which bounds state: a graph with no bindings retains nothing.
        /// </summary>
        public IReadOnlySet<string> ReferencedNodeIds { get; init; } = new HashSet<string>(StringComparer.Ordinal);

        /// <summary>
        /// Retained outputs by node id, last write wins (so a node re-run in a loop exposes its most
        /// recent output). SHARED by fork branches: DTF runs the orchestration on one logical thread, so
        /// there is no race, and a branch can read anything already finished before the fork. Reading a
        /// sibling branch's node is the author's mistake; the Studio validator rejects it (reachability).
        /// </summary>
        public Dictionary<string, RetainedOutput> NodeOutputs { get; } = new(StringComparer.Ordinal);

        /// <summary>Assets looked up once at run start (see ResolveAssetsActivity); empty when the graph binds none.</summary>
        public IReadOnlyDictionary<string, AssetBindingValue> Assets { get; set; } = new Dictionary<string, AssetBindingValue>();

        /// <summary>Steps with no activity record, reported in the run's output (see <see cref="WorkflowRunOutput"/>). In-memory only, so collecting them issues no DTF command and cannot disturb replay.</summary>
        public List<InlineNodeStep> InlineSteps { get; } = new();

        /// <summary>Nodes executed so far by every walker of this run, counted against <see cref="MaxNodesPerRun"/>.</summary>
        public int NodesExecuted { get; set; }

        /// <summary>Sub-workflows started so far by this run, counted against <see cref="MaxWorkflowCallsPerRun"/>.</summary>
        public int WorkflowCallsStarted { get; set; }

        /// <summary>The binding scope for a node executing under <paramref name="loop"/>.</summary>
        public BindingScope ScopeFor(LoopFrame? loop) => new(InputPayloadJson, NodeOutputs, Assets, loop);
    }

    /// <summary>A mutable node-execution counter feeding the interpreter's run-away ceiling. One per walk (top level / each loop iteration); fork branches share their parent's.</summary>
    private sealed class IterationBudget
    {
        public int Count;
    }

    /// <summary>Where a walker must stop BEFORE executing a node, so its caller can take over.</summary>
    private sealed record WalkStops(bool StopAtJoin, IReadOnlySet<string> LoopNodeIds, LoopFrame? Loop = null)
    {
        public static WalkStops TopLevel { get; } = new(false, new HashSet<string>());

        /// <summary>True if a walker must hand this node back to its caller: a join ends a fork branch, and a for-each node ends one iteration of its body.</summary>
        public bool IsStop(GraphNode node) =>
            (StopAtJoin && node.NodeType == ControlNodeTypes.Join) || LoopNodeIds.Contains(node.NodeId);
    }

    /// <summary>
    /// How a walk ended: stopped before a stop node (Reached) or ran out of eligible edges. StoppedOnFailure is set (only for a
    /// FailureStopsRun run) when the walk ended because its last node failed with nothing to handle the failure.
    /// </summary>
    private sealed record WalkEnd(string? ReachedNodeId, NodeResult LastResult, string? LastOutputPayloadJson, bool StoppedOnFailure = false)
    {
        public bool Reached => ReachedNodeId is not null;
    }

    /// <summary>A handled node's result plus, when the node chose its own continuation, where to go next.</summary>
    private sealed record NodeStepResult(NodeResult Result, GraphWalkStep? ExplicitNext = null);

    /// <summary>
    /// Walks the graph from <paramref name="step"/> until it completes or reaches a stop node.
    /// </summary>
    /// <param name="run">Shared run state.</param>
    /// <param name="step">The first step to execute.</param>
    /// <param name="seed">The result reported if the walk ends before executing anything.</param>
    /// <param name="previousOutputPayloadJson">The "previous output" the first node receives.</param>
    /// <param name="stops">Nodes to stop before.</param>
    /// <param name="budget">Execution counter for the run-away ceiling.</param>
    /// <remarks>
    /// Steps (per node):
    /// 1. If the node is a stop node, return Reached without executing it.
    /// 2. Count it against the budget and bump its visit counter.
    /// 3. Execute it - inline for orchestration-level node types, otherwise as an activity.
    /// 4. Choose the next step: the node's own continuation if it supplied one, else the
    ///    interpreter's normal first-eligible-edge routing.
    /// </remarks>
    private async Task<WalkEnd> WalkAsync(
        RunScope run,
        GraphWalkStep step,
        NodeResult seed,
        string? previousOutputPayloadJson,
        WalkStops stops,
        IterationBudget budget)
    {
        var lastResult = seed;

        while (!step.IsComplete)
        {
            // COOPERATIVE CANCEL (section 22): checked before every node. An activity already in flight
            // is never interrupted (DTF cannot cancel one); this is the next boundary after it ends.
            // The check reads state OnEvent set in history order, so it adds no DTF command and a
            // replay decides identically.
            if (run.IsCancelRequested)
            {
                run.Cancelled = true;
                return new WalkEnd(null, lastResult, previousOutputPayloadJson);
            }

            var node = step.NextNode!;

            if (stops.IsStop(node))
            {
                return new WalkEnd(node.NodeId, lastResult, previousOutputPayloadJson);
            }

            budget.Count++;
            run.VisitCounts[node.NodeId] = run.VisitCounts.TryGetValue(node.NodeId, out var priorVisits) ? priorVisits + 1 : 1;
            var startedAt = run.Context.CurrentUtcDateTime;

            var nodeLimit = run.Depth > 0 ? MaxNodesPerSubWorkflow : MaxNodesPerRun;
            var handled = ++run.NodesExecuted > nodeLimit
                ? new NodeStepResult(NodeResult.Failed(node.NodeId, NodeErrorCategory.Validation, $"This run reached the node limit of {nodeLimit} executions, so node '{node.NodeId}' did not run."))
                : node.NodeType switch
            {
                ControlNodeTypes.Wait => await ExecuteWaitAsync(run, node, previousOutputPayloadJson).ConfigureAwait(true),
                ControlNodeTypes.Fork => await ExecuteForkAsync(run, node, previousOutputPayloadJson, stops, budget).ConfigureAwait(true),
                ControlNodeTypes.Join => new NodeStepResult(NodeResult.Failed(node.NodeId, NodeErrorCategory.Validation, $"Join node '{node.NodeId}' was reached without a fork that owns it.")),
                ControlNodeTypes.ForEach => await ExecuteForEachAsync(run, node, previousOutputPayloadJson, stops, budget).ConfigureAwait(true),
                ControlNodeTypes.SubWorkflow => await ExecuteSubWorkflowAsync(run, node, previousOutputPayloadJson).ConfigureAwait(true),
                ControlNodeTypes.Transform => ExecuteTransform(run, node, previousOutputPayloadJson, stops.Loop),
                AgentRouterNodeExecutor.NodeType => await ExecuteRouterAsync(run, node, previousOutputPayloadJson, stops.Loop).ConfigureAwait(true),
                _ => new NodeStepResult(await ExecutePlainNodeAsync(run, node, previousOutputPayloadJson, stops.Loop).ConfigureAwait(true))
            };

            var result = handled.Result;
            RetainOutput(run, result);
            if (node.NodeType is ControlNodeTypes.Wait or ControlNodeTypes.Fork or ControlNodeTypes.Join or ControlNodeTypes.ForEach or ControlNodeTypes.SubWorkflow or ControlNodeTypes.Transform)
            {
                RecordInlineStep(run, node, result, startedAt);
            }

            lastResult = result;
            previousOutputPayloadJson = result.OutputPayloadJson;

            // UNHANDLED FAILURE (build-run-failure-status): only for a run started with FailureStopsRun, so a run in
            // flight from before keeps its old routing. The walk ends here, before asking the interpreter anything, so
            // no later step runs. The caller (the top level, or a fork/loop that then judges its own node) decides what it means.
            if (run.FailureStopsRun && IsGenuineFailure(result) && run.IsCancelRequested && !run.Cancelled)
            {
                // A cancel that arrived while this step ran wins over its failure, even when no later node would
                // reach the cancel check above (a last step). Same history-ordered state, so replay decides identically.
                run.Cancelled = true;
                return new WalkEnd(null, lastResult, previousOutputPayloadJson);
            }

            if (run.FailureStopsRun && StopsWalkOnFailure(run, node, result, handled))
            {
                return new WalkEnd(null, lastResult, previousOutputPayloadJson, StoppedOnFailure: true);
            }

            step = handled.ExplicitNext
                ?? NextAfterNode(run, result, budget.Count);
        }

        return new WalkEnd(null, lastResult, previousOutputPayloadJson);
    }

    /// <summary>
    /// Picks the node after a finished one by the graph's edge rules.
    /// </summary>
    /// <param name="run">Shared run state.</param>
    /// <param name="result">The finished node's result.</param>
    /// <param name="iterationCount">Nodes executed so far in this walk.</param>
    /// <returns>The next step, or a completed step.</returns>
    /// <remarks>
    /// Steps:
    /// 1. For a run started with FailureEdgeExclusive, when the node genuinely failed and has an OnFailure edge, skip every Always
    ///    edge so the failure takes only its OnFailure edge, whatever the declaration order (Always means "after success or a
    ///    handled failure with no failure edge").
    /// 2. Otherwise (a success, a decision's "no", no OnFailure edge, or an older run) use the plain first-eligible-edge rule, so
    ///    ContinueOnFailure with only an Always edge still continues and history of older runs replays identically.
    /// </remarks>
    private GraphWalkStep NextAfterNode(RunScope run, NodeResult result, int iterationCount)
    {
        var outcome = result.GetRoutingOutcome();
        if (run.FailureEdgeExclusive && IsGenuineFailure(result)
            && run.Graph.GetOutgoingEdges(result.NodeId).Any(e => e.ConditionType == EdgeConditionType.OnFailure))
        {
            var skipped = run.Graph.GetOutgoingEdges(result.NodeId)
                .Where(e => e.ConditionType == EdgeConditionType.Always)
                .Select(e => e.EdgeId)
                .ToHashSet();
            return _graphInterpreter.GetNextStepExcludingEdges(run.Graph, result.NodeId, outcome, iterationCount, MaxGraphIterations, skipped);
        }

        return _graphInterpreter.GetNextStep(run.Graph, result.NodeId, outcome, iterationCount, MaxGraphIterations);
    }

    /// <summary>The node property that turns a step failure into a handled one (offered on action-type steps only; see NodeTypeDescriptorCatalog).</summary>
    public const string ContinueOnFailureKey = "ContinueOnFailure";

    /// <summary>Longest failure reason carried on a run's output and recorded in execution.RunOutputs.</summary>
    public const int MaxFailureReasonLength = 500;

    /// <summary>
    /// Whether a node's result is a real failure rather than a routing answer. A decision's "no" and a terminal configured to
    /// end Failed both route as the Failed outcome but carry no error category; a genuine failure always has one.
    /// </summary>
    /// <param name="result">The node's result.</param>
    /// <returns>True for Status Failed with an error category.</returns>
    internal static bool IsGenuineFailure(NodeResult result) =>
        result.Status == NodeExecutionStatus.Failed && result.ErrorCategory is not null;

    /// <summary>
    /// Decides whether a failed step ends the walk (an unhandled failure).
    /// </summary>
    /// <param name="run">Shared run state.</param>
    /// <param name="node">The node that just ran.</param>
    /// <param name="result">Its result.</param>
    /// <param name="handled">The node's result plus the continuation it chose, if any.</param>
    /// <returns>True when the failure is real, the run is not being cancelled and nothing handles it.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Not a genuine failure (a success, a decision's "no", a terminal's Failed outcome) or a run being cancelled
    ///    (already cancelled, or a cancel signal received, even while this node's activity was in flight): not stopped.
    /// 2. A fork, for-each or other node that chose its own continuation already applied "OnFailure edges only" (FailureRoute):
    ///    handled exactly when that continuation is not Complete.
    /// 3. Every other node is handled when it has an OnFailure edge, or when it has ContinueOnFailure on. With neither it is
    ///    unhandled, and an Always edge is never followed past it (it means "after success or a handled failure").
    /// Edge precedence is unchanged: a node with both an OnFailure and an Always edge still takes the first eligible edge in declaration order.
    /// </remarks>
    private static bool StopsWalkOnFailure(RunScope run, GraphNode node, NodeResult result, NodeStepResult handled)
    {
        // A requested cancel wins over a failure that landed after it (read from history-ordered state, so replay-safe).
        if (!IsGenuineFailure(result) || run.Cancelled || run.IsCancelRequested)
        {
            return false;
        }

        if (handled.ExplicitNext is { } explicitNext)
        {
            return explicitNext.IsComplete;
        }

        if (run.Graph.GetOutgoingEdges(node.NodeId).Any(e => e.ConditionType == EdgeConditionType.OnFailure))
        {
            return false;
        }

        return !(node.Properties.TryGetValue(ContinueOnFailureKey, out var flag) && string.Equals(flag?.Trim(), "true", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Shapes a failure message for the run's output: the first line only (never a stack trace), capped, and a fixed text when there is none.
    /// </summary>
    /// <param name="raw">The step's own message.</param>
    /// <returns>The text stored with the run.</returns>
    internal static string FailureReasonText(string? raw)
    {
        var line = string.IsNullOrWhiteSpace(raw) ? null : raw.Split('\n', 2)[0].Trim();
        if (string.IsNullOrEmpty(line))
        {
            return "The step failed; no detail was recorded.";
        }

        return line.Length > MaxFailureReasonLength ? line[..MaxFailureReasonLength] + "..." : line;
    }

    /// <summary>Records a step that leaves no activity in engine history, so its result and failure reason stay visible.</summary>
    private static void RecordInlineStep(RunScope run, GraphNode node, NodeResult result, DateTime startedAt)
    {
        if (run.InlineSteps.Count >= MaxInlineSteps)
        {
            return;
        }

        var succeeded = result.GetRoutingOutcome() == NodeOutcome.Succeeded;
        run.InlineSteps.Add(new InlineNodeStep(
            node.NodeId,
            node.NodeType,
            run.VisitCounts[node.NodeId],
            succeeded,
            startedAt,
            run.Context.CurrentUtcDateTime,
            result.OutputSummary,
            succeeded ? null : result.ErrorCategory?.ToString(),
            result.ErrorMessage));
    }

    /// <summary>Fails a plain node before its activity is scheduled, keeping the reason visible (see <see cref="RecordInlineStep"/>).</summary>
    private static NodeResult FailWithoutActivity(RunScope run, GraphNode node, string message)
    {
        var failed = NodeResult.Failed(node.NodeId, NodeErrorCategory.Validation, message);
        RecordInlineStep(run, node, failed, run.Context.CurrentUtcDateTime);
        return failed;
    }

    // ------------------------------------------------------------------ router (build-router-step, 17.1a)

    /// <summary>
    /// Runs a Router step: the decision is made by its activity, then the outgoing line is chosen from the RECORDED result.
    /// </summary>
    /// <param name="run">Shared run state.</param>
    /// <param name="node">The agent.router node.</param>
    /// <param name="previousOutputPayloadJson">The previous node's output (the Router's default item).</param>
    /// <param name="loop">The loop frame the node runs under, or null.</param>
    /// <returns>The activity's result and, when it succeeded, the step along the chosen line's edge.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Run the node as an ordinary activity (ExecutePlainNodeAsync): the model is called only inside that activity, and DTF records its result in history, so on replay the
    ///    recorded result is returned and the model is never called again. This adds no new orchestration command type and changes nothing for graphs without a Router,
    ///    so every existing history replays unchanged (the orchestration version stays 1.0).
    /// 2. A failed result (the step could not be run at all) takes no line: the normal failure routing applies.
    /// 3. Otherwise read the recorded "line" from the result's output and find the drawn line with that name in the node's own Lines property (pure functions of recorded data and
    ///    the immutable graph; no clock, no randomness, no I/O). The line names the outgoing edge it is drawn on; the next step is that edge's target.
    /// 4. A recorded line that matches no drawn line or edge cannot happen for a published graph; it fails the step Validation rather than guessing a route.
    /// </remarks>
    private async Task<NodeStepResult> ExecuteRouterAsync(RunScope run, GraphNode node, string? previousOutputPayloadJson, LoopFrame? loop)
    {
        var result = await ExecutePlainNodeAsync(run, node, previousOutputPayloadJson, loop).ConfigureAwait(true);
        if (result.Status != NodeExecutionStatus.Succeeded)
        {
            return new NodeStepResult(result);
        }

        string? lineName = null;
        try
        {
            using var output = System.Text.Json.JsonDocument.Parse(result.OutputPayloadJson ?? "{}");
            if (output.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object
                && output.RootElement.TryGetProperty("line", out var lineElement) && lineElement.ValueKind == System.Text.Json.JsonValueKind.String)
            {
                lineName = lineElement.GetString();
            }
        }
        catch (System.Text.Json.JsonException)
        {
            // handled below: no readable line is a Validation failure
        }

        var line = AgentPlatform.AgentContracts.RouterContract.Parse(node.Properties).Find(lineName);
        var edge = line is null ? null : run.Graph.GetOutgoingEdges(node.NodeId).FirstOrDefault(e => string.Equals(e.EdgeId, line.EdgeId, StringComparison.Ordinal));
        if (edge is null)
        {
            return new NodeStepResult(NodeResult.Failed(node.NodeId, NodeErrorCategory.Validation, $"Router '{node.NodeId}' recorded a line that is not drawn on it, so no route was taken."));
        }

        return new NodeStepResult(result, GraphWalkStep.ForNode(run.Graph.GetNode(edge.ToNodeId)));
    }

    // ------------------------------------------------------------------ plain nodes (+ retry/timeout)

    /// <summary>Builds what a node activity receives. Everything in it is recorded in engine history, so it must hold only final values and be identical on replay.</summary>
    private NodeContext BuildNodeContext(RunScope run, GraphNode node, string? previousOutputPayloadJson, IReadOnlyDictionary<string, string>? properties = null) => new(
        RunId: run.RunId,
        TenantId: run.TenantId,
        NodeId: node.NodeId,
        NodeType: node.NodeType,
        Properties: properties ?? node.Properties,
        NodeVisitCount: run.VisitCounts[node.NodeId],
        PreviousOutputPayloadJson: previousOutputPayloadJson,
        ExternalEventPayloadJson: null,
        TraceParent: run.TraceParent,
        TraceState: run.TraceState,
        RunStartedUtc: run.RunStartedUtc);

    // ------------------------------------------------------------------ data flow (bindings)
    //
    // DATA FLOW CONTRACT (the runner half of the Studio's binding syntax; grammar in
    // Application/Bindings/BindingTemplate.cs):
    //   * Input-role properties of toolkit.http / notify.webhook / harness.turn / decision may hold
    //     {{input.x}}, {{nodes.<id>.output.x}}, {{assets.Name}}, {{item.x}}, {{index}}, {{count}}.
    //   * Resolution happens HERE, in the orchestrator, immediately before the node's activity is
    //     scheduled, so the activity (and DTF history) sees the final values. It is pure: node outputs
    //     come from results DTF already recorded, assets from ResolveAssetsActivity's recorded result.
    //   * Node outputs are retained ONLY for nodes some binding names (see RunScope.ReferencedNodeIds).
    //   * Scoping: fork branches share the run's output table (reads of finished nodes work, last
    //     write wins); for-each exposes item/index/count to every node in the body, innermost loop wins,
    //     and a fork inside a body inherits them. A sub-workflow is its own run with its own scope: it
    //     sees its own input, not the parent's node outputs.
    //   * A binding that does not resolve FAILS the node (Validation category, so never retried) with a
    //     message naming the property and the reference. The node's activity is not scheduled.
    //   * Credential assets are never resolvable (see BindingResolver); resolved values are never logged.

    /// <summary>Remembers a node's output if some binding references that node.</summary>
    private static void RetainOutput(RunScope run, NodeResult result)
    {
        if (run.ReferencedNodeIds.Contains(result.NodeId) && result.Status != NodeExecutionStatus.AwaitingExternalEvent)
        {
            run.NodeOutputs[result.NodeId] = BindingResolver.Retain(result.OutputPayloadJson);
        }
    }

    /// <summary>
    /// Executes a transform.set node inline: pure computation over orchestrator state, so it issues no
    /// DTF command at all (and therefore cannot disturb replay of any other node).
    /// </summary>
    private static NodeStepResult ExecuteTransform(RunScope run, GraphNode node, string? previousOutputPayloadJson, LoopFrame? loop)
    {
        if (!NodeBindings.TryExecuteTransform(node.Properties, previousOutputPayloadJson, run.ScopeFor(loop), out var outputJson, out var fieldCount, out var error))
        {
            return new NodeStepResult(NodeResult.Failed(node.NodeId, NodeErrorCategory.Validation, $"Transform '{node.NodeId}': {error}"));
        }

        // The summary deliberately states only a count: resolved values may be sensitive and summaries are surfaced in run history.
        return new NodeStepResult(NodeResult.Succeeded(node.NodeId, outputJson, $"Transform '{node.NodeId}' set {fieldCount} field(s)."));
    }

    /// <summary>
    /// Executes an ordinary node as an activity, applying its retry/timeout policy when it has one
    /// and handling the generic AwaitingExternalEvent suspension (see WorkflowOrchestration.cs's header).
    /// </summary>
    private async Task<NodeResult> ExecutePlainNodeAsync(RunScope run, GraphNode node, string? previousOutputPayloadJson, LoopFrame? loop)
    {
        var properties = node.Properties;
        if (NodeBindings.BindableKeys(node.NodeType).Any(k => node.Properties.TryGetValue(k, out var v) && BindingTemplate.ContainsBinding(v)))
        {
            if (!NodeBindings.TryResolveForNode(node.NodeType, node.Properties, run.ScopeFor(loop), out properties, out var overridePrevious, out var bindingError))
            {
                return FailWithoutActivity(run, node, $"Node '{node.NodeId}' could not resolve its data bindings. {bindingError}");
            }

            previousOutputPayloadJson = overridePrevious ?? previousOutputPayloadJson;
        }

        var nodeContext = BuildNodeContext(run, node, previousOutputPayloadJson, properties);

        if (!NoPolicyNodeTypes.Contains(node.NodeType))
        {
            NodeExecutionPolicy policy;
            try
            {
                policy = NodeExecutionPolicy.FromProperties(node.Properties);
            }
            catch (InvalidOperationException ex)
            {
                return FailWithoutActivity(run, node, ex.Message);
            }

            if (policy.IsActive)
            {
                return await ExecuteWithPolicyAsync(run, nodeContext, policy).ConfigureAwait(true);
            }
        }

        var result = await run.Context.ScheduleTask<NodeResult>(typeof(NodeExecutionActivity), nodeContext).ConfigureAwait(true);

        if (result.Status == NodeExecutionStatus.AwaitingExternalEvent)
        {
            var eventName = result.ExternalEventName!;
            if (!run.ActiveExternalWaits.Add(eventName))
            {
                return NodeResult.Failed(
                    node.NodeId,
                    NodeErrorCategory.Validation,
                    $"Node '{node.NodeId}' cannot wait for '{eventName}': another node of this run is already waiting on it. Concurrent approval nodes (e.g. in parallel branches) are not supported.");
            }

            try
            {
                // The wait races the cancel signal: a run paused on an approval must not sit there until
                // someone decides a task that nobody needs any more. WhenAny over two in-memory tasks
                // issues no DTF command, so the run's history is identical to the pre-cancel build's.
                var eventWait = WaitForExternalEventAsync(run.Context, eventName);
                var winner = await Task.WhenAny(eventWait, run.CancelSignal).ConfigureAwait(true);
                if (!ReferenceEquals(winner, eventWait))
                {
                    AbandonExternalWait(run.Context, eventName);
                    run.Cancelled = true;
                    return NodeResult.Failed(node.NodeId, NodeErrorCategory.Transient, $"Run cancelled while node '{node.NodeId}' was waiting.");
                }

                var eventPayload = await eventWait.ConfigureAwait(true);
                await RecordRunHostAsync(run, "Resume", "Approval").ConfigureAwait(true);
                var resumedContext = nodeContext with { ExternalEventPayloadJson = eventPayload };
                result = await run.Context.ScheduleTask<NodeResult>(typeof(NodeExecutionActivity), resumedContext).ConfigureAwait(true);
                if (RunEndClassifier.IsRejectedApproval(node.NodeType, result))
                {
                    run.ApprovalRejected = true;
                }
            }
            finally
            {
                run.ActiveExternalWaits.Remove(eventName);
            }
        }

        return result;
    }

    /// <summary>
    /// Runs one node up to <see cref="NodeExecutionPolicy.MaxAttempts"/> times with durable-timer
    /// backoff between attempts; see this file's header (RETRY / TIMEOUT) for the rules.
    /// </summary>
    private async Task<NodeResult> ExecuteWithPolicyAsync(RunScope run, NodeContext nodeContext, NodeExecutionPolicy policy)
    {
        NodeResult result = null!;

        for (var attempt = 1; attempt <= policy.MaxAttempts; attempt++)
        {
            if (attempt > 1)
            {
                var delay = policy.GetDelayBeforeRetry(attempt - 1);
                if (delay > TimeSpan.Zero)
                {
                    // The backoff races the cancel signal; the timer is cancelled if cancel wins.
                    if (!await WaitOrCancelAsync(run, delay, nodeContext.NodeId).ConfigureAwait(true))
                    {
                        return NodeResult.Failed(nodeContext.NodeId, NodeErrorCategory.Transient, $"Run cancelled while node '{nodeContext.NodeId}' was waiting to retry.");
                    }
                }
                else if (run.IsCancelRequested)
                {
                    run.Cancelled = true;
                    return NodeResult.Failed(nodeContext.NodeId, NodeErrorCategory.Transient, $"Run cancelled before node '{nodeContext.NodeId}' retried.");
                }
            }

            result = await RunSingleAttemptAsync(run.Context, nodeContext with { Attempt = attempt, MaxAttempts = policy.MaxAttempts }, policy).ConfigureAwait(true);

            if (result.Status == NodeExecutionStatus.Succeeded || result.ErrorCategory == NodeErrorCategory.Validation)
            {
                break;
            }
        }

        return result;
    }

    /// <summary>Runs one attempt, racing the activity against a durable timer when the policy has a timeout. An activity cannot be cancelled, so losing the race fails the attempt while the activity may still finish.</summary>
    private static async Task<NodeResult> RunSingleAttemptAsync(OrchestrationContext context, NodeContext nodeContext, NodeExecutionPolicy policy)
    {
        var activity = context.ScheduleTask<NodeResult>(typeof(NodeExecutionActivity), nodeContext);

        if (policy.TimeoutSeconds <= 0)
        {
            return await AwaitActivityAsync(activity, nodeContext.NodeId).ConfigureAwait(true);
        }

        using var cancelTimer = new CancellationTokenSource();
        var timeout = context.CreateTimer(context.CurrentUtcDateTime.AddSeconds(policy.TimeoutSeconds), true, cancelTimer.Token);

        // The losing activity cannot be cancelled; make sure a later fault of it is observed so it
        // never surfaces as an unobserved task exception.
        _ = activity.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);

        var winner = await Task.WhenAny(activity, timeout).ConfigureAwait(true);
        if (ReferenceEquals(winner, activity))
        {
            cancelTimer.Cancel();
            return await AwaitActivityAsync(activity, nodeContext.NodeId).ConfigureAwait(true);
        }

        return NodeResult.Failed(
            nodeContext.NodeId,
            NodeErrorCategory.Transient,
            $"Node '{nodeContext.NodeId}' did not finish within its {policy.TimeoutSeconds}s timeout. The underlying call cannot be cancelled and may still complete.");
    }

    /// <summary>Awaits an activity, turning an activity-level exception into a Failed result so the retry policy can see it.</summary>
    private static async Task<NodeResult> AwaitActivityAsync(Task<NodeResult> activity, string nodeId)
    {
        try
        {
            return await activity.ConfigureAwait(true);
        }
        catch (TaskFailedException ex)
        {
            return NodeResult.Failed(nodeId, NodeErrorCategory.Unknown, ex.InnerException?.Message ?? ex.Message);
        }
    }

    // ------------------------------------------------------------------ run host

    /// <summary>Schedules the run-host record for a flagged top-level run; a no-op (no DTF command) for any other run.</summary>
    /// <param name="run">Shared run state.</param>
    /// <param name="reason">"Start" or "Resume".</param>
    /// <param name="waitKind">"Approval" or "Timer" for a resume, else null.</param>
    /// <remarks>
    /// Steps:
    /// 1. Return at once when the run is not flagged (flag off: history identical to before this build).
    /// 2. Take the next sequence number synchronously, then schedule the activity and await it; the activity swallows its own failures, and a failed task is swallowed here too so provenance never fails a run.
    /// </remarks>
    private static async Task RecordRunHostAsync(RunScope run, string reason, string? waitKind)
    {
        if (!run.RecordsRunHost)
        {
            return;
        }

        var sequence = ++run.HostSequence;
        try
        {
            await run.Context.ScheduleTask<bool>(typeof(RecordRunHostActivity), new RunHostRecord(run.TenantId, run.RunId, sequence, reason, waitKind)).ConfigureAwait(true);
        }
        catch (TaskFailedException)
        {
            // Provenance only: a failed record never fails or changes the run.
        }
    }

    // ------------------------------------------------------------------ wait

    /// <summary>Waits on a durable timer rather than Task.Delay, so the wait survives a worker restart. Passes the previous output through, because a wait is transparent to data flow.</summary>
    private async Task<NodeStepResult> ExecuteWaitAsync(RunScope run, GraphNode node, string? previousOutputPayloadJson)
    {
        WaitNodeOptions options;
        try
        {
            options = WaitNodeOptions.FromProperties(node.Properties);
        }
        catch (InvalidOperationException ex)
        {
            return new NodeStepResult(NodeResult.Failed(node.NodeId, NodeErrorCategory.Validation, ex.Message));
        }

        if (!await WaitOrCancelAsync(run, options.Duration, node.NodeId).ConfigureAwait(true))
        {
            // Cancelled mid-wait: end the walk here (Complete) so the top level cleans up.
            return new NodeStepResult(
                NodeResult.Failed(node.NodeId, NodeErrorCategory.Transient, $"Run cancelled while wait node '{node.NodeId}' was waiting."),
                GraphWalkStep.Complete());
        }

        await RecordRunHostAsync(run, "Resume", "Timer").ConfigureAwait(true);
        return new NodeStepResult(NodeResult.Succeeded(node.NodeId, previousOutputPayloadJson, $"Waited {options.Duration}."));
    }

    /// <summary>
    /// Waits for a durable timer, or for the cancel signal, whichever comes first.
    /// </summary>
    /// <param name="run">Shared run state.</param>
    /// <param name="duration">How long to wait.</param>
    /// <param name="timerState">The state object the timer carries (the node id).</param>
    /// <returns><see langword="true"/> when the timer elapsed; <see langword="false"/> when the run was cancelled first (the timer is cancelled).</returns>
    /// <remarks>
    /// The timer is created exactly as before (same fire time, same position in the command sequence),
    /// so a run started before cancellation existed replays unchanged; only a CancellationToken is added,
    /// which issues no command of its own. When cancel wins, the token cancels the timer so the engine is
    /// not held open until it would have fired.
    /// </remarks>
    private static async Task<bool> WaitOrCancelAsync(RunScope run, TimeSpan duration, string timerState)
    {
        using var cancelTimer = new CancellationTokenSource();
        var timer = run.Context.CreateTimer(run.Context.CurrentUtcDateTime.Add(duration), timerState, cancelTimer.Token);

        var winner = await Task.WhenAny(timer, run.CancelSignal).ConfigureAwait(true);
        if (ReferenceEquals(winner, timer))
        {
            await timer.ConfigureAwait(true);
            return true;
        }

        cancelTimer.Cancel();
        run.Cancelled = true;
        return false;
    }

    // ------------------------------------------------------------------ fork / join

    /// <summary>Walks every branch concurrently up to their shared join, then applies the wait-all-then-fail policy in this file's header. Siblings of a failed branch still finish because activities cannot be cancelled.</summary>
    /// <remarks>
    /// Steps:
    /// 1. Parse the branches: the fork's Always and OnSuccess edges. Its OnFailure edge is the fork-level failure route, not a branch.
    /// 2. Walk every branch concurrently with Task.WhenAll, each stopping before it would execute a join.
    /// 3. After all settle, decide: every branch reaching one shared join continues from that join with the combined output; no join at all succeeds only if every branch ended well.
    /// 4. Otherwise the fork fails, naming every failed branch, and routes along its OnFailure edge if it has one.
    /// </remarks>
    private async Task<NodeStepResult> ExecuteForkAsync(RunScope run, GraphNode fork, string? previousOutputPayloadJson, WalkStops stops, IterationBudget budget)
    {
        var branchEdges = run.Graph.GetOutgoingEdges(fork.NodeId).Where(e => e.ConditionType != EdgeConditionType.OnFailure).ToList();
        var branchEdgeIds = branchEdges.Select(e => e.EdgeId).ToHashSet(StringComparer.Ordinal);

        if (branchEdges.Count < 2 || branchEdges.Count > MaxForkBranches)
        {
            return new NodeStepResult(
                NodeResult.Failed(
                    fork.NodeId,
                    NodeErrorCategory.Validation,
                    $"Fork '{fork.NodeId}' needs between 2 and {MaxForkBranches} branches (non-OnFailure outgoing edges) but has {branchEdges.Count}."),
                FailureRoute(run, fork.NodeId, branchEdgeIds, budget));
        }

        var branchStops = new WalkStops(true, stops.LoopNodeIds, stops.Loop);
        var forkSeed = NodeResult.Succeeded(fork.NodeId, previousOutputPayloadJson, outputSummary: null);

        // ToList() forces every branch to START now, in edge order, before the first await - that
        // ordering is what makes the scheduled-task sequence deterministic across replays.
        var branchTasks = branchEdges
            .Select(edge => WalkAsync(run, GraphWalkStep.ForNode(run.Graph.GetNode(edge.ToNodeId)), forkSeed, previousOutputPayloadJson, branchStops, budget))
            .ToList();

        var ends = await Task.WhenAll(branchTasks).ConfigureAwait(true);

        if (run.Cancelled)
        {
            // Every branch stopped at its next boundary (or its wait was cancelled). Do not judge the
            // fork: end the walk so the top level cleans up and reports Cancelled.
            return new NodeStepResult(
                NodeResult.Failed(fork.NodeId, NodeErrorCategory.Transient, $"Run cancelled during fork '{fork.NodeId}'."),
                GraphWalkStep.Complete());
        }

        var failures = new List<string>();
        var arrivedJoinIds = new HashSet<string>(StringComparer.Ordinal);
        var arrivedCount = 0;

        for (var i = 0; i < ends.Length; i++)
        {
            var end = ends[i];
            var label = $"branch {i + 1} (via '{branchEdges[i].ToNodeId}')";

            if (end.Reached)
            {
                if (run.Graph.GetNode(end.ReachedNodeId!).NodeType == ControlNodeTypes.Join)
                {
                    arrivedJoinIds.Add(end.ReachedNodeId!);
                    arrivedCount++;
                }
                else
                {
                    failures.Add($"{label} looped back to '{end.ReachedNodeId}' instead of reaching a join");
                }
            }
            else if (end.LastResult.GetRoutingOutcome() == NodeOutcome.Failed)
            {
                failures.Add($"{label} failed at '{end.LastResult.NodeId}': {end.LastResult.ErrorMessage ?? end.LastResult.OutputSummary ?? "no detail"}");
            }
        }

        if (arrivedJoinIds.Count > 1)
        {
            failures.Add($"branches converge on different joins ({string.Join(", ", arrivedJoinIds.OrderBy(x => x, StringComparer.Ordinal))})");
        }

        if (arrivedCount > 0 && arrivedCount < ends.Length)
        {
            for (var i = 0; i < ends.Length; i++)
            {
                if (!ends[i].Reached && ends[i].LastResult.GetRoutingOutcome() == NodeOutcome.Succeeded)
                {
                    failures.Add($"branch {i + 1} (via '{branchEdges[i].ToNodeId}') ended at '{ends[i].LastResult.NodeId}' without reaching the join");
                }
            }
        }

        if (failures.Count > 0)
        {
            var failed = NodeResult.Failed(fork.NodeId, NodeErrorCategory.ToolFailure, $"Fork '{fork.NodeId}' failed: {string.Join("; ", failures)}.");
            return new NodeStepResult(failed, FailureRoute(run, fork.NodeId, branchEdgeIds, budget));
        }

        if (arrivedCount == 0)
        {
            return new NodeStepResult(
                NodeResult.Succeeded(fork.NodeId, null, $"All {ends.Length} branches of fork '{fork.NodeId}' completed."),
                GraphWalkStep.Complete());
        }

        var join = run.Graph.GetNode(arrivedJoinIds.Single());
        budget.Count++;
        run.VisitCounts[join.NodeId] = run.VisitCounts.TryGetValue(join.NodeId, out var priorVisits) ? priorVisits + 1 : 1;

        var merged = NodeResult.Succeeded(join.NodeId, BuildJoinPayload(ends), $"Join '{join.NodeId}': {ends.Length} branches arrived.");
        var next = _graphInterpreter.GetNextStep(run.Graph, join.NodeId, NodeOutcome.Succeeded, budget.Count, MaxGraphIterations);
        return new NodeStepResult(merged, next);
    }

    /// <summary>Builds the join output from each branch's last output, in fork-edge order so it does not depend on which branch finished first.</summary>
    private static string BuildJoinPayload(IReadOnlyList<WalkEnd> ends)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteStartArray("branches");
            foreach (var end in ends)
            {
                writer.WriteStartObject();
                writer.WriteString("nodeId", end.LastResult.NodeId);
                writer.WritePropertyName("output");
                WriteRawOrString(writer, end.LastOutputPayloadJson);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>Writes a value as JSON when it parses as JSON and as a string otherwise, because a node output is not guaranteed to be JSON.</summary>
    private static void WriteRawOrString(Utf8JsonWriter writer, string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            writer.WriteNullValue();
            return;
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            doc.RootElement.WriteTo(writer);
        }
        catch (JsonException)
        {
            writer.WriteStringValue(json);
        }
    }

    /// <summary>
    /// The continuation after a control node FAILS: only its OnFailure edges count. Excluded are
    /// the node's own branch/body edges and every Always edge - an Always edge means "carry on
    /// regardless" for ordinary nodes, but for a fork/for-each it is the success continuation and
    /// following it after a failure would silently swallow the error.
    /// </summary>
    private GraphWalkStep FailureRoute(RunScope run, string nodeId, IReadOnlySet<string> ownEdgeIds, IterationBudget budget)
    {
        var excluded = run.Graph.GetOutgoingEdges(nodeId)
            .Where(e => ownEdgeIds.Contains(e.EdgeId) || e.ConditionType == EdgeConditionType.Always)
            .Select(e => e.EdgeId)
            .ToHashSet(StringComparer.Ordinal);

        return _graphInterpreter.GetNextStepExcludingEdges(run.Graph, nodeId, NodeOutcome.Failed, budget.Count, MaxGraphIterations, excluded);
    }

    // ------------------------------------------------------------------ for-each

    /// <summary>Runs the body once per item, in order, stopping at the first failed iteration. A collection over the limit fails the node rather than being truncated, because silently skipping items would look like success.</summary>
    /// <remarks>
    /// Steps:
    /// 1. Read the collection from the run input or the previous output, and fail the node if it is over the limit.
    /// 2. For each item in order, walk the body from the for-each's OnSuccess edge until it returns to this node, exposing item, index and count to bindings.
    /// 3. Stop at the first iteration whose body ends in an unhandled failure, and fail the node.
    /// 4. Otherwise output every iteration's last output, and continue along the Always edge.
    /// </remarks>
    private async Task<NodeStepResult> ExecuteForEachAsync(RunScope run, GraphNode node, string? previousOutputPayloadJson, WalkStops stops, IterationBudget budget)
    {
        ForEachNodeOptions options;
        try
        {
            options = ForEachNodeOptions.FromProperties(node.Properties);
        }
        catch (InvalidOperationException ex)
        {
            return new NodeStepResult(NodeResult.Failed(node.NodeId, NodeErrorCategory.Validation, ex.Message));
        }

        var bodyEdge = run.Graph.GetOutgoingEdges(node.NodeId).FirstOrDefault(e => e.ConditionType == EdgeConditionType.OnSuccess);
        var bodyEdgeIds = bodyEdge is null ? new HashSet<string>() : new HashSet<string> { bodyEdge.EdgeId };

        NodeStepResult Fail(NodeErrorCategory category, string message) =>
            new(NodeResult.Failed(node.NodeId, category, message), FailureRoute(run, node.NodeId, bodyEdgeIds, budget));

        if (bodyEdge is null)
        {
            return Fail(NodeErrorCategory.Validation, $"For-each '{node.NodeId}' has no body: it needs an OnSuccess edge to the first node of the loop body.");
        }

        var sourceJson = options.Source == "input" ? run.InputPayloadJson : previousOutputPayloadJson;
        if (!CollectionPathReader.TryReadArray(sourceJson, options.Path, out var items, out var readError))
        {
            return Fail(NodeErrorCategory.Validation, $"For-each '{node.NodeId}' could not read its collection from {options.Source}: {readError}");
        }

        if (items.Count > options.MaxItems)
        {
            return Fail(NodeErrorCategory.Validation, $"For-each '{node.NodeId}' collection has {items.Count} items, above its MaxItems cap of {options.MaxItems}. Raise MaxItems (ceiling {ForEachNodeOptions.MaxItemsCeiling}) or narrow the collection.");
        }

        var bodyEntry = run.Graph.GetNode(bodyEdge.ToNodeId);
        var iterationOutputs = new List<string?>(items.Count);

        for (var index = 0; index < items.Count; index++)
        {
            var itemPayload = CollectionPathReader.BuildItemPayload(items[index], index, items.Count);
            // Per-iteration stops so {{item}}/{{index}}/{{count}} in the body refer to THIS element.
            var bodyStops = new WalkStops(true, new HashSet<string>(stops.LoopNodeIds) { node.NodeId }, new LoopFrame(items[index], index, items.Count));
            var iterationSeed = NodeResult.Succeeded(node.NodeId, itemPayload, outputSummary: null);

            var end = await WalkAsync(run, GraphWalkStep.ForNode(bodyEntry), iterationSeed, itemPayload, bodyStops, new IterationBudget()).ConfigureAwait(true);

            if (run.Cancelled)
            {
                return new NodeStepResult(
                    NodeResult.Failed(node.NodeId, NodeErrorCategory.Transient, $"Run cancelled during for-each '{node.NodeId}'."),
                    GraphWalkStep.Complete());
            }

            if (end.Reached && end.ReachedNodeId != node.NodeId)
            {
                return Fail(NodeErrorCategory.ToolFailure, $"For-each '{node.NodeId}' iteration {index + 1}/{items.Count} escaped its body into '{end.ReachedNodeId}'. A loop body must loop back to the for-each node.");
            }

            if (!end.Reached && end.LastResult.GetRoutingOutcome() == NodeOutcome.Failed)
            {
                return Fail(
                    NodeErrorCategory.ToolFailure,
                    $"For-each '{node.NodeId}' stopped at iteration {index + 1}/{items.Count}: '{end.LastResult.NodeId}' failed: {end.LastResult.ErrorMessage ?? end.LastResult.OutputSummary ?? "no detail"}");
            }

            iterationOutputs.Add(end.LastOutputPayloadJson);
        }

        budget.Count++;
        var summary = $"For-each '{node.NodeId}' completed {items.Count} iteration(s).";
        var result = NodeResult.Succeeded(node.NodeId, BuildForEachPayload(iterationOutputs), summary);
        var next = _graphInterpreter.GetNextStepExcludingEdges(run.Graph, node.NodeId, NodeOutcome.Succeeded, budget.Count, MaxGraphIterations, bodyEdgeIds);
        return new NodeStepResult(result, next);
    }

    /// <summary>Builds the for-each output from each iteration's last output, in item order.</summary>
    private static string BuildForEachPayload(IReadOnlyList<string?> iterationOutputs)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteNumber("count", iterationOutputs.Count);
            writer.WriteStartArray("items");
            foreach (var output in iterationOutputs)
            {
                WriteRawOrString(writer, output);
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    // ------------------------------------------------------------------ sub-workflow

    /// <summary>Starts the target's promoted version as a child orchestration and waits for it. See this file's header (SUB-WORKFLOW) for the limits on what a child may do and why.</summary>
    /// <remarks>
    /// Steps:
    /// 1. Refuse a bad target id, a call to itself, too much nesting, an unidentifiable caller, or a run over its call limit, all before any work starts.
    /// 2. Resolve the target's promoted version in an activity, so the choice is recorded and replay cannot pick a different one.
    /// 3. Start the child orchestration, which refuses itself up front if it holds a node outside the allow-list.
    /// 4. Map the child's result onto this node: a crash or unsuccessful end fails it, and its output becomes this node's output.
    /// </remarks>
    private async Task<NodeStepResult> ExecuteSubWorkflowAsync(RunScope run, GraphNode node, string? previousOutputPayloadJson)
    {
        NodeStepResult Fail(NodeErrorCategory category, string message, string? payload = null) =>
            new(NodeResult.Failed(node.NodeId, category, message, payload));

        SubWorkflowNodeOptions options;
        try
        {
            options = SubWorkflowNodeOptions.FromProperties(node.Properties);
        }
        catch (InvalidOperationException ex)
        {
            return Fail(NodeErrorCategory.Validation, ex.Message);
        }

        if (run.Depth + 1 > MaxSubWorkflowDepth)
        {
            return Fail(NodeErrorCategory.Validation, $"Sub-workflow '{node.NodeId}' would nest deeper than the limit of {MaxSubWorkflowDepth}. This usually means workflows call each other in a cycle.");
        }

        if (run.WorkflowId == options.TargetWorkflowId)
        {
            return Fail(NodeErrorCategory.Validation, $"Sub-workflow '{node.NodeId}' targets the workflow it is part of; a workflow cannot call itself.");
        }

        if (run.WorkflowId is not { } callerWorkflowId)
        {
            return Fail(NodeErrorCategory.Validation, $"Sub-workflow '{node.NodeId}' cannot be checked against its caller's project, because the calling workflow could not be identified.");
        }

        if (++run.WorkflowCallsStarted > MaxWorkflowCallsPerRun)
        {
            return Fail(NodeErrorCategory.Validation, $"Sub-workflow '{node.NodeId}' did not run: this run reached the limit of {MaxWorkflowCallsPerRun} sub-workflow calls.");
        }

        Guid? targetVersionId;
        try
        {
            targetVersionId = await run.Context
                .ScheduleTask<Guid?>(typeof(ResolveSubWorkflowActivity), new ResolveSubWorkflowRequest(run.TenantId, callerWorkflowId, options.TargetWorkflowId))
                .ConfigureAwait(true);
        }
        catch (TaskFailedException ex)
        {
            return Fail(NodeErrorCategory.Transient, $"Sub-workflow '{node.NodeId}': could not look up the target workflow: {ex.InnerException?.Message ?? ex.Message}");
        }

        if (targetVersionId is null)
        {
            return Fail(NodeErrorCategory.ToolFailure, $"Sub-workflow '{node.NodeId}': workflow {options.TargetWorkflowId} has no promoted version (or does not exist in this project).");
        }

        var childInput = new WorkflowRunInput(
            targetVersionId.Value,
            previousOutputPayloadJson ?? run.InputPayloadJson,
            Depth: run.Depth + 1,
            ParentRunId: run.RunId,
            CancellationAware: run.CancellationAware,
            TraceParent: run.TraceParent,
            TraceState: run.TraceState,
            FailureStopsRun: run.FailureStopsRun,
            FailureEdgeExclusive: run.FailureEdgeExclusive);

        WorkflowRunOutput childOutput;
        try
        {
            if (run.CancellationAware)
            {
                // A run started by a cancel-aware build gives its child an explicit, deterministic instance
                // id so the cancel event can be forwarded to it. A run started BEFORE that build keeps the
                // engine-generated id (the else branch), because changing the id would alter its recorded
                // history and it would no longer replay.
                var childInstanceId = $"{run.InstanceId}:w{++run.SubWorkflowSequence}";
                var childTask = run.Context.CreateSubOrchestrationInstance<WorkflowRunOutput>(OrchestrationName, OrchestrationVersion, childInstanceId, childInput);

                var winner = await Task.WhenAny(childTask, run.CancelSignal).ConfigureAwait(true);
                if (!ReferenceEquals(winner, childTask))
                {
                    // Forward the cancel to the child, then wait for it to stop at its own next boundary
                    // so nothing keeps running under this run's id after the parent reports Cancelled.
                    run.Context.SendEvent(new OrchestrationInstance { InstanceId = childInstanceId }, RunCancelRequestedEventName, "cancel");
                    run.Cancelled = true;
                    try
                    {
                        await childTask.ConfigureAwait(true);
                    }
                    catch (SubOrchestrationFailedException)
                    {
                        // The child failed while stopping; the run is being cancelled either way.
                    }

                    return new NodeStepResult(
                        NodeResult.Failed(node.NodeId, NodeErrorCategory.Transient, $"Run cancelled while sub-workflow '{node.NodeId}' was running."),
                        GraphWalkStep.Complete());
                }

                childOutput = await childTask.ConfigureAwait(true);
            }
            else
            {
                childOutput = await run.Context
                    .CreateSubOrchestrationInstance<WorkflowRunOutput>(OrchestrationName, OrchestrationVersion, childInput)
                    .ConfigureAwait(true);
            }
        }
        catch (SubOrchestrationFailedException ex)
        {
            return Fail(NodeErrorCategory.ToolFailure, $"Sub-workflow '{node.NodeId}' crashed: {ex.InnerException?.Message ?? ex.Message}");
        }

        if (childOutput.Cancelled)
        {
            // The child ended cancelled on its own signal (forwarded earlier, or cancelled directly).
            run.Cancelled = true;
            return new NodeStepResult(
                NodeResult.Failed(node.NodeId, NodeErrorCategory.Transient, $"Sub-workflow '{node.NodeId}' was cancelled."),
                GraphWalkStep.Complete());
        }

        if (!childOutput.Succeeded)
        {
            return Fail(
                NodeErrorCategory.ToolFailure,
                $"Sub-workflow '{node.NodeId}' ended unsuccessfully at '{childOutput.FinalNodeId}': {childOutput.OutputSummary ?? "no detail"}",
                childOutput.OutputPayloadJson);
        }

        return new NodeStepResult(NodeResult.Succeeded(node.NodeId, childOutput.OutputPayloadJson, $"Sub-workflow completed at '{childOutput.FinalNodeId}'."));
    }
}
