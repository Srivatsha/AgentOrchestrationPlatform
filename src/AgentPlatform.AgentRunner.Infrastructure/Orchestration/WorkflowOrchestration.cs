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

using System.Collections.Generic;
using System.Threading.Tasks;
using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentRunner.Application.Mapping;
using AgentPlatform.AgentRunner.Application.Models;
using DurableTask.Core;

namespace AgentPlatform.AgentRunner.Infrastructure.Orchestration;

/// <summary>
/// Interprets a workflow graph as a Durable Task Framework orchestration: loads the graph via an
/// activity, then repeatedly asks <see cref="IGraphInterpreter"/> what to run next and schedules
/// that node's execution as an activity, until the walk reports completion.
/// </summary>
public sealed class WorkflowOrchestration : TaskOrchestration<WorkflowRunOutput, WorkflowRunInput>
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

    /// <summary>The hard ceiling on node executions for a single run, independent of the graph author's own exit condition.</summary>
    public const int MaxGraphIterations = 100;

    private readonly IGraphInterpreter _graphInterpreter;

    // EXTERNAL-EVENT WAIT MECHANISM (correction to this file's own earlier draft, which assumed a
    // context.WaitForExternalEvent<T> helper method that does not exist on this package's
    // OrchestrationContext - Microsoft.Azure.DurableTask.Core 3.9.0 is the "classic" engine, not
    // the newer Microsoft.DurableTask SDK). The classic engine's own documented pattern (see
    // TaskOrchestration<TResult,TInput>.OnEvent) is: override OnEvent, and complete a
    // TaskCompletionSource keyed by the event name currently being awaited, which RunTask then
    // awaits directly. This is replay-safe because the DTF dispatcher invokes OnEvent from the
    // orchestration's own recorded history, in original order, on the same single-logical-thread
    // synchronization context RunTask itself runs on (TaskOrchestrationExecutor's own
    // TaskOrchestrationSynchronizationContext) - by the time replay reaches the point RunTask
    // originally awaited this TCS, the corresponding history event has already been replayed and
    // the TCS is already completed, so the await returns immediately without re-suspending.
    private string? _pendingExternalEventName;
    private TaskCompletionSource<string>? _pendingExternalEventTcs;

    /// <summary>Creates the orchestration with the pure graph-interpreting service it delegates routing decisions to.</summary>
    /// <param name="graphInterpreter">
    /// The stateless, side-effect-free interpreter port. Safe to call directly from this
    /// deterministic orchestrator body because every method is a pure function of its arguments -
    /// see IGraphInterpreter.cs's own header.
    /// </param>
    public WorkflowOrchestration(IGraphInterpreter graphInterpreter)
    {
        _graphInterpreter = graphInterpreter;
    }

    /// <summary>
    /// Runs one workflow instance to completion (or failure), interpreting its graph generically.
    /// </summary>
    /// <param name="context">The DTF orchestration context used to schedule activities and wait on external events.</param>
    /// <param name="input">Which promoted workflow version to run and its input payload - the Gateway's own dispatch shape (see <see cref="WorkflowRunInput"/>).</param>
    /// <returns>The run's final outcome.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Schedule LoadGraphActivity to fetch the graph document for input.WorkflowVersionId - an
    ///    activity call, so its result is recorded in orchestration history and replayed (not
    ///    re-fetched) on restart.
    /// 2. Map the returned wire-shaped GraphDocumentDto into a validated Domain WorkflowGraphDocument.
    /// 3. Ask IGraphInterpreter for the first step (the graph's declared start node).
    /// 4. Loop: increment this node's own visit counter (a plain in-memory Dictionary this
    ///    orchestrator itself owns - deterministic, since it is derived only from the sequence of
    ///    nodes already visited so far in this same replay-consistent walk, never from wall-clock
    ///    or any other non-deterministic source); schedule NodeExecutionActivity for the current
    ///    node.
    /// 5. If the activity's result signals AwaitingExternalEvent (see this file's own header for
    ///    why this is a generic status, not a human-approval special case), call
    ///    context.WaitForExternalEvent for the name the result asked for - DTF dehydrates the
    ///    orchestration here until that event is raised, however long that takes - then schedule
    ///    NodeExecutionActivity a second time for the SAME node, with the event's payload attached,
    ///    to obtain the node's real routing outcome.
    /// 6. Carry the node's OutputPayloadJson forward as the next node's PreviousOutputPayloadJson.
    /// 7. Ask IGraphInterpreter for the next step given the node's RoutingOutcome; IGraphInterpreter
    ///    enforces MaxGraphIterations itself and throws if exceeded - this orchestrator does not
    ///    duplicate that check.
    /// 8. When IGraphInterpreter reports the walk complete, stop looping and record the last node
    ///    executed and its outcome as the run's final output.
    /// </remarks>
    public override async Task<WorkflowRunOutput> RunTask(OrchestrationContext context, WorkflowRunInput input)
    {
        var loadedGraph = await context.ScheduleTask<LoadedGraphDto>(typeof(LoadGraphActivity), input.WorkflowVersionId).ConfigureAwait(true);
        var graph = GraphDocumentMapper.ToDomain(loadedGraph.Graph);
        var tenantId = loadedGraph.TenantId;

        var step = _graphInterpreter.GetFirstStep(graph);
        var iterationCount = 0;
        var visitCounts = new Dictionary<string, int>();
        string? previousOutputPayloadJson = null;

        NodeResult lastResult = NodeResult.Succeeded(graph.StartNodeId, outputPayloadJson: null, outputSummary: null);

        while (!step.IsComplete)
        {
            var node = step.NextNode!;
            iterationCount++;
            visitCounts[node.NodeId] = visitCounts.TryGetValue(node.NodeId, out var priorVisits) ? priorVisits + 1 : 1;

            var nodeContext = new NodeContext(
                RunId: new Guid(context.OrchestrationInstance.InstanceId),
                TenantId: tenantId,
                NodeId: node.NodeId,
                NodeType: node.NodeType,
                Properties: node.Properties,
                NodeVisitCount: visitCounts[node.NodeId],
                PreviousOutputPayloadJson: previousOutputPayloadJson,
                ExternalEventPayloadJson: null);

            var result = await context.ScheduleTask<NodeResult>(typeof(NodeExecutionActivity), nodeContext).ConfigureAwait(true);

            if (result.Status == NodeExecutionStatus.AwaitingExternalEvent)
            {
                var eventPayload = await WaitForExternalEventAsync(result.ExternalEventName!).ConfigureAwait(true);

                var resumedContext = nodeContext with { ExternalEventPayloadJson = eventPayload };
                result = await context.ScheduleTask<NodeResult>(typeof(NodeExecutionActivity), resumedContext).ConfigureAwait(true);
            }

            lastResult = result;
            previousOutputPayloadJson = result.OutputPayloadJson;

            step = _graphInterpreter.GetNextStep(graph, node.NodeId, result.GetRoutingOutcome(), iterationCount, MaxGraphIterations);
        }

        return new WorkflowRunOutput(lastResult.NodeId, lastResult.GetRoutingOutcome() == Domain.Enums.NodeOutcome.Succeeded, lastResult.OutputSummary, lastResult.OutputPayloadJson);
    }

    /// <summary>
    /// Suspends the orchestration until <paramref name="eventName"/> is raised (see this file's
    /// own header for why this is a TaskCompletionSource, not a built-in helper method).
    /// </summary>
    /// <param name="eventName">The external event name to wait for (e.g. <see cref="ApprovalResolvedEventName"/>).</param>
    /// <returns>The raised event's string payload.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Record the event name this orchestration is now waiting for, and create a fresh
    ///    TaskCompletionSource - OnEvent below only completes it when the name matches.
    /// 2. Await the TCS's Task directly (not context.ScheduleTask) - this is a pure in-memory
    ///    suspension point on the orchestration's own synchronization context, not an activity.
    /// 3. Clear the pending-event fields once resolved, so a later, unrelated event of the same
    ///    name (e.g. a second human-approval node later in the same run) starts a fresh wait.
    /// </remarks>
    private Task<string> WaitForExternalEventAsync(string eventName)
    {
        _pendingExternalEventName = eventName;
        _pendingExternalEventTcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        return AwaitAndClearAsync();

        async Task<string> AwaitAndClearAsync()
        {
            var payload = await _pendingExternalEventTcs.Task.ConfigureAwait(true);
            _pendingExternalEventName = null;
            _pendingExternalEventTcs = null;
            return payload;
        }
    }

    /// <summary>
    /// The classic Durable Task Framework hook invoked when an external event is raised for this
    /// orchestration instance (via <c>TaskHubClient.RaiseEventAsync</c> - see
    /// <c>DurableTaskWorkflowEventPublisher</c>). Replayed in original history order, on the same
    /// synchronization context <see cref="RunTask"/> itself runs on - see this file's own header.
    /// </summary>
    /// <param name="context">The DTF orchestration context.</param>
    /// <param name="name">The raised event's name.</param>
    /// <param name="input">The raised event's string payload.</param>
    public override void OnEvent(OrchestrationContext context, string name, string input)
    {
        if (string.Equals(name, _pendingExternalEventName, StringComparison.Ordinal))
        {
            _pendingExternalEventTcs?.TrySetResult(input);
        }
    }
}
