// File: RouterReplayTests.cs
// build-router-step (17.1a): a Router must keep the orchestration deterministic and must never call the model again on replay. The model is called only inside the router's ACTIVITY; the
// orchestrator reads that activity's RECORDED result (the chosen line) and follows the edge the line is drawn on. These tests drive the real WorkflowOrchestration through DTF's own
// TaskOrchestrationExecutor, episode by episode (the same way ToolRunReplayTests does), with a hand-built history, and prove:
//   1. the recorded line decides the next step: each of three recorded lines schedules exactly its own target and nothing else;
//   2. replaying the whole recorded history from the start (a worker restart) issues no new command, schedules no second router activity, and does not fail, so the model is never reached
//      (the only thing that can call it is a router activity, and none is scheduled);
//   3. two independent drives schedule identical commands (determinism);
//   4. a recorded line that is not drawn on the node (cannot happen for a published graph) fails the step instead of guessing a route;
//   5. a graph WITHOUT a Router is untouched: its orchestration issues exactly the commands it did before (the versioning guarantee; the pre-change golden histories are replayed by PreChangeHistoryReplayTests).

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

/// <summary>Replay determinism of a graph with a Router node.</summary>
public sealed class RouterReplayTests
{
    private static readonly JsonDataConverter Converter = JsonDataConverter.Default;

    private static string ActivityName(Type activity) => NameVersionHelper.GetDefaultName(activity);

    private static readonly string NodeActivity = ActivityName(typeof(NodeExecutionActivity));

    /// <summary>The Lines property: three lines, each drawn on its own edge.</summary>
    private const string Lines = "[{\"edgeId\":\"e-a\",\"name\":\"a\",\"description\":\"A.\"},{\"edgeId\":\"e-b\",\"name\":\"b\",\"description\":\"B.\"},{\"edgeId\":\"e-c\",\"name\":\"c\",\"description\":\"C.\"}]";

    /// <summary>A graph: start node "route" (a Router with three lines) then one terminal per line.</summary>
    private static LoadedGraphDto RouterGraph(Guid tenantId, Guid workflowId) => new(
        tenantId,
        new GraphDocumentDto(
            "route",
            new List<GraphNodeDto>
            {
                new("route", "agent.router", null, new Dictionary<string, string>
                {
                    ["AgentId"] = "11111111-1111-1111-1111-111111111111",
                    ["AgentVersionId"] = "22222222-2222-2222-2222-222222222222",
                    ["TaskInput"] = "{{input.message}}",
                    ["Lines"] = Lines,
                    ["FallbackLine"] = "c",
                }),
                new("a", "terminal", null, new Dictionary<string, string>()),
                new("b", "terminal", null, new Dictionary<string, string>()),
                new("c", "terminal", null, new Dictionary<string, string>()),
            },
            new List<GraphEdgeDto>
            {
                new("e-a", "route", "a", EdgeConditionType.Always),
                new("e-b", "route", "b", EdgeConditionType.Always),
                new("e-c", "route", "c", EdgeConditionType.Always),
            }),
        WorkflowId: workflowId);

