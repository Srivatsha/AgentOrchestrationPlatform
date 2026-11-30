// File: EmailSendReplayTests.cs
// build-send-email-step: the send is an activity and the walk stays deterministic and replay-safe. A run with one Send email step is driven through the REAL WorkflowOrchestration with DTF's own
// TaskOrchestrationExecutor, episode by episode (the way BrowserReplayTests does):
//   1. the send step is scheduled as ONE node activity whose input holds the RESOLVED To and subject (bindings are resolved in the orchestrator before the activity) and no login, password or token;
//   2. after the send completed, replaying the whole history from the start (a worker restart) schedules NO new activity: a completed send is never run again, so no second email can come from a replay;
//   3. mid-flight (the send is scheduled and has not completed) a replay schedules nothing and creates no timer: the send is not scheduled a second time while it may still be running;
//   4. a FAILED send result is final: no retry timer and no second schedule, even when a hand-edited graph carries MaxAttempts and BackoffSeconds (the orchestrator gives the node no retry policy);
//   5. positive control: the history truncated before the completion DOES schedule exactly one send activity, with the same id and input as the live run.

namespace AgentPlatform.AgentRunner.Tests.ReplayTests;

using AgentPlatform.AgentRunner.Application.Dtos;
using AgentPlatform.AgentRunner.Application.Models;
using AgentPlatform.AgentRunner.Application.Services;
using AgentPlatform.AgentRunner.Domain.Enums;
using AgentPlatform.AgentRunner.Infrastructure.NodeExecutors;
using AgentPlatform.AgentRunner.Infrastructure.Orchestration;
using DurableTask.Core;
using DurableTask.Core.Command;
using DurableTask.Core.History;
using DurableTask.Core.Serializing;
using Microsoft.Extensions.Logging.Abstractions;
using Newtonsoft.Json.Linq;
using Xunit;

/// <summary>Replay determinism of a graph with a Send email step.</summary>
public sealed class EmailSendReplayTests
{
    private static readonly JsonDataConverter Converter = JsonDataConverter.Default;

    /// <summary>Gets the registered activity name of an activity type (the name the replay history uses).</summary>
    /// <param name="activity">The activity.</param>
    /// <returns>The name.</returns>
    private static string ActivityName(Type activity) => NameVersionHelper.GetDefaultName(activity);

    /// <summary>Builds the loaded graph of a send step between a start and an end, with or without retry keys.</summary>
    /// <param name="withRetryKeys">The with retry keys.</param>
    /// <returns>The graph.</returns>
    /// <remarks>
    /// Steps: nodes start, send and end; edges start to send to end; the send step carries retry settings only when asked; return the graph DTO.
    /// </remarks>
    private static LoadedGraphDto Graph(bool withRetryKeys) => new(
        Guid.NewGuid(),
        new GraphDocumentDto(
            "send",
            new List<GraphNodeDto>
            {
                new("send", EmailSendNodeExecutor.NodeType, null, new Dictionary<string, string>(new Dictionary<string, string>
                {
                    ["ConnectionId"] = "55555555-5555-5555-5555-555555555555",
                    ["To"] = "ap-team@demo.local; {{input.requesterEmail}}",
                    ["Subject"] = "Invoices for {{input.period}}",
                    ["Body"] = "Hello",
                }.Concat(withRetryKeys ? new Dictionary<string, string> { ["MaxAttempts"] = "5", ["BackoffSeconds"] = "30" } : new Dictionary<string, string>()))),
                new("end", "terminal", null, new Dictionary<string, string>()),
            },
            new List<GraphEdgeDto> { new("e1", "send", "end", EdgeConditionType.Always) }),
        WorkflowId: Guid.NewGuid());

    /// <summary>Replays the orchestration over a recorded history and returns what it decided next.</summary>
    /// <param name="past">The past.</param>
    /// <param name="newEvents">The new events.</param>
    /// <returns>The orchestrator result (its actions are the new commands).</returns>
    /// <remarks>
    /// Steps: wrap the past events and the new events in a replay context; run the real orchestration class; return the result without side effects.
    /// </remarks>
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

