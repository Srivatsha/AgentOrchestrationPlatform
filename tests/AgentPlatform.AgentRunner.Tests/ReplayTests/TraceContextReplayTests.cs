// File: TraceContextReplayTests.cs
// Proves that carrying W3C trace context in the orchestration input (build-opentelemetry) does not break replay determinism, in both
// directions the deploy creates:
//   * OLD history, NEW code: the golden histories recorded before this field existed (PreChangeHistoryReplayTests replays them all) carry
//     no TraceParent/TraceState; this file re-checks one of them explicitly as the "no field" arm.
//   * NEW input, recorded history: the same recorded history with a TraceParent and TraceState added to the ExecutionStarted input (what
//     an instance started by this build looks like) replays at every episode boundary with no NonDeterministicOrchestrationException and
//     reaches the recorded end. The orchestrator copies the strings into activity inputs; DTF compares command names and order, never
//     inputs, so the extra values in the scheduled activity inputs must not matter - this test is what proves it.
// It also proves the orchestrator itself does not read Activity.Current: replaying with an unrelated ambient activity and with none
// produces identical commands.

namespace AgentPlatform.AgentRunner.Tests.ReplayTests;

using System.Diagnostics;
using AgentPlatform.AgentRunner.Application.Services;
using AgentPlatform.AgentRunner.Infrastructure.Orchestration;
using DurableTask.Core;
using DurableTask.Core.Command;
using DurableTask.Core.History;
using Microsoft.Extensions.Logging.Abstractions;
using Newtonsoft.Json.Linq;
using Xunit;

/// <summary>Replay of recorded histories with and without trace context in the input.</summary>
public sealed class TraceContextReplayTests
{
    private const string TraceParent = "00-0af7651916cd43dd8448eb211c80319c-b7ad6b7169203331-01";

    private static readonly HashSet<EventType> InputEvents = new()
    {
        EventType.OrchestratorStarted, EventType.TaskCompleted, EventType.TaskFailed, EventType.TimerFired,
        EventType.EventRaised, EventType.SubOrchestrationInstanceCompleted, EventType.SubOrchestrationInstanceFailed,
    };

