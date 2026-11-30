// File: RunFailureReplayTests.cs
// Proves build-run-failure-status is replay safe. Each case runs a real scenario on the in-process Durable Task host
// (real orchestration, real activities, OwnerTest database), reads the finished instance's recorded history, and replays
// it with DTF's own TaskOrchestrationExecutor (the class the engine uses after a worker restart) at EVERY suspension
// point, then requires the replay to finish with exactly the output that was recorded. That stands in for a worker
// restart: the new orchestration object has no memory of the first run, only the history.
//   * flag false : a failing run started the old way (no FailureStopsRun) replays to the same old output (Completed).
//   * flag true  : a run that stopped on an unhandled failure replays to the same Failed output.
//   * for-each   : a step that fails in the middle of a loop body (handled by an OnFailure edge) replays to the same result,
//                  and so does a loop whose body failure is unhandled.
// The golden histories recorded by older builds are replayed by PreChangeHistoryReplayTests, which must keep passing.

namespace AgentPlatform.AgentRunner.Tests.ReplayTests;

using AgentPlatform.AgentRunner.Application.Services;
using AgentPlatform.AgentRunner.Infrastructure.Orchestration;
using AgentPlatform.AgentRunner.Tests.Integration;
using AgentPlatform.AgentRunner.Tests.TestSupport;

using DurableTask.Core;
using DurableTask.Core.Command;
using DurableTask.Core.History;

using Microsoft.Extensions.Logging.Abstractions;

using Newtonsoft.Json.Linq;

using Xunit;

using static AgentPlatform.AgentRunner.Tests.TestSupport.ControlFlowSeeding;

/// <summary>Replays histories recorded by this build, with the failure flag on and off.</summary>
public sealed class RunFailureReplayTests : IClassFixture<CancellationHostFixture>
{
    private static readonly TimeSpan RunTimeout = TimeSpan.FromSeconds(90);

    private static readonly HashSet<EventType> InputEvents = new()
    {
        EventType.OrchestratorStarted, EventType.TaskCompleted, EventType.TaskFailed, EventType.TimerFired,
        EventType.EventRaised, EventType.SubOrchestrationInstanceCompleted, EventType.SubOrchestrationInstanceFailed,
    };

    private readonly CancellationHostFixture _fx;

    /// <summary>Receives the shared host.</summary>
    public RunFailureReplayTests(CancellationHostFixture fixture) => _fx = fixture;

    /// <summary>Seeds a promoted workflow, runs it to the end and returns its recorded history and output.</summary>
    private async Task<(IList<HistoryEvent> History, string RecordedOutput)> RecordAsync(
        string start, IReadOnlyList<SqlTestSupport.GraphNodeSeed> nodes, IReadOnlyList<SqlTestSupport.GraphEdgeSeed> edges, string input, bool failureStopsRun)
    {
        Guid ver;
        await using (var connection = await SqlTestSupport.OpenConnectionAsync())
        {
            (_, ver) = await SeedWorkflowAsync(connection, _fx.TenantId, Guid.NewGuid(), start, nodes, edges, rows: _fx.Rows);
        }

        var runId = Guid.NewGuid();
        await _fx.Host.StartAsync(runId, ver, input, failureStopsRun: failureStopsRun);
        var outcome = await _fx.Host.WaitAsync(runId, RunTimeout);
        Assert.NotNull(outcome.RawOutput);
        return (Load(await _fx.Host.GetHistoryJsonAsync(runId)), outcome.RawOutput!);
    }

    /// <summary>Parses a history JSON the way the Gateway's parser and the replay fixtures do.</summary>
    private static IList<HistoryEvent> Load(string historyJson)
    {
        var events = new List<HistoryEvent>();
        foreach (var element in JArray.Parse(historyJson))
        {
            var eventType = (EventType)element.Value<int>("EventType");
            var clrType = eventType == EventType.ExecutionFailed ? typeof(ExecutionCompletedEvent)
                : typeof(HistoryEvent).Assembly.GetType($"DurableTask.Core.History.{eventType}Event")
                ?? throw new InvalidOperationException($"No history event class for {eventType}.");
            events.Add((HistoryEvent)element.ToObject(clrType)!);
        }

        return events;
    }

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

