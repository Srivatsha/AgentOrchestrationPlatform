// File: BrowserReplayTests.cs
// build-browser-engine, BE-C54: browser actions never run in orchestration code and are never repeated by a replay. A run with two browser steps (tool.run nodes on browser
// tools: open the browser, then click) is driven through the REAL WorkflowOrchestration with DTF's own TaskOrchestrationExecutor, episode by episode:
//   1. the activity input of each browser step holds only ids and the authored arguments (no session state, no page data, no engine object): the session handle reaches the
//      later step as an argument value the author wired from the earlier step's output, an id and nothing more;
//   2. after both steps completed, replaying the whole recorded history from the start (a worker restart) schedules NO new activity: a completed browser step is never run again,
//      so the only place a browser action can run (the activity) is not reached by a replay;
//   3. the orchestration is built with no engine at all: nothing in this test constructs a Browser engine, and the orchestration type has no dependency that could;
//   4. (review 1) the "schedules nothing" result is not vacuous: a history truncated before the click completion DOES schedule exactly one node activity, with the same id and
//      input as the live run; the actions of the live run equal the TaskScheduled events recorded; and a mid-flight history (click scheduled, not completed) schedules no duplicate.
// The history is built the way ToolRunReplayTests builds it.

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

/// <summary>Replay determinism of a graph with two browser steps.</summary>
public sealed class BrowserReplayTests
{
    private static readonly JsonDataConverter Converter = JsonDataConverter.Default;

    /// <summary>Gets the name DTF registers an activity type under.</summary>
    private static string ActivityName(Type activity) => NameVersionHelper.GetDefaultName(activity);

    /// <summary>A graph: tool.run "open" (open_browser tool), tool.run "click" (click tool, arguments wired from the open step's output), then a terminal.</summary>
    private static LoadedGraphDto Graph() => new(
        Guid.NewGuid(),
        new GraphDocumentDto(
            "open",
            new List<GraphNodeDto>
            {
                new("open", "tool.run", null, new Dictionary<string, string>
                {
                    ["ToolId"] = "11111111-1111-1111-1111-111111111111",
                    ["ToolVersionId"] = "22222222-2222-2222-2222-222222222222",
                    ["Arguments"] = "url = http://allowed.test:7801/form",
                }),
                new("click", "tool.run", null, new Dictionary<string, string>
                {
                    ["ToolId"] = "33333333-3333-3333-3333-333333333333",
                    ["ToolVersionId"] = "44444444-4444-4444-4444-444444444444",
                    ["Arguments"] = "sessionId = {{nodes.open.output.sessionId}}\ntarget = {\"strictSelector\":\"#count\"}",
                }),
                new("end", "terminal", null, new Dictionary<string, string>()),
            },
            new List<GraphEdgeDto> { new("e1", "open", "click", EdgeConditionType.Always), new("e2", "click", "end", EdgeConditionType.Always) }),
        WorkflowId: Guid.NewGuid());

    /// <summary>Runs one orchestration episode over a past history plus newly delivered events and returns what the orchestration decided.</summary>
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

    /// <summary>Appends the delivered events and a TaskScheduled event for every activity the episode scheduled, the way DTF records an episode.</summary>
    private static void Record(List<HistoryEvent> history, OrchestratorExecutionResult result, params HistoryEvent[] delivered)
    {
        history.AddRange(delivered);
        foreach (var action in result.Actions.OfType<ScheduleTaskOrchestratorAction>())
        {
            history.Add(new TaskScheduledEvent(action.Id, action.Name, action.Version, action.Input));
        }
    }

    /// <summary>Serializes a succeeded node result with the given output.</summary>
    private static string Succeeded(string nodeId, string outputJson) =>
        Converter.Serialize(new NodeResult(nodeId, NodeExecutionStatus.Succeeded, outputJson, null, null, null, null));

    /// <summary>What a driven run leaves behind: its history, every scheduled command, and snapshots of the history before the open completion and while the click is in flight.</summary>
    private sealed record Driven(List<HistoryEvent> History, List<(string Name, int Id, string? Input)> Commands, List<HistoryEvent> BeforeOpenCompletion, List<HistoryEvent> MidFlight, HistoryEvent[] OpenDone);