    /// <summary>
    /// Loads a golden history fixture, optionally stamping trace context into the start input to model a run begun after tracing shipped.
    /// </summary>
    /// <remarks>
    /// Steps:
    /// 1. Read the JSON fixture and deserialize each event into its DurableTask history type (an ExecutionFailed record is read as a completed event).
    /// 2. When asked, add a traceparent and tracestate to the ExecutionStarted input.
    /// 3. Return the events.
    /// </remarks>
    private static IList<HistoryEvent> Load(string fixture, bool withTraceContext)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "ReplayTests", "GoldenHistories", fixture);
        var events = new List<HistoryEvent>();
        foreach (var element in JArray.Parse(File.ReadAllText(path)))
        {
            var eventType = (EventType)element.Value<int>("EventType");
            var clrType = eventType == EventType.ExecutionFailed ? typeof(ExecutionCompletedEvent)
                : typeof(HistoryEvent).Assembly.GetType($"DurableTask.Core.History.{eventType}Event")
                ?? throw new InvalidOperationException($"No history event class for {eventType}.");
            events.Add((HistoryEvent)element.ToObject(clrType)!);
        }

        if (withTraceContext)
        {
            var started = events.OfType<ExecutionStartedEvent>().First();
            var input = JObject.Parse(started.Input!);
            input["TraceParent"] = TraceParent;
            input["TraceState"] = "vendor=value";
            started.Input = input.ToString(Newtonsoft.Json.Formatting.None);
        }

        return events;
    }

    /// <summary>
    /// Runs the real workflow orchestration over a recorded past plus new events, as the DurableTask executor would on a replay.
    /// </summary>
    /// <remarks>
    /// Steps:
    /// 1. Build the runtime state from the past events and add the new ones.
    /// 2. Run the orchestration through the executor and return its actions.
    /// </remarks>
    private static OrchestratorExecutionResult Execute(IEnumerable<HistoryEvent> past, IEnumerable<HistoryEvent> newEvents)
    {
        var state = new OrchestrationRuntimeState(past.ToList());
        foreach (var e in newEvents)
        {
            state.AddEvent(e);
        }

        var orchestration = new WorkflowOrchestration(new GraphInterpreterService(new EdgeConditionEvaluatorService()), NullLogger<WorkflowOrchestration>.Instance);
        return new TaskOrchestrationExecutor(state, orchestration, BehaviorOnContinueAsNew.Carryover, null, ErrorPropagationMode.SerializeExceptions).Execute();
    }

    /// <summary>
    /// Replays a fixture from every decision-boundary and asserts it completes with the same final node as recorded.
    /// </summary>
    /// <remarks>
    /// Steps:
    /// 1. Load the fixture and find each later OrchestratorStarted boundary.
    /// 2. For each boundary replay the past alone and assert it does not fail (the nondeterminism check).
    /// 3. Replay the remaining input events and assert Completed with the recorded FinalNodeId.
    /// </remarks>
    private static void ReplayAtEveryBoundary(string fixture, bool withTraceContext)
    {
        var events = Load(fixture, withTraceContext);
        var recordedEnd = events.OfType<ExecutionCompletedEvent>().Single();
        var boundaries = Enumerable.Range(0, events.Count).Where(i => events[i].EventType == EventType.OrchestratorStarted && i > 0).ToList();
        Assert.True(boundaries.Count >= 3);

        foreach (var i in boundaries)
        {
            var past = events.Take(i).ToList();
            var waiting = Execute(past, Array.Empty<HistoryEvent>());
            Assert.DoesNotContain(waiting.Actions, d => d is OrchestrationCompleteOrchestratorAction { OrchestrationStatus: OrchestrationStatus.Failed });

            var remaining = events.Skip(i).Where(e => InputEvents.Contains(e.EventType)).ToList();
            var complete = Execute(past, remaining).Actions.OfType<OrchestrationCompleteOrchestratorAction>().Last();
            Assert.True(
                complete.OrchestrationStatus == OrchestrationStatus.Completed,
                $"{fixture} (trace context: {withTraceContext}) replayed from boundary {i} ended {complete.OrchestrationStatus}: {complete.Result}");
            Assert.Equal(JObject.Parse(recordedEnd.Result)["FinalNodeId"], JObject.Parse(complete.Result)["FinalNodeId"]);
        }
    }

    /// <summary>A history whose input has no trace context (the old shape) replays.</summary>
    [Theory]
    [InlineData("timer-wait.history.json")]
    [InlineData("approval-wait.history.json")]
    public void OldHistoryWithoutTraceContext_Replays(string fixture) => ReplayAtEveryBoundary(fixture, withTraceContext: false);

    /// <summary>A history whose input carries a TraceParent and TraceState (the new shape) replays at every boundary.</summary>
    [Theory]
    [InlineData("timer-wait.history.json")]
    [InlineData("approval-wait.history.json")]
    [InlineData("retry-backoff.history.json")]
    [InlineData("sub-workflow.history.json")]
    public void HistoryWithTraceContext_Replays(string fixture) => ReplayAtEveryBoundary(fixture, withTraceContext: true);

    /// <summary>The new input shape reaches the node activities: the first scheduled node activity's input carries the trace context strings.</summary>
    [Fact]
    public void TraceContext_IsCopiedIntoNodeActivityInputs()
    {
        var events = Load("timer-wait.history.json", withTraceContext: true);
        var firstBoundary = Enumerable.Range(1, events.Count - 1).First(i => events[i].EventType == EventType.OrchestratorStarted);
        var arriving = new List<HistoryEvent>();
        foreach (var e in events.Skip(firstBoundary).Where(e => InputEvents.Contains(e.EventType)))
        {
            arriving.Add(e);
            if (e.EventType == EventType.TaskCompleted)
            {
                break;
            }
        }

        // Past: only the first episode (which scheduled LoadGraph). New: the LoadGraph result, so the orchestrator now schedules node activities.
        var result = Execute(events.Take(firstBoundary), arriving);

        var scheduled = result.Actions.OfType<ScheduleTaskOrchestratorAction>().ToList();
        Assert.NotEmpty(scheduled);
        Assert.Contains(scheduled, a => a.Name.Contains("NodeExecutionActivity", StringComparison.Ordinal) && (a.Input ?? string.Empty).Contains(TraceParent, StringComparison.Ordinal));
    }

    /// <summary>The orchestrator does not depend on Activity.Current: the same history yields the same commands with an unrelated activity ambient.</summary>
    [Fact]
    public void Orchestrator_IgnoresAmbientActivity()
    {
        var events = Load("timer-wait.history.json", withTraceContext: true);
        var boundary = Enumerable.Range(1, events.Count - 1).Where(i => events[i].EventType == EventType.OrchestratorStarted).Skip(1).First();
        var past = events.Take(boundary).ToList();
        var remaining = events.Skip(boundary).Where(e => InputEvents.Contains(e.EventType)).ToList();

        var without = Execute(past, remaining);

        using var source = new ActivitySource("Test.Ambient");
        using var listener = new ActivityListener
        {
            ShouldListenTo = s => s.Name == "Test.Ambient",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
        };
        ActivitySource.AddActivityListener(listener);
        using var ambient = source.StartActivity("unrelated");
        Assert.NotNull(ambient);
        var with = Execute(past, remaining);

        Assert.Equal(
            without.Actions.Select(a => (a.GetType().Name, a.Id)).ToList(),
            with.Actions.Select(a => (a.GetType().Name, a.Id)).ToList());
    }
}
