// File: ResolveAssetsReplayTests.cs
// build-asset-secrets: AssetBindingValue gained an optional trailing IsSecret field. These tests prove the
// change is replay-safe and that the orchestration never branches on it.
//
//   1. OLD SHAPE: a history whose ResolveAssetsActivity result was recorded BEFORE the field existed (no
//      "IsSecret" in the JSON) replays under the new code with no NonDeterministicOrchestrationException,
//      and the node activity it schedules carries the same resolved properties.
//   2. NEW SHAPE: the same history with "IsSecret": true recorded in the result issues exactly the same DTF
//      commands (same activity names, ids and inputs) as the old shape - the flag changes nothing the
//      orchestration does.
//   3. ROUND TRIP: IsSecret survives DTF's own data converter in both directions, and a missing field reads false.
//
// HOW THE HISTORY IS BUILT: the orchestration is driven episode by episode through DTF's own
// TaskOrchestrationExecutor (the class the engine uses): each episode's scheduled-task commands are turned
// into the TaskScheduled events the engine would record, then the recorded results are delivered. The
// ResolveAssets result JSON is written by hand for the old shape, because that is exactly what a history
// recorded by the previous build contains. After the last episode the whole history is replayed from the
// start as pure past with nothing new, which is what a worker restart does.

namespace AgentPlatform.AgentRunner.Tests.ReplayTests;

using AgentPlatform.AgentRunner.Application.Bindings;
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

/// <summary>Replay and serialization tests for the IsSecret field on the recorded asset lookup result.</summary>
public sealed class ResolveAssetsReplayTests
{
    private const string SecretValue = "s3cr3t-token-VALUE";

    private static readonly JsonDataConverter Converter = JsonDataConverter.Default;

    private static string ActivityName(Type activity) => NameVersionHelper.GetDefaultName(activity);

    /// <summary>A graph: start node "call" (toolkit.http bound to the asset) then a terminal.</summary>
    private static LoadedGraphDto Graph() => new(
        Guid.NewGuid(),
        new GraphDocumentDto(
            "call",
            new List<GraphNodeDto>
            {
                new("call", "toolkit.http", null, new Dictionary<string, string> { ["Url"] = "https://x.test/", ["Body"] = "Bearer {{assets.ApiKey}}" }),
                new("end", "terminal", null, new Dictionary<string, string>()),
            },
            new List<GraphEdgeDto> { new("e1", "call", "end", EdgeConditionType.Always) }),
        WorkflowId: Guid.NewGuid());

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

    /// <summary>Runs the run to the point where the bound node's activity has been scheduled; returns the history and the scheduled commands of each episode.</summary>
    private static (List<HistoryEvent> History, List<(string Name, int Id, string? Input)> Commands) Drive(string resolveAssetsResultJson)
    {
        var history = new List<HistoryEvent>();
        var commands = new List<(string, int, string?)>();
        var instance = new OrchestrationInstance { InstanceId = Guid.NewGuid().ToString("N"), ExecutionId = Guid.NewGuid().ToString("N") };
        var input = Converter.Serialize(new WorkflowRunInput(Guid.NewGuid(), "{}"));

        var start = new HistoryEvent[]
        {
            new OrchestratorStartedEvent(-1),
            new ExecutionStartedEvent(-1, input) { Name = WorkflowOrchestration.OrchestrationName, Version = WorkflowOrchestration.OrchestrationVersion, OrchestrationInstance = instance },
        };
        var episode1 = Execute(history, start);
        Record(history, episode1, start);
        commands.AddRange(episode1.Actions.OfType<ScheduleTaskOrchestratorAction>().Select(a => (a.Name, a.Id, a.Input)));

        var loadDelivered = new HistoryEvent[] { new OrchestratorStartedEvent(-1), new TaskCompletedEvent(-1, 0, Converter.Serialize(Graph())) };
        var episode2 = Execute(history, loadDelivered);
        Record(history, episode2, loadDelivered);
        commands.AddRange(episode2.Actions.OfType<ScheduleTaskOrchestratorAction>().Select(a => (a.Name, a.Id, a.Input)));

        var resolveDelivered = new HistoryEvent[] { new OrchestratorStartedEvent(-1), new TaskCompletedEvent(-1, 1, resolveAssetsResultJson) };
        var episode3 = Execute(history, resolveDelivered);
        Record(history, episode3, resolveDelivered);
        commands.AddRange(episode3.Actions.OfType<ScheduleTaskOrchestratorAction>().Select(a => (a.Name, a.Id, a.Input)));
        return (history, commands);
    }