    /// <summary>Replays the recorded history at every suspension point and requires the recorded output each time.</summary>
    private static void AssertReplaysToRecordedOutput(IList<HistoryEvent> events, string recordedOutput, int minimumBoundaries)
    {
        var boundaries = Enumerable.Range(0, events.Count).Where(i => events[i].EventType == EventType.OrchestratorStarted && i > 0).ToList();
        Assert.True(boundaries.Count >= minimumBoundaries, $"expected at least {minimumBoundaries} episode boundaries, found {boundaries.Count}.");

        foreach (var i in boundaries)
        {
            var past = events.Take(i).ToList();
            var waiting = Execute(past, Array.Empty<HistoryEvent>());
            Assert.DoesNotContain(waiting.Actions, d => d is OrchestrationCompleteOrchestratorAction { OrchestrationStatus: OrchestrationStatus.Failed });

            var remaining = events.Skip(i).Where(e => InputEvents.Contains(e.EventType)).ToList();
            var complete = Execute(past, remaining).Actions.OfType<OrchestrationCompleteOrchestratorAction>().Last();

            Assert.True(complete.OrchestrationStatus == OrchestrationStatus.Completed, $"replay from boundary {i} ended {complete.OrchestrationStatus}: {complete.Result}");
            Assert.True(
                JToken.DeepEquals(JToken.Parse(recordedOutput), JToken.Parse(complete.Result)),
                $"replay from boundary {i} produced a different output.\nrecorded: {recordedOutput}\nreplayed: {complete.Result}");
        }
    }

    /// <summary>A failing run started the old way (flag false) replays to the same old output: Completed, no failed step.</summary>
    [Fact]
    public async Task FlagFalse_FailingRun_ReplaysUnchanged()
    {
        var (history, output) = await RecordAsync("read",
            new[] { N("read", "test.fail"), N("each", "test.echo"), N("end", "terminal") },
            new[] { E("read", "each", "Always"), E("each", "end") }, "{}", failureStopsRun: false);

        Assert.DoesNotContain("FailedNodeId\":\"", output);

        // The step after the failed one ran (the old Always-edge behaviour), so this cannot pass if the flag leaked.
        Assert.Contains(history.OfType<TaskScheduledEvent>(), e => e.Input is not null && e.Input.Contains("each"));
        AssertReplaysToRecordedOutput(history, output, minimumBoundaries: 3);
    }

    /// <summary>A run that stopped on an unhandled failure (flag true) replays to the same Failed output after a restart.</summary>
    [Fact]
    public async Task FlagTrue_StoppedRun_ReplaysToTheSameFailedOutput()
    {
        var (history, output) = await RecordAsync("a",
            new[] { N("a", "test.echo"), N("read", "test.fail"), N("each", "test.echo"), N("end", "terminal") },
            new[] { E("a", "read"), E("read", "each", "Always"), E("each", "end") }, "{}", failureStopsRun: true);

        Assert.Contains("\"FailedNodeId\":\"read\"", output);
        AssertReplaysToRecordedOutput(history, output, minimumBoundaries: 3);
    }

    /// <summary>A step that fails in the middle of a for-each body (handled by an OnFailure edge) replays to the same Completed output.</summary>
    [Fact]
    public async Task FlagTrue_HandledFailureInTheMiddleOfAForEach_Replays()
    {
        var (history, output) = await RecordAsync("loop",
            new[] { N("loop", "loop.foreach", ("Source", "input"), ("Path", "xs")), N("b", "test.fail"), N("fix", "test.echo"), N("after", "test.echo"), N("end", "terminal") },
            new[] { E("loop", "b", "OnSuccess"), E("b", "fix", "OnFailure"), E("fix", "loop", "Always"), E("loop", "after", "Always"), E("after", "end") },
            "{\"xs\":[1,2,3]}", failureStopsRun: true);

        Assert.DoesNotContain("\"FailedNodeId\":\"", output);
        AssertReplaysToRecordedOutput(history, output, minimumBoundaries: 5);
    }

    /// <summary>A for-each whose body failure is unhandled stops the run Failed at the loop, and the history replays to that same output.</summary>
    [Fact]
    public async Task FlagTrue_UnhandledFailureInAForEach_ReplaysToFailed()
    {
        var (history, output) = await RecordAsync("loop",
            new[] { N("loop", "loop.foreach", ("Source", "input"), ("Path", "xs")), N("ok", "test.echo"), N("b", "test.fail"), N("after", "test.echo"), N("end", "terminal") },
            new[] { E("loop", "ok", "OnSuccess"), E("ok", "b"), E("b", "loop", "Always"), E("loop", "after", "Always"), E("after", "end") },
            "{\"xs\":[1,2]}", failureStopsRun: true);

        Assert.Contains("\"FailedNodeId\":\"loop\"", output);
        AssertReplaysToRecordedOutput(history, output, minimumBoundaries: 3);
    }
}