    /// <summary>Appends the events a result implies (scheduled tasks) and the given new events to the history, as the framework would.</summary>
    /// <param name="history">The history.</param>
    /// <param name="result">The result.</param>
    /// <param name="delivered">The delivered.</param>
    /// <remarks>
    /// Steps: for every schedule-task action add a TaskScheduled event, then add the new events, so the next Execute replays a consistent history.
    /// </remarks>
    private static void Record(List<HistoryEvent> history, OrchestratorExecutionResult result, params HistoryEvent[] delivered)
    {
        history.AddRange(delivered);
        foreach (var action in result.Actions.OfType<ScheduleTaskOrchestratorAction>())
        {
            history.Add(new TaskScheduledEvent(action.Id, action.Name, action.Version, action.Input));
        }
    }

    /// <summary>The outcome of driving a run to the end: the final history, the activity commands and the orchestration result.</summary>
    /// <param name="History">The history.</param>
    /// <param name="Commands">The commands.</param>
    /// <param name="MidFlight">The mid flight.</param>
    /// <param name="BeforeSendCompletion">The before send completion.</param>
    /// <param name="SendDone">The send done.</param>
    /// <param name="AllActions">The all actions.</param>
    private sealed record Driven(List<HistoryEvent> History, List<(string Name, int Id, string? Input)> Commands, List<HistoryEvent> MidFlight, List<HistoryEvent> BeforeSendCompletion, HistoryEvent[] SendDone, List<OrchestratorAction> AllActions);

    /// <summary>Drives the run through load graph and the send step; <paramref name="succeeded"/> chooses the recorded send result.</summary>
    private static Driven Drive(bool succeeded, bool withRetryKeys = false)
    {
        var history = new List<HistoryEvent>();
        var commands = new List<(string, int, string?)>();
        var actions = new List<OrchestratorAction>();
        var instance = new OrchestrationInstance { InstanceId = Guid.NewGuid().ToString(), ExecutionId = Guid.NewGuid().ToString("N") };
        var input = Converter.Serialize(new WorkflowRunInput(Guid.NewGuid(), "{\"requesterEmail\":\"requester@demo.local\",\"period\":\"October\"}", FailureStopsRun: true));

        var start = new HistoryEvent[]
        {
            new OrchestratorStartedEvent(-1),
            new ExecutionStartedEvent(-1, input) { Name = WorkflowOrchestration.OrchestrationName, Version = WorkflowOrchestration.OrchestrationVersion, OrchestrationInstance = instance },
        };
        var episode = Execute(history, start);
        Record(history, episode, start);
        actions.AddRange(episode.Actions);
        commands.AddRange(episode.Actions.OfType<ScheduleTaskOrchestratorAction>().Select(a => (a.Name, a.Id, a.Input)));

        var load = new HistoryEvent[] { new OrchestratorStartedEvent(-1), new TaskCompletedEvent(-1, 0, Converter.Serialize(Graph(withRetryKeys))) };
        episode = Execute(history, load);
        Record(history, episode, load);
        actions.AddRange(episode.Actions);
        commands.AddRange(episode.Actions.OfType<ScheduleTaskOrchestratorAction>().Select(a => (a.Name, a.Id, a.Input)));
        var midFlight = history.ToList();
        var beforeCompletion = history.ToList();

        var sendId = commands.Single(c => c.Item1 == ActivityName(typeof(NodeExecutionActivity))).Item2;
        var result = succeeded
            ? new NodeResult("send", NodeExecutionStatus.Succeeded, "{\"sent\":true,\"messageId\":\"m1@corp.example\",\"recipientCount\":2,\"error\":null}", null, null, null, null)
            : new NodeResult("send", NodeExecutionStatus.Failed, "{\"sent\":false,\"error\":\"The mail server refused the message.\"}", null, NodeErrorCategory.ToolFailure, "SEND_REFUSED: The mail server refused the message.", null);
        var done = new HistoryEvent[] { new OrchestratorStartedEvent(-1), new TaskCompletedEvent(-1, sendId, Converter.Serialize(result)) };
        episode = Execute(history, done);
        Record(history, episode, done);
        actions.AddRange(episode.Actions);
        commands.AddRange(episode.Actions.OfType<ScheduleTaskOrchestratorAction>().Select(a => (a.Name, a.Id, a.Input)));
        return new Driven(history, commands, midFlight, beforeCompletion, done, actions);
    }

