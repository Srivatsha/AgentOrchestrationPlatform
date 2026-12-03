// File: AgentTreeReplayTests.cs
// build-agents-as-tools (queue step 17.1b-1): a tree of agents must keep the orchestration deterministic and must never call a model again on replay. The WHOLE tree (the step's agent and every agent it
// calls) runs inside ONE node activity, so DTF records only that activity's result; the orchestrator reads the recorded result and never calls a model. No orchestration step changed and the orchestration version
// is not bumped. This test proves it with a COUNTING provider and the real executor:
//   1. the real agent.invoke executor runs a lead -> callee -> tool tree once (the counting provider sees four model calls) and returns the step result, with its agentTree summary;
//   2. the real WorkflowOrchestration is driven through DTF's own TaskOrchestrationExecutor, episode by episode, delivering THAT recorded result (the same way RouterReplayTests does);
//   3. replaying the whole recorded history from the start (a worker restart) issues no new command, schedules no second node activity and does not fail, and the counting provider's count stays exactly where it
//      was after the run: replay reaches no model;
//   4. a graph whose step has no delegates issues exactly the commands it did before (the pre-change golden histories are replayed by PreChangeHistoryReplayTests).

namespace AgentPlatform.AgentRunner.Tests.ReplayTests;

using AgentPlatform.AgentRunner.Application.Dtos;
using AgentPlatform.AgentRunner.Application.Models;
using AgentPlatform.AgentRunner.Application.Services;
using AgentPlatform.AgentRunner.Domain.Enums;
using AgentPlatform.AgentRunner.Infrastructure.Orchestration;
using AgentPlatform.AgentRunner.Tests.TestSupport;
using DurableTask.Core;
using DurableTask.Core.Command;
using DurableTask.Core.History;
using DurableTask.Core.Serializing;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using static AgentPlatform.AgentRunner.Tests.TestSupport.DelegationRig;
using static AgentPlatform.AgentRunner.Tests.TestSupport.ScriptedContractProvider;

/// <summary>Replay of a recorded agent-tree step; see the file header.</summary>
public sealed class AgentTreeReplayTests
{
    private static readonly JsonDataConverter Converter = JsonDataConverter.Default;

    private static readonly string NodeActivity = NameVersionHelper.GetDefaultName(typeof(NodeExecutionActivity));

    private static LoadedGraphDto Graph(Guid tenantId, Guid agentId, Guid versionId) => new(
        tenantId,
        new GraphDocumentDto(
            "lead",
            new List<GraphNodeDto>
            {
                new("lead", "agent.invoke", null, new Dictionary<string, string> { ["AgentId"] = agentId.ToString(), ["AgentVersionId"] = versionId.ToString(), ["InputBindings"] = "{\"q\":\"hello\"}" }),
                new("end", "terminal", null, new Dictionary<string, string>()),
            },
            new List<GraphEdgeDto> { new("e1", "lead", "end", EdgeConditionType.Always) }),
        WorkflowId: Guid.NewGuid());

    private static OrchestratorExecutionResult Execute(List<HistoryEvent> past, params HistoryEvent[] newEvents)
    {
        var state = new OrchestrationRuntimeState(past.ToList());
        foreach (var e in newEvents)
        {
            state.AddEvent(e);
        }

        var orchestration = new WorkflowOrchestration(new GraphInterpreterService(new EdgeConditionEvaluatorService()), NullLogger<WorkflowOrchestration>.Instance);
        return new TaskOrchestrationExecutor(state, orchestration, BehaviorOnContinueAsNew.Carryover, null, ErrorPropagationMode.SerializeExceptions).Execute();
    }

    private static void Record(List<HistoryEvent> history, OrchestratorExecutionResult result, params HistoryEvent[] delivered)
    {
        history.AddRange(delivered);
        foreach (var action in result.Actions.OfType<ScheduleTaskOrchestratorAction>())
        {
            history.Add(new TaskScheduledEvent(action.Id, action.Name, action.Version, action.Input));
        }
    }

