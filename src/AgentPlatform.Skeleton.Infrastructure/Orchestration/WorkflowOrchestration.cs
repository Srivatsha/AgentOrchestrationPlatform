// File: WorkflowOrchestration.cs
// THE deliverable this whole chunk exists to prove out: a Durable Task Framework
// orchestrator function that interprets a workflow graph generically, by delegating
// every decision to Application's IGraphWalker and every side effect to a DTF
// activity. One instance of this class = one workflow run. Per
// component-technical-specification.md §7's CRITICAL note, this class's RunTask
// method must be deterministic: it contains zero direct I/O and zero
// non-deterministic calls (no DateTime.Now, no unseeded randomness, no direct HTTP/
// SQL). Everything that touches the outside world happens inside
// LoadGraphActivity/NodeExecutionActivity instead, whose recorded results DTF
// replays rather than re-executing after a process restart - which is exactly the
// mechanism the mid-run-restart proof (this chunk's Definition of Done) depends on.

using System.Collections.Generic;
using System.Threading.Tasks;
using AgentPlatform.Skeleton.Application.Dtos;
using AgentPlatform.Skeleton.Application.Interfaces;
using AgentPlatform.Skeleton.Application.Mapping;
using AgentPlatform.Skeleton.Domain.Enums;
using DurableTask.Core;

namespace AgentPlatform.Skeleton.Infrastructure.Orchestration;

/// <summary>
/// Interprets a workflow graph as a Durable Task Framework orchestration: loads
/// the graph via an activity, then repeatedly asks <see cref="IGraphWalker"/> what
/// to run next and schedules that node's execution as an activity, until the walk
/// reports completion.
/// </summary>
public sealed class WorkflowOrchestration : TaskOrchestration<WorkflowRunOutput, WorkflowRunInput>
{
    /// <summary>The hard ceiling on node executions for a single run, independent of the graph author's own exit condition.</summary>
    private const int MaxGraphIterations = 100;

    private readonly IGraphWalker _graphWalker;

    /// <summary>Creates the orchestration with the pure graph-walking service it delegates routing decisions to.</summary>
    /// <param name="graphWalker">
    /// The stateless, side-effect-free graph-walking port. Safe to inject as a
    /// shared singleton instance because it holds no per-run state - every method
    /// call is a pure function of its arguments, which is what makes calling it
    /// directly from this deterministic orchestrator body legal.
    /// </param>
    public WorkflowOrchestration(IGraphWalker graphWalker)
    {
        _graphWalker = graphWalker;
    }

    /// <summary>
    /// Runs one workflow instance to completion (or failure), interpreting its
    /// graph generically.
    /// </summary>
    /// <param name="context">The DTF orchestration context used to schedule activities.</param>
    /// <param name="input">Which workflow to run and its input payload.</param>
    /// <returns>The run's final outcome.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Schedule LoadGraphActivity to fetch the graph document for
    ///    input.WorkflowId - this is an activity call, so its result is recorded
    ///    in orchestration history and replayed (not re-fetched) on restart.
    /// 2. Map the returned wire-shaped GraphDocumentDto into a validated Domain
    ///    WorkflowGraphDocument - a pure, in-memory conversion, safe to run
    ///    directly in the orchestrator body on every replay.
    /// 3. Ask IGraphWalker for the first step (the graph's declared start node).
    /// 4. Loop: schedule NodeExecutionActivity for the current node; increment
    ///    the iteration counter; ask IGraphWalker for the next step given the
    ///    activity's recorded outcome. IGraphWalker enforces MaxGraphIterations
    ///    itself and throws if exceeded - this orchestrator does not duplicate
    ///    that check.
    /// 5. When IGraphWalker reports the walk complete, stop looping and record
    ///    the last node executed and its outcome as the run's final output.
    /// </remarks>
    public override async Task<WorkflowRunOutput> RunTask(OrchestrationContext context, WorkflowRunInput input)
    {
        var graphDto = await context.ScheduleTask<GraphDocumentDto>(typeof(LoadGraphActivity), input.WorkflowId).ConfigureAwait(true);
        var graph = GraphDocumentMapper.ToDomain(graphDto);

        var step = _graphWalker.GetFirstStep(graph);
        var iterationCount = 0;
        NodeExecutionResult lastResult = new(graph.StartNodeId, NodeOutcome.Succeeded, OutputSummary: null, ErrorMessage: null);

        while (!step.IsComplete)
        {
            var node = step.NextNode!;
            var activityRequest = new NodeExecutionRequest(node.NodeId, node.NodeType, new Dictionary<string, string>(node.Properties));

            lastResult = await context.ScheduleTask<NodeExecutionResult>(typeof(NodeExecutionActivity), activityRequest).ConfigureAwait(true);
            iterationCount++;

            step = _graphWalker.GetNextStep(graph, node.NodeId, lastResult.Outcome, iterationCount, MaxGraphIterations);
        }

        return new WorkflowRunOutput(lastResult.NodeId, lastResult.Outcome == NodeOutcome.Succeeded, lastResult.OutputSummary);
    }
}