    /// <summary>A graph without a Router: one terminal. Used to show such a graph issues the same commands as ever.</summary>
    private static LoadedGraphDto PlainGraph(Guid tenantId, Guid workflowId) => new(
        tenantId,
        new GraphDocumentDto("end", new List<GraphNodeDto> { new("end", "terminal", null, new Dictionary<string, string>()) }, new List<GraphEdgeDto>()),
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

    private static List<(string Name, int Id, string? Input)> Scheduled(OrchestratorExecutionResult result) =>
        result.Actions.OfType<ScheduleTaskOrchestratorAction>().Select(a => (a.Name, a.Id, a.Input)).ToList();

    /// <summary>The node id a scheduled node activity carries.</summary>
    private static string NodeIdOf((string Name, int Id, string? Input) node) =>
        ((JArray.Parse(node.Input!)[0] as JObject) ?? JObject.Parse(node.Input!)).Value<string>("NodeId")!;

    /// <summary>Drives the run until the router's activity is scheduled, then delivers its recorded result.</summary>
    /// <param name="graph">The graph the load activity returns.</param>
    /// <param name="recordedOutputJson">The router's recorded output (its OutputPayloadJson), or null to stop before delivering it.</param>
    /// <returns>The history, every command issued, the commands issued after the router's result was delivered, and the router activity id.</returns>
    private static (List<HistoryEvent> History, List<(string Name, int Id, string? Input)> Commands, List<(string Name, int Id, string? Input)> After, int RouterActivityId) Drive(LoadedGraphDto graph, string? recordedOutputJson)
    {
        var history = new List<HistoryEvent>();
        var commands = new List<(string, int, string?)>();
        var instance = new OrchestrationInstance { InstanceId = Guid.NewGuid().ToString(), ExecutionId = Guid.NewGuid().ToString("N") };
        var input = Converter.Serialize(new WorkflowRunInput(Guid.NewGuid(), "{\"message\":\"hello\"}", FailureStopsRun: true));
        var start = new HistoryEvent[]
        {
            new OrchestratorStartedEvent(-1),
            new ExecutionStartedEvent(-1, input) { Name = WorkflowOrchestration.OrchestrationName, Version = WorkflowOrchestration.OrchestrationVersion, OrchestrationInstance = instance },
        };
        var episode1 = Execute(history, start);
        Record(history, episode1, start);
        commands.AddRange(Scheduled(episode1));

        var loadDelivered = new HistoryEvent[] { new OrchestratorStartedEvent(-1), new TaskCompletedEvent(-1, 0, Converter.Serialize(graph)) };
        var episode2 = Execute(history, loadDelivered);
        Record(history, episode2, loadDelivered);
        var afterLoad = Scheduled(episode2);
        commands.AddRange(afterLoad);

        var routerId = afterLoad.Where(c => c.Name == NodeActivity).Select(c => c.Id).DefaultIfEmpty(-1).First();
        var after = new List<(string, int, string?)>();
        if (recordedOutputJson is not null && routerId >= 0)
        {
            var result = NodeResult.Succeeded("route", recordedOutputJson, "Took a line.");
            var delivered = new HistoryEvent[] { new OrchestratorStartedEvent(-1), new TaskCompletedEvent(-1, routerId, Converter.Serialize(result)) };
            var episode3 = Execute(history, delivered);
            Record(history, episode3, delivered);
            RouterEpisode = episode3;
            after.AddRange(Scheduled(episode3));
            commands.AddRange(after);
        }

        return (history, commands, after, routerId);
    }

    /// <summary>The orchestration's answer to the episode that delivered the router's recorded result (set by Drive; one thread per test).</summary>
    [ThreadStatic]
    private static OrchestratorExecutionResult? RouterEpisode;

    private static string Decision(string line) => "{\"line\":\"" + line + "\",\"reason\":\"why\",\"fallback\":false,\"cause\":\"\"}";

    /// <summary>Each recorded line schedules exactly its own target node, and only that.</summary>
    [Theory]
    [InlineData("a")]
    [InlineData("b")]
    [InlineData("c")]
    public void RecordedLine_DecidesTheNextStep(string line)
    {
        var (_, commands, after, _) = Drive(RouterGraph(Guid.NewGuid(), Guid.NewGuid()), Decision(line));

        var next = Assert.Single(after.Where(c => c.Name == NodeActivity));
        Assert.Equal(line, NodeIdOf(next));
        Assert.Single(commands, c => c.Name == NodeActivity && NodeIdOf(c) == "route");
    }

    /// <summary>A worker restart (the whole history replayed as the past) issues no new command, schedules no second router activity and does not diverge.</summary>
    [Fact]
    public void ReplayingTheRecordedHistory_IssuesNothingNew_AndNeverSchedulesTheRouterAgain()
    {
        var (history, commands, _, _) = Drive(RouterGraph(Guid.NewGuid(), Guid.NewGuid()), Decision("b"));

        var replayed = Execute(history);

        Assert.DoesNotContain(replayed.Actions, a => a is OrchestrationCompleteOrchestratorAction { OrchestrationStatus: OrchestrationStatus.Failed });
        Assert.Empty(replayed.Actions.OfType<ScheduleTaskOrchestratorAction>());
        Assert.Single(commands, c => c.Name == NodeActivity && NodeIdOf(c) == "route");
        Assert.Single(history.OfType<TaskScheduledEvent>(), e => e.Name == NodeActivity && NodeIdOf((e.Name!, e.EventId, e.Input)) == "route");
    }

    /// <summary>Two independent drives of the same graph and recorded decision schedule the same commands.</summary>
    [Fact]
    public void TwoDrives_ScheduleIdenticalCommands()
    {
        var tenant = Guid.NewGuid();
        var workflow = Guid.NewGuid();
        var first = Drive(RouterGraph(tenant, workflow), Decision("c")).Commands;
        var second = Drive(RouterGraph(tenant, workflow), Decision("c")).Commands;

        Assert.Equal(first.Select(c => (c.Name, c.Id)), second.Select(c => (c.Name, c.Id)));
        Assert.Equal(first.Where(c => c.Name == NodeActivity).Select(NodeIdOf), second.Where(c => c.Name == NodeActivity).Select(NodeIdOf));
    }

    /// <summary>A recorded line that is not drawn on the node fails the step with a Validation message: no route is guessed and no later node is scheduled; the run ends Failed.</summary>
    [Fact]
    public void RecordedLineNotDrawn_FailsTheStep_AndSchedulesNothingMore()
    {
        var (history, _, after, _) = Drive(RouterGraph(Guid.NewGuid(), Guid.NewGuid()), Decision("zzz"));

        Assert.DoesNotContain(after, c => c.Name == NodeActivity);
        Assert.Single(history.OfType<TaskScheduledEvent>(), e => e.Name == NodeActivity);
        // The failure is recorded as the run's outcome (a RecordRunEnd activity carrying the Validation message) or as a Failed completion, never as a further node.
        var text = string.Join(' ', RouterEpisode!.Actions.OfType<ScheduleTaskOrchestratorAction>().Select(a => a.Input)
            .Concat(RouterEpisode.Actions.OfType<OrchestrationCompleteOrchestratorAction>().Select(a => a.Result + a.Details)));
        Assert.Contains("not drawn on it", text, StringComparison.Ordinal);
    }

    /// <summary>A drawn recorded line, once its target step finishes, ends the run without a failure and without the not-drawn message (the Completed end state is proven in RouterDtfTests on the real engine).</summary>
    [Fact]
    public void RecordedLineDrawn_DoesNotFail_AfterTheTargetStepIsDelivered()
    {
        var (history, _, after, _) = Drive(RouterGraph(Guid.NewGuid(), Guid.NewGuid()), Decision("a"));
        var next = Assert.Single(after.Where(c => c.Name == NodeActivity));
        var delivered = new HistoryEvent[] { new OrchestratorStartedEvent(-1), new TaskCompletedEvent(-1, next.Id, Converter.Serialize(NodeResult.Succeeded("a", "{}", "done"))) };
        var finish = Execute(history, delivered);

        Assert.DoesNotContain(finish.Actions, a => a is OrchestrationCompleteOrchestratorAction { OrchestrationStatus: OrchestrationStatus.Failed });
        var text = string.Join(' ', finish.Actions.OfType<ScheduleTaskOrchestratorAction>().Select(a => a.Input));
        Assert.DoesNotContain("not drawn on it", text, StringComparison.Ordinal);
    }

    /// <summary>A graph with no Router issues the same commands it always did: load the graph, run its one node. This test only shows the plain shape; the versioning guarantee for existing workflows rests on PreChangeHistoryReplayTests, which replays the pre-change golden histories.</summary>
    [Fact]
    public void AGraphWithoutARouter_IsUnchanged()
    {
        var (_, commands, _, _) = Drive(PlainGraph(Guid.NewGuid(), Guid.NewGuid()), null);

        var activityNames = commands.Select(c => c.Name).ToList();
        Assert.Contains(ActivityName(typeof(LoadGraphActivity)), activityNames);
        Assert.Single(activityNames, n => n == NodeActivity);
        Assert.Equal("end", NodeIdOf(commands.Single(c => c.Name == NodeActivity)));
    }
}