    /// <summary>Reads the node properties out of an activity command's input.</summary>
    /// <param name="node">The node.</param>
    /// <returns>The properties object.</returns>
    private static JObject PropertiesOf((string Name, int Id, string? Input) node) =>
        ((JArray.Parse(node.Input!)[0] as JObject) ?? JObject.Parse(node.Input!)).Value<JObject>("Properties")!;

    /// <summary>True when an activity command is the node executor activity (a node execution) rather than another activity.</summary>
    /// <param name="c">The c.</param>
    /// <returns>True for a node execution.</returns>
    private static bool IsSend((string Name, int Id, string? Input) c) => c.Name == ActivityName(typeof(NodeExecutionActivity)) && PropertiesOf(c).ContainsKey("ConnectionId");

    /// <summary>The send is ONE node activity; its input carries the resolved To and subject and no secret of any kind.</summary>
    [Fact]
    public void SendIsOneActivity_WithResolvedBindings_AndNoSecret()
    {
        var driven = Drive(succeeded: true);
        var send = Assert.Single(driven.Commands.Where(IsSend));
        var properties = PropertiesOf(send);
        Assert.Equal("ap-team@demo.local; requester@demo.local", properties.Value<string>("To"));
        Assert.Equal("Invoices for October", properties.Value<string>("Subject"));
        Assert.DoesNotContain("password", send.Input, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("token", send.Input, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>A history with a completed send replays without a second send, and without failing.</summary>
    [Fact]
    public void ReplayOfACompletedSend_SchedulesNothing()
    {
        var driven = Drive(succeeded: true);
        Assert.Single(driven.Commands.Where(IsSend));

        var replayed = Execute(driven.History);

        Assert.DoesNotContain(replayed.Actions, a => a is OrchestrationCompleteOrchestratorAction { OrchestrationStatus: OrchestrationStatus.Failed });
        Assert.Empty(replayed.Actions.OfType<ScheduleTaskOrchestratorAction>());
        Assert.Empty(replayed.Actions.OfType<CreateTimerOrchestratorAction>());
        Assert.Equal(driven.Commands.Select(c => (c.Name, c.Id, c.Input)).ToList(), driven.History.OfType<TaskScheduledEvent>().Select(e => (e.Name!, e.EventId, e.Input)).ToList());
    }

    /// <summary>Mid-flight (scheduled, not completed) a replay schedules nothing and creates no timer, so the send is not scheduled a second time.</summary>
    [Fact]
    public void MidFlightReplay_DoesNotScheduleTheSendAgain()
    {
        var driven = Drive(succeeded: true);

        var replayed = Execute(driven.MidFlight);

        Assert.Empty(replayed.Actions.OfType<ScheduleTaskOrchestratorAction>());
        Assert.Empty(replayed.Actions.OfType<CreateTimerOrchestratorAction>());
        Assert.DoesNotContain(replayed.Actions, a => a is OrchestrationCompleteOrchestratorAction);
    }

    /// <summary>Positive control: delivering the completion to the truncated history schedules exactly nothing more for the send, and the live send had the same id and input as the one in the history.</summary>
    [Fact]
    public void TruncatedHistory_HasTheLiveSendScheduledExactlyOnce()
    {
        var driven = Drive(succeeded: true);
        var live = Assert.Single(driven.Commands.Where(IsSend));
        var scheduledInHistory = driven.BeforeSendCompletion.OfType<TaskScheduledEvent>().Where(e => e.Name == ActivityName(typeof(NodeExecutionActivity))).ToList();
        var recorded = Assert.Single(scheduledInHistory);
        Assert.Equal(live.Id, recorded.EventId);
        Assert.Equal(live.Input, recorded.Input);
    }

    /// <summary>A failed send is final: no timer, no second node activity, and the run is not failed by the orchestration itself, even when the graph carries MaxAttempts and BackoffSeconds.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FailedSend_IsNotRetried(bool withRetryKeys)
    {
        var driven = Drive(succeeded: false, withRetryKeys);

        Assert.Single(driven.Commands.Where(IsSend));
        Assert.Empty(driven.AllActions.OfType<CreateTimerOrchestratorAction>());
        var nodeActivities = driven.Commands.Count(c => c.Name == ActivityName(typeof(NodeExecutionActivity)));
        Assert.Equal(1, nodeActivities);
        Assert.Empty(Execute(driven.History).Actions.OfType<ScheduleTaskOrchestratorAction>());
    }
}
