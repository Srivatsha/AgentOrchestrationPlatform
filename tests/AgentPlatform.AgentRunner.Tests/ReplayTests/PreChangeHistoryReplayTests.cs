// File: PreChangeHistoryReplayTests.cs
// Proves that orchestration instances which were IN FLIGHT when run operations (cooperative cancel,
// section 22) deploys keep replaying under the new WorkflowOrchestration with no
// NonDeterministicOrchestrationException, and then reach their normal end.
//
// PROVENANCE OF THE FIXTURES (ReplayTests/GoldenHistories/*.history.json): real Durable Task history
// recorded by the PRE-CHANGE orchestration, i.e. master commit 43e10f4 (before any run-operations code).
// Each was captured by running that commit's own AgentPlatform.AgentRunner.Infrastructure
// WorkflowOrchestration, real SQL-backed DTF, through the master test project's InProcessDtfHost with
// the real node activities, and reading the finished instance's history with
// TaskHubClient.GetOrchestrationHistoryAsync. The source tree was exported with
// `git archive 43e10f4`, and the capture test is kept next to the fixtures as
// GoldenHistories/capture-harness.cs.txt (a text file so it is not compiled). Cases:
//   timer-wait      before -> wait.timer (3s durable timer) -> after -> terminal
//   approval-wait   approval.human (external-event wait, event raised after 4s) -> terminal
//   retry-backoff   a flaky node retried with a durable back-off (2 failures, then success)
//   sub-workflow    workflow.call parent (a DTF sub-orchestration) + the child's own history
// The recorded ExecutionStarted input is the old WorkflowRunInput shape (no CancellationAware), exactly what
// an in-flight instance carries after the deploy.
//
// HOW REPLAY IS DRIVEN: DTF's own TaskOrchestrationExecutor, the class the engine uses, over an
// OrchestrationRuntimeState built from the recorded events. For every point where the recorded run was
// suspended (each OrchestratorStarted episode boundary) the test does two things:
//   1. replays everything BEFORE that boundary as past history with no new event - the state an instance
//      that was in flight at the deploy is in - and requires it to replay without failing;
//   2. delivers the recorded remaining events (timer fired, event raised, activity results) as new
//      events and requires the orchestration to complete with the output the old code produced.
// A command sequence the new code did not issue in the same order would surface as a
// NonDeterministicOrchestrationException (or a failed completion) and fail the test.

namespace AgentPlatform.AgentRunner.Tests.ReplayTests;

using AgentPlatform.AgentRunner.Application.Services;
using AgentPlatform.AgentRunner.Infrastructure.Orchestration;

using DurableTask.Core;
using DurableTask.Core.Command;
using DurableTask.Core.History;


using Microsoft.Extensions.Logging.Abstractions;

using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

using Xunit;

/// <summary>Replays histories recorded by the pre-change orchestration under the new one.</summary>
public sealed class PreChangeHistoryReplayTests
{
    private static readonly HashSet<EventType> InputEvents = new()
    {
        EventType.OrchestratorStarted, EventType.TaskCompleted, EventType.TaskFailed, EventType.TimerFired,
        EventType.EventRaised, EventType.SubOrchestrationInstanceCompleted, EventType.SubOrchestrationInstanceFailed,
    };