    /// <summary>The ResolveAssets result as the PREVIOUS build recorded it: no IsSecret property at all.</summary>
    private static string OldShapeResult() =>
        "{\"Assets\":{\"ApiKey\":{\"Kind\":0,\"ValueJson\":" + Converter.Serialize(Converter.Serialize(SecretValue)) + "}}}";

    /// <summary>The ResolveAssets result as the new build records it, with IsSecret true.</summary>
    private static string NewShapeResult() =>
        Converter.Serialize(new ResolveAssetsResult(new Dictionary<string, AssetBindingValue>
        {
            ["ApiKey"] = new(AssetBindingKind.Value, Converter.Serialize(SecretValue), IsSecret: true),
        }));

    /// <summary>The Body property the scheduled node activity carries.</summary>
    private static string BodyOf((string Name, int Id, string? Input) node) =>
        ((JArray.Parse(node.Input!)[0] as JObject) ?? JObject.Parse(node.Input!)).Value<JObject>("Properties")!.Value<string>("Body")!;

    /// <summary>An old-shape recorded result replays cleanly and resolves the same property as before.</summary>
    [Fact]
    public void OldShapeHistory_WithoutIsSecret_ReplaysAndResolvesTheSameProperties()
    {
        var (history, commands) = Drive(OldShapeResult());

        var node = commands.Single(c => c.Name == ActivityName(typeof(NodeExecutionActivity)));
        Assert.Equal("Bearer " + SecretValue, BodyOf(node));

        // A worker restart: the whole history is past, nothing new. It must not diverge or fail.
        var replayed = Execute(history);
        Assert.DoesNotContain(replayed.Actions, a => a is OrchestrationCompleteOrchestratorAction { OrchestrationStatus: OrchestrationStatus.Failed });
        Assert.Empty(replayed.Actions.OfType<ScheduleTaskOrchestratorAction>());
    }

    /// <summary>The flag changes nothing the orchestration does: same commands, same ids, same inputs as the old shape.</summary>
    [Fact]
    public void NewShapeHistory_WithIsSecret_IssuesIdenticalCommandsToTheOldShape()
    {
        var (_, oldCommands) = Drive(OldShapeResult());
        var (newHistory, newCommands) = Drive(NewShapeResult());

        // The three episodes use different random run ids inside node inputs, so compare names, ids and the resolved properties.
        Assert.Equal(oldCommands.Select(c => (c.Name, c.Id)), newCommands.Select(c => (c.Name, c.Id)));
        Assert.Equal(
            BodyOf(oldCommands.Single(c => c.Name == ActivityName(typeof(NodeExecutionActivity)))),
            BodyOf(newCommands.Single(c => c.Name == ActivityName(typeof(NodeExecutionActivity)))));

        var replayed = Execute(newHistory);
        Assert.DoesNotContain(replayed.Actions, a => a is OrchestrationCompleteOrchestratorAction { OrchestrationStatus: OrchestrationStatus.Failed });
        Assert.Empty(replayed.Actions.OfType<ScheduleTaskOrchestratorAction>());
    }

    /// <summary>IsSecret survives DTF's data converter both ways, and a result without the field reads false.</summary>
    [Fact]
    public void IsSecret_RoundTripsThroughTheDtfDataConverter_AndMissingFieldReadsFalse()
    {
        var recorded = Converter.Serialize(new ResolveAssetsResult(new Dictionary<string, AssetBindingValue>
        {
            ["A"] = new(AssetBindingKind.Value, "\"x\"", IsSecret: true),
            ["B"] = new(AssetBindingKind.Value, "5"),
        }));

        var back = Converter.Deserialize<ResolveAssetsResult>(recorded);
        Assert.True(back.Assets["A"].IsSecret);
        Assert.False(back.Assets["B"].IsSecret);

        var old = Converter.Deserialize<ResolveAssetsResult>(OldShapeResult());
        Assert.False(old.Assets["ApiKey"].IsSecret);
        Assert.Equal(Converter.Serialize(SecretValue), old.Assets["ApiKey"].ValueJson);
    }
}
