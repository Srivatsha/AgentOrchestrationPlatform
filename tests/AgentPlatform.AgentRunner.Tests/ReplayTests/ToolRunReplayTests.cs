// File: ToolRunReplayTests.cs
// build-run-tool-step: a tool.run node must keep the orchestration deterministic. The orchestrator only EVALUATES the node's Arguments lines
// (pure code in NodeBindings) and schedules the node activity; the catalog read and the connection call happen inside that activity.
// These tests drive the real WorkflowOrchestration through DTF's own TaskOrchestrationExecutor, episode by episode, and prove:
//   1. the node activity input carries the Arguments as the resolved JSON object (typed values), never the authored lines;
//   2. replaying the whole recorded history from the start issues no new command and does not fail (no NonDeterministicOrchestrationException);
//   3. two independent drives of the same history schedule the same activities with the same resolved properties.
// The history is built the way ResolveAssetsReplayTests builds it.

namespace AgentPlatform.AgentRunner.Tests.ReplayTests;

using AgentPlatform.AgentRunner.Application.Dtos;
using AgentPlatform.AgentRunner.Application.Models;
using AgentPlatform.AgentRunner.Application.Services;
using AgentPlatform.AgentRunner.Domain.Enums;
using AgentPlatform.AgentRunner.Infrastructure.Orchestration;
using DurableTask.Core;
using DurableTask.Core.Command;
using DurableTask.Core.History;
using DurableTask.Core.Serializing;
using Microsoft.Extensions.Logging.Abstractions;
using Newtonsoft.Json.Linq;
using Xunit;

/// <summary>Replay determinism of a graph with a tool.run node.</summary>
public sealed class ToolRunReplayTests
{
    private static readonly JsonDataConverter Converter = JsonDataConverter.Default;

    private static string ActivityName(Type activity) => NameVersionHelper.GetDefaultName(activity);

    /// <summary>A graph: start node "fetch" (tool.run with bound arguments) then a terminal.</summary>
    private static LoadedGraphDto Graph(Guid tenantId, Guid workflowId) => new(
        tenantId,
        new GraphDocumentDto(
            "fetch",
            new List<GraphNodeDto>
            {
                new("fetch", "tool.run", null, new Dictionary<string, string>
                {
                    ["ToolId"] = "11111111-1111-1111-1111-111111111111",
                    ["ToolVersionId"] = "22222222-2222-2222-2222-222222222222",
                    ["Arguments"] = "q = {{input.q}}\nlimit = {{input.limit}}\nstatus = open",
                }),
                new("end", "terminal", null, new Dictionary<string, string>()),
            },
            new List<GraphEdgeDto> { new("e1", "fetch", "end", EdgeConditionType.Always) }),
        WorkflowId: workflowId);

    /// <summary>One episode: replay the past, deliver the new events, return what the orchestration did next.</summary>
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

    /// <summary>Appends the delivered events plus the TaskScheduled events the engine records for the commands.</summary>
    private static void Record(List<HistoryEvent> history, OrchestratorExecutionResult result, params HistoryEvent[] delivered)
    {
        history.AddRange(delivered);
        foreach (var action in result.Actions.OfType<ScheduleTaskOrchestratorAction>())
        {
            history.Add(new TaskScheduledEvent(action.Id, action.Name, action.Version, action.Input));
        }
    }

    /// <summary>Runs the orchestration until the node activity is scheduled; returns the history and the scheduled commands.</summary>
    private static (List<HistoryEvent> History, List<(string Name, int Id, string? Input)> Commands) Drive(Guid tenantId, Guid workflowId, Guid instanceGuid)
    {
        var history = new List<HistoryEvent>();
        var commands = new List<(string, int, string?)>();
        var instance = new OrchestrationInstance { InstanceId = instanceGuid.ToString(), ExecutionId = Guid.NewGuid().ToString("N") };
        var input = Converter.Serialize(new WorkflowRunInput(Guid.NewGuid(), "{\"q\":\"abc\",\"limit\":25}"));

        var start = new HistoryEvent[]
        {
            new OrchestratorStartedEvent(-1),
            new ExecutionStartedEvent(-1, input) { Name = WorkflowOrchestration.OrchestrationName, Version = WorkflowOrchestration.OrchestrationVersion, OrchestrationInstance = instance },
        };
        var episode1 = Execute(history, start);
        Record(history, episode1, start);
        commands.AddRange(episode1.Actions.OfType<ScheduleTaskOrchestratorAction>().Select(a => (a.Name, a.Id, a.Input)));

        var loadDelivered = new HistoryEvent[] { new OrchestratorStartedEvent(-1), new TaskCompletedEvent(-1, 0, Converter.Serialize(Graph(tenantId, workflowId))) };
        var episode2 = Execute(history, loadDelivered);
        Record(history, episode2, loadDelivered);
        commands.AddRange(episode2.Actions.OfType<ScheduleTaskOrchestratorAction>().Select(a => (a.Name, a.Id, a.Input)));
        return (history, commands);
    }

    /// <summary>The Properties the scheduled node activity carries.</summary>
    private static JObject PropertiesOf((string Name, int Id, string? Input) node) =>
        ((JArray.Parse(node.Input!)[0] as JObject) ?? JObject.Parse(node.Input!)).Value<JObject>("Properties")!;

    /// <summary>The activity input holds the evaluated JSON object (typed), not the lines; the pins are untouched.</summary>
    [Fact]
    public void NodeActivityInput_CarriesTheResolvedArgumentsObject()
    {
        var (_, commands) = Drive(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());

        var node = commands.Single(c => c.Name == ActivityName(typeof(NodeExecutionActivity)));
        var properties = PropertiesOf(node);
        Assert.Equal("{\"q\":\"abc\",\"limit\":25,\"status\":\"open\"}", properties.Value<string>("Arguments"));
        Assert.Equal("22222222-2222-2222-2222-222222222222", properties.Value<string>("ToolVersionId"));
    }

    /// <summary>A worker restart (the whole history replayed as the past) issues no new command and does not diverge.</summary>
    [Fact]
    public void ReplayingTheRecordedHistory_IssuesNothingNew_AndDoesNotFail()
    {
        var (history, _) = Drive(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());

        var replayed = Execute(history);

        Assert.DoesNotContain(replayed.Actions, a => a is OrchestrationCompleteOrchestratorAction { OrchestrationStatus: OrchestrationStatus.Failed });
        Assert.Empty(replayed.Actions.OfType<ScheduleTaskOrchestratorAction>());
    }

    /// <summary>Two independent drives schedule the same activities with the same ids and the same resolved properties.</summary>
    [Fact]
    public void TwoDrives_ScheduleIdenticalCommands()
    {
        var tenant = Guid.NewGuid();
        var workflow = Guid.NewGuid();
        var (_, first) = Drive(tenant, workflow, Guid.NewGuid());
        var (_, second) = Drive(tenant, workflow, Guid.NewGuid());

        Assert.Equal(first.Select(c => (c.Name, c.Id)), second.Select(c => (c.Name, c.Id)));
        var a = first.Single(c => c.Name == ActivityName(typeof(NodeExecutionActivity)));
        var b = second.Single(c => c.Name == ActivityName(typeof(NodeExecutionActivity)));
        Assert.Equal(PropertiesOf(a).ToString(), PropertiesOf(b).ToString());
    }
}