    private static IList<HistoryEvent> Load(string fixture)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "ReplayTests", "GoldenHistories", fixture);
        var events = new List<HistoryEvent>();
        foreach (var element in JArray.Parse(File.ReadAllText(path)))
        {
            // The history JSON carries no type tag, only the numeric EventType, so pick the CLR type from it.
            var eventType = (EventType)element.Value<int>("EventType");
            var clrType = eventType == EventType.ExecutionFailed ? typeof(ExecutionCompletedEvent)
                : typeof(HistoryEvent).Assembly.GetType($"DurableTask.Core.History.{eventType}Event")
                ?? throw new InvalidOperationException($"No history event class for {eventType}.");
            events.Add((HistoryEvent)element.ToObject(clrType)!);
        }

        return events;
    }

    private static WorkflowOrchestration NewOrchestration() =>
        new(new GraphInterpreterService(new EdgeConditionEvaluatorService()), NullLogger<WorkflowOrchestration>.Instance);

    private static OrchestratorExecutionResult Execute(IEnumerable<HistoryEvent> past, IEnumerable<HistoryEvent> newEvents)
    {
        var state = new OrchestrationRuntimeState(past.ToList());
        foreach (var e in newEvents)
        {
            state.AddEvent(e);
        }

        var executor = new TaskOrchestrationExecutor(
            state, NewOrchestration(), BehaviorOnContinueAsNew.Carryover, null, ErrorPropagationMode.SerializeExceptions);
        return executor.Execute();
    }

    /// <summary>Replays one recorded history at every suspension point and checks it still ends the way the old code ended it.</summary>
    private static void ReplayAtEveryBoundary(string fixture, int minimumBoundaries)
    {
        var events = Load(fixture);
        var recordedEnd = events.OfType<ExecutionCompletedEvent>().Single();
        Assert.Equal(OrchestrationStatus.Completed, recordedEnd.OrchestrationStatus);

        var boundaries = Enumerable.Range(0, events.Count).Where(i => events[i].EventType == EventType.OrchestratorStarted && i > 0).ToList();
        Assert.True(boundaries.Count >= minimumBoundaries, $"{fixture}: expected at least {minimumBoundaries} episode boundaries, found {boundaries.Count}.");

        foreach (var i in boundaries)
        {
            var past = events.Take(i).ToList();

            // 1. The in-flight state at the deploy: replay the recorded past, deliver nothing.
            var waiting = Execute(past, Array.Empty<HistoryEvent>());
            Assert.DoesNotContain(waiting.Actions, d => d is OrchestrationCompleteOrchestratorAction { OrchestrationStatus: OrchestrationStatus.Failed });

            // 2. The recorded remaining input events arrive; the run must reach the recorded end.
            var remaining = events.Skip(i).Where(e => InputEvents.Contains(e.EventType)).ToList();
            var result = Execute(past, remaining);
            var complete = result.Actions.OfType<OrchestrationCompleteOrchestratorAction>().Last();

            Assert.True(
                complete.OrchestrationStatus == OrchestrationStatus.Completed,
                $"{fixture} replayed from boundary {i} ended {complete.OrchestrationStatus}: {complete.Result}");
            AssertSameOutcome(recordedEnd.Result, complete.Result, fixture, i);
        }
    }

    /// <summary>Compares the outcome fields; the new output has extra fields (Cancelled, CancelReason) the old one did not.</summary>
    private static void AssertSameOutcome(string expectedJson, string actualJson, string fixture, int boundary)
    {
        var expected = JObject.Parse(expectedJson);
        var actual = JObject.Parse(actualJson);
        foreach (var field in new[] { "FinalNodeId", "Succeeded", "OutputSummary", "OutputPayloadJson" })
        {
            Assert.True(
                JToken.DeepEquals(expected[field], actual[field]),
                $"{fixture} from boundary {boundary}: {field} was {expected[field]} when recorded, {actual[field]} on replay.");
        }

        Assert.False(actual.Value<bool?>("Cancelled") ?? false, $"{fixture} from boundary {boundary}: a run that was not cancelled replayed as cancelled.");
    }

    /// <summary>A run suspended on a durable timer replays and finishes.</summary>
    [Fact]
    public void TimerWait_RecordedByPreChangeCode_ReplaysAndCompletes() => ReplayAtEveryBoundary("timer-wait.history.json", minimumBoundaries: 3);

    /// <summary>A run suspended on an approval (external event) replays and finishes.</summary>
    [Fact]
    public void ApprovalWait_RecordedByPreChangeCode_ReplaysAndCompletes() => ReplayAtEveryBoundary("approval-wait.history.json", minimumBoundaries: 3);

    /// <summary>A run in a retry back-off replays and finishes.</summary>
    [Fact]
    public void RetryBackoff_RecordedByPreChangeCode_ReplaysAndCompletes() => ReplayAtEveryBoundary("retry-backoff.history.json", minimumBoundaries: 3);

    /// <summary>A parent suspended on a sub-orchestration replays and finishes.</summary>
    [Fact]
    public void SubWorkflowParent_RecordedByPreChangeCode_ReplaysAndCompletes() => ReplayAtEveryBoundary("sub-workflow.history.json", minimumBoundaries: 3);

    /// <summary>The sub-workflow's own (child) instance replays and finishes.</summary>
    [Fact]
    public void SubWorkflowChild_RecordedByPreChangeCode_ReplaysAndCompletes() => ReplayAtEveryBoundary("sub-workflow.child.history.json", minimumBoundaries: 2);

    /// <summary>Sanity check that the harness can fail: a history whose recorded command no longer matches is caught.</summary>
    [Fact]
    public void Harness_DetectsADivergedHistory()
    {
        var events = Load("timer-wait.history.json").ToList();
        var scheduled = events.OfType<TaskScheduledEvent>().First(e => e.EventId == 1);
        scheduled.Name = "SomeOtherActivity";
        var past = events.Take(events.FindLastIndex(e => e.EventType == EventType.OrchestratorStarted)).ToList();
        var remaining = events.Skip(past.Count).Where(e => InputEvents.Contains(e.EventType)).ToList();

        var complete = Execute(past, remaining).Actions.OfType<OrchestrationCompleteOrchestratorAction>().LastOrDefault();

        Assert.True(complete is null || complete.OrchestrationStatus == OrchestrationStatus.Failed, "A diverged history must not replay cleanly.");
    }
}