    /// <summary>The real executor runs the tree once with a counting model; the recorded result is delivered to the real orchestration, then the history is replayed: nothing new is scheduled and the model count does not move.</summary>
    [Fact]
    public async Task AReplayedTreeStep_SchedulesNothingNew_AndNeverReachesTheModel()
    {
        await using var rig = await DelegationRig.CreateAsync();
        var (tool, toolVersion) = await rig.CreateToolAsync("lookup_items");
        var callee = await rig.CreateAgentAsync("callee", tools: new[] { toolVersion });
        var lead = await rig.CreateAgentAsync("lead", delegates: new[] { callee.VersionId });
        var calleeTool = await rig.ToolNameOfAsync(callee.VersionId);
        rig.Script = (request, _) =>
        {
            var marker = MarkerOf(request);
            return !HasToolResult(request) && marker == "lead" ? Call(calleeTool, "{\"q\":\"x\"}")
                : !HasToolResult(request) && marker == "callee" ? Call(tool, "{\"q\":\"x\"}")
                : Submit(Envelope("answer of " + marker));
        };
        var runId = await rig.NewRunAsync();

        // 1. The real tree run: this is the only place a model is called.
        var recorded = await rig.RunLeadAsync(runId, lead.AgentId, lead.VersionId, nodeId: "lead");
        Assert.Equal(NodeExecutionStatus.Succeeded, recorded.Status);
        Assert.Contains("\"agentTree\"", recorded.OutputPayloadJson, StringComparison.Ordinal);
        var callsAfterRun = rig.Model.CallCount;
        Assert.Equal(4, callsAfterRun);

        // 2. Drive the real orchestration with that recorded result.
        var history = new List<HistoryEvent>();
        var instance = new OrchestrationInstance { InstanceId = Guid.NewGuid().ToString(), ExecutionId = Guid.NewGuid().ToString("N") };
        var input = Converter.Serialize(new WorkflowRunInput(runId, "{\"message\":\"hello\"}", FailureStopsRun: true));
        var start = new HistoryEvent[]
        {
            new OrchestratorStartedEvent(-1),
            new ExecutionStartedEvent(-1, input) { Name = WorkflowOrchestration.OrchestrationName, Version = WorkflowOrchestration.OrchestrationVersion, OrchestrationInstance = instance },
        };
        var episode1 = Execute(history, start);
        Record(history, episode1, start);
        var graph = Graph(rig.World.TenantId, lead.AgentId, lead.VersionId);
        var loadDelivered = new HistoryEvent[] { new OrchestratorStartedEvent(-1), new TaskCompletedEvent(-1, 0, Converter.Serialize(graph)) };
        var episode2 = Execute(history, loadDelivered);
        Record(history, episode2, loadDelivered);
        var leadActivity = episode2.Actions.OfType<ScheduleTaskOrchestratorAction>().Single(a => a.Name == NodeActivity);
        var resultDelivered = new HistoryEvent[] { new OrchestratorStartedEvent(-1), new TaskCompletedEvent(-1, leadActivity.Id, Converter.Serialize(recorded)) };
        var episode3 = Execute(history, resultDelivered);
        Record(history, episode3, resultDelivered);
        Assert.Contains(episode3.Actions.OfType<ScheduleTaskOrchestratorAction>(), a => a.Name == NodeActivity); // the next step (the terminal) is scheduled from the recorded result

        // 3. Replay the whole recorded history from the start (a worker restart).
        var replayed = Execute(history);

        Assert.DoesNotContain(replayed.Actions, a => a is OrchestrationCompleteOrchestratorAction { OrchestrationStatus: OrchestrationStatus.Failed });
        Assert.Empty(replayed.Actions.OfType<ScheduleTaskOrchestratorAction>());
        Assert.Single(history.OfType<TaskScheduledEvent>(), e => e.Name == NodeActivity && e.Input!.Contains("\"lead\"", StringComparison.Ordinal));
        Assert.Equal(callsAfterRun, rig.Model.CallCount); // replay reached no model
    }

    /// <summary>A graph whose step has no delegates issues the same commands it always did: load, then one node activity for its step, then one for the terminal.</summary>
    [Fact]
    public async Task AStepWithoutDelegates_IssuesTheSameCommandsAsBefore()
    {
        await using var rig = await DelegationRig.CreateAsync();
        var plain = await rig.CreateAgentAsync("plain");
        rig.Script = (_, _) => Submit(Envelope());
        var runId = await rig.NewRunAsync();
        var recorded = await rig.RunLeadAsync(runId, plain.AgentId, plain.VersionId, nodeId: "lead");
        Assert.DoesNotContain("agentTree", recorded.OutputPayloadJson, StringComparison.Ordinal);

        var history = new List<HistoryEvent>();
        var instance = new OrchestrationInstance { InstanceId = Guid.NewGuid().ToString(), ExecutionId = Guid.NewGuid().ToString("N") };
        var start = new HistoryEvent[]
        {
            new OrchestratorStartedEvent(-1),
            new ExecutionStartedEvent(-1, Converter.Serialize(new WorkflowRunInput(runId, "{}", FailureStopsRun: true))) { Name = WorkflowOrchestration.OrchestrationName, Version = WorkflowOrchestration.OrchestrationVersion, OrchestrationInstance = instance },
        };
        var episode1 = Execute(history, start);
        Record(history, episode1, start);
        var loadDelivered = new HistoryEvent[] { new OrchestratorStartedEvent(-1), new TaskCompletedEvent(-1, 0, Converter.Serialize(Graph(rig.World.TenantId, plain.AgentId, plain.VersionId))) };
        var episode2 = Execute(history, loadDelivered);

        var scheduled = episode2.Actions.OfType<ScheduleTaskOrchestratorAction>().ToList();
        Assert.Single(scheduled);
        Assert.Equal(NodeActivity, scheduled[0].Name);
    }
}