    /// <summary>Drives the run through load graph, the open step and the click step; returns the history, every scheduled command and the two snapshots.</summary>
    private static Driven Drive()
    {
        var history = new List<HistoryEvent>();
        var commands = new List<(string, int, string?)>();
        var instance = new OrchestrationInstance { InstanceId = Guid.NewGuid().ToString(), ExecutionId = Guid.NewGuid().ToString("N") };
        var input = Converter.Serialize(new WorkflowRunInput(Guid.NewGuid(), "{}"));

        var start = new HistoryEvent[]
        {
            new OrchestratorStartedEvent(-1),
            new ExecutionStartedEvent(-1, input) { Name = WorkflowOrchestration.OrchestrationName, Version = WorkflowOrchestration.OrchestrationVersion, OrchestrationInstance = instance },
        };
        var episode = Execute(history, start);
        Record(history, episode, start);
        commands.AddRange(episode.Actions.OfType<ScheduleTaskOrchestratorAction>().Select(a => (a.Name, a.Id, a.Input)));

        var load = new HistoryEvent[] { new OrchestratorStartedEvent(-1), new TaskCompletedEvent(-1, 0, Converter.Serialize(Graph())) };
        episode = Execute(history, load);
        Record(history, episode, load);
        commands.AddRange(episode.Actions.OfType<ScheduleTaskOrchestratorAction>().Select(a => (a.Name, a.Id, a.Input)));

        var beforeOpenCompletion = history.ToList();
        var openId = commands.Single(c => c.Item1 == ActivityName(typeof(NodeExecutionActivity))).Item2;
        var openDone = new HistoryEvent[] { new OrchestratorStartedEvent(-1), new TaskCompletedEvent(-1, openId, Succeeded("open", "{\"sessionId\":\"bs_AAAAAAAAAAAAAAAAAAAAAA\"}")) };
        episode = Execute(history, openDone);
        Record(history, episode, openDone);
        commands.AddRange(episode.Actions.OfType<ScheduleTaskOrchestratorAction>().Select(a => (a.Name, a.Id, a.Input)));
        var midFlight = history.ToList(); // the click is scheduled and not completed

        var clickId = commands.Where(c => c.Item1 == ActivityName(typeof(NodeExecutionActivity))).Select(c => c.Item2).Last();
        var clickDone = new HistoryEvent[] { new OrchestratorStartedEvent(-1), new TaskCompletedEvent(-1, clickId, Succeeded("click", "{\"succeeded\":true}")) };
        episode = Execute(history, clickDone);
        Record(history, episode, clickDone);
        commands.AddRange(episode.Actions.OfType<ScheduleTaskOrchestratorAction>().Select(a => (a.Name, a.Id, a.Input)));
        return new Driven(history, commands, beforeOpenCompletion, midFlight, openDone);
    }

    /// <summary>Reads the node properties out of the input of a scheduled node activity.</summary>
    private static JObject PropertiesOf((string Name, int Id, string? Input) node) =>
        ((JArray.Parse(node.Input!)[0] as JObject) ?? JObject.Parse(node.Input!)).Value<JObject>("Properties")!;

    /// <summary>BE-C54: both browser steps are scheduled as node ACTIVITIES; their inputs hold ids and arguments only, the session handle travelling as a plain argument value.</summary>
    [Fact]
    public void BrowserStepsAreActivitiesCarryingOnlyIdsAndArguments()
    {
        var commands = Drive().Commands;
        var nodes = commands.Where(c => c.Name == ActivityName(typeof(NodeExecutionActivity)) && PropertiesOf(c).ContainsKey("ToolVersionId")).ToList();
        Assert.True(nodes.Count == 2, string.Join(" | ", commands.Select(c => c.Name + "#" + c.Id + ":" + (c.Input ?? string.Empty).Substring(0, Math.Min(300, (c.Input ?? string.Empty).Length)))));
        Assert.Equal("url = http://allowed.test:7801/form", PropertiesOf(nodes[0]).Value<string>("Arguments")); // no binding in this step: the authored lines are carried untouched
        Assert.Equal("bs_AAAAAAAAAAAAAAAAAAAAAA", JObject.Parse(PropertiesOf(nodes[1]).Value<string>("Arguments")!).Value<string>("sessionId"));
        foreach (var node in nodes)
        {
            Assert.DoesNotContain("Playwright", node.Input);
            Assert.DoesNotContain("Chromium", node.Input);
        }
    }

    /// <summary>BE-C54: after two completed browser steps a replay of the whole history schedules nothing, so no browser action is repeated, and the run does not diverge.</summary>
    [Fact]
    public void ReplayDoesNotRepeatBrowserActions()
    {
        var driven = Drive();
        var (history, commands) = (driven.History, driven.Commands);
        var scheduledBefore = commands.Count(c => c.Name == ActivityName(typeof(NodeExecutionActivity)) && PropertiesOf(c).ContainsKey("ToolVersionId"));
        Assert.Equal(2, scheduledBefore);

        var replayed = Execute(history);

        Assert.DoesNotContain(replayed.Actions, a => a is OrchestrationCompleteOrchestratorAction { OrchestrationStatus: OrchestrationStatus.Failed });
        Assert.DoesNotContain(replayed.Actions.OfType<ScheduleTaskOrchestratorAction>(), a => a.Name == ActivityName(typeof(NodeExecutionActivity)));
        Assert.Empty(replayed.Actions.OfType<ScheduleTaskOrchestratorAction>().Where(a => a.Name == ActivityName(typeof(LoadGraphActivity))));
    }

    /// <summary>Tells whether a scheduled command is the node activity of a tool step.</summary>
    private static bool IsToolNode((string Name, int Id, string? Input) c) => c.Name == ActivityName(typeof(NodeExecutionActivity)) && PropertiesOf(c).ContainsKey("ToolVersionId");

    /// <summary>Positive control: with the history truncated before the click completion, delivering that completion DOES schedule exactly one node activity for the click, with the same id and input as the live run (so "a full replay schedules nothing" is a real result).</summary>
    [Fact]
    public void TruncatedHistorySchedulesTheClickExactlyOnceWithTheLiveIdAndInput()
    {
        var driven = Drive();
        var liveClick = driven.Commands.Where(IsToolNode).Last();

        var resumed = Execute(driven.BeforeOpenCompletion, driven.OpenDone);

        var scheduled = resumed.Actions.OfType<ScheduleTaskOrchestratorAction>().Where(a => a.Name == ActivityName(typeof(NodeExecutionActivity))).ToList();
        var only = Assert.Single(scheduled);
        Assert.Equal(liveClick.Id, only.Id);
        Assert.Equal(liveClick.Input, only.Input);
    }

    /// <summary>The actions of the live run are exactly the TaskScheduled events recorded in the history, and replaying that history emits none of them again.</summary>
    [Fact]
    public void LiveActionsEqualTheRecordedSchedulesAndReplayEmitsNone()
    {
        var driven = Drive();

        var recorded = driven.History.OfType<TaskScheduledEvent>().Select(e => (e.Name, e.EventId, e.Input)).ToList();
        Assert.Equal(driven.Commands.Select(c => (c.Name, c.Id, c.Input)).ToList(), recorded);

        var replayed = Execute(driven.History).Actions.OfType<ScheduleTaskOrchestratorAction>().Select(a => (a.Name, a.Id, a.Input)).ToList();
        Assert.Empty(replayed);
    }

    /// <summary>Mid-flight: the click is scheduled and has not completed; replaying that history (a worker restart) schedules nothing and does not fail, so the click is not scheduled a second time while it may still be running.</summary>
    [Fact]
    public void MidFlightReplayDoesNotScheduleTheClickAgain()
    {
        var driven = Drive();
        Assert.Equal(2, driven.Commands.Count(IsToolNode)); // control: the click is in the history as scheduled

        var replayed = Execute(driven.MidFlight);

        Assert.Empty(replayed.Actions.OfType<ScheduleTaskOrchestratorAction>());
        Assert.DoesNotContain(replayed.Actions, a => a is OrchestrationCompleteOrchestratorAction);
    }
}
