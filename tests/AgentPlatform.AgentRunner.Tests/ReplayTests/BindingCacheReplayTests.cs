// File: BindingCacheReplayTests.cs
// build-scale-baseline item 3: the per-resolution parse cache for bindings must keep the orchestration deterministic and replay-safe. A graph is driven through the real
// WorkflowOrchestration (DTF's own TaskOrchestrationExecutor, episode by episode, the way ToolRunReplayTests does): "fetch" (an activity node whose recorded result is a large output)
// then a Calculate node with 64 references into that output, then a terminal. Proves:
//   1. the Calculate activity input carries exactly the values an independent computation gives (typed, keyed by reference);
//   2. replaying the whole recorded history from the start (a worker restart) issues no new command and does not fail (no NonDeterministicOrchestrationException);
//   3. replaying at EVERY episode boundary reproduces the same commands, and two independent drives (separate caches, separate instances) schedule byte-identical activity inputs;
//   4. the commands issued are exactly: load graph, fetch node, calculate node (the cache changes no step, so no orchestration version bump is needed).

namespace AgentPlatform.AgentRunner.Tests.ReplayTests;

using System.Text;
using System.Text.Json.Nodes;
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

/// <summary>Replay determinism of a graph whose Calculate node reads a large retained output through the binding cache.</summary>
public sealed class BindingCacheReplayTests
{
    private static readonly JsonDataConverter Converter = JsonDataConverter.Default;

    private static string ActivityName(Type activity) => NameVersionHelper.GetDefaultName(activity);

    /// <summary>The fetch node's recorded output: 400 rows of { sku, amount }.</summary>
    private static string FetchOutput()
    {
        var builder = new StringBuilder("{\"items\":[");
        for (var i = 0; i < 400; i++)
        {
            builder.Append(i == 0 ? string.Empty : ",").Append("{\"sku\":\"S").Append(i).Append("\",\"amount\":").Append(i * 7 + 3).Append('}');
        }

        return builder.Append("]}").ToString();
    }

    /// <summary>Calculate lines: 64 different references into the fetch output.</summary>
    private static string CalculateLines() =>
        string.Join("\n", Enumerable.Range(0, 64).Select(i => $"v{i} = {{{{nodes.fetch.output.items[{i}].amount}}}}"));

    /// <summary>Graph: fetch (activity node, no bindings) -> calc (Calculate) -> end.</summary>
    private static LoadedGraphDto Graph(Guid tenantId, Guid workflowId) => new(
        tenantId,
        new GraphDocumentDto(
            "fetch",
            new List<GraphNodeDto>
            {
                new("fetch", "toolkit.http", null, new Dictionary<string, string> { ["Url"] = "https://example.test/data" }),
                new("calc", "transform.calculate", null, new Dictionary<string, string> { ["Values"] = CalculateLines() }),
                new("end", "terminal", null, new Dictionary<string, string>()),
            },
            new List<GraphEdgeDto>
            {
                new("e1", "fetch", "calc", EdgeConditionType.Always),
                new("e2", "calc", "end", EdgeConditionType.Always),
            }),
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

    /// <summary>Drives the run to the point where the Calculate node's activity is scheduled; returns the history, the commands, and the history length at each episode boundary.</summary>
    private static (List<HistoryEvent> History, List<(string Name, int Id, string? Input)> Commands, List<int> Boundaries) Drive(Guid tenantId, Guid workflowId, Guid instanceGuid)
    {
        var history = new List<HistoryEvent>();
        var commands = new List<(string Name, int Id, string? Input)>();
        var boundaries = new List<int>();
        var instance = new OrchestrationInstance { InstanceId = instanceGuid.ToString(), ExecutionId = Guid.NewGuid().ToString("N") };
        var input = Converter.Serialize(new WorkflowRunInput(Guid.NewGuid(), "{}"));

        void Step(params HistoryEvent[] delivered)
        {
            var result = Execute(history, delivered);
            Record(history, result, delivered);
            commands.AddRange(result.Actions.OfType<ScheduleTaskOrchestratorAction>().Select(a => (a.Name, a.Id, a.Input)));
            boundaries.Add(history.Count);
        }

        Step(
            new OrchestratorStartedEvent(-1),
            new ExecutionStartedEvent(-1, input) { Name = WorkflowOrchestration.OrchestrationName, Version = WorkflowOrchestration.OrchestrationVersion, OrchestrationInstance = instance });
        Step(new OrchestratorStartedEvent(-1), new TaskCompletedEvent(-1, 0, Converter.Serialize(Graph(tenantId, workflowId))));

        var fetch = commands.Single(c => c.Name == ActivityName(typeof(NodeExecutionActivity)));
        Step(new OrchestratorStartedEvent(-1), new TaskCompletedEvent(-1, fetch.Id, Converter.Serialize(NodeResult.Succeeded("fetch", FetchOutput(), "ok"))));
        return (history, commands, boundaries);
    }

    /// <summary>The Properties of a scheduled node activity.</summary>
    private static JObject PropertiesOf((string Name, int Id, string? Input) node) =>
        ((JArray.Parse(node.Input!)[0] as JObject) ?? JObject.Parse(node.Input!)).Value<JObject>("Properties")!;

    /// <summary>The Calculate activity receives exactly the values an independent computation gives, and the commands are load, fetch, calculate.</summary>
    [Fact]
    public void CalculateActivityInput_MatchesAnIndependentComputation()
    {
        var (_, commands, _) = Drive(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());

        Assert.Equal(3, commands.Count);
        var calc = commands.Last();
        Assert.Equal(ActivityName(typeof(NodeExecutionActivity)), calc.Name);
        var resolved = PropertiesOf(calc).Value<string>("ValuesResolved")!;
        var expected = new JsonObject();
        for (var i = 0; i < 64; i++)
        {
            expected[$"nodes.fetch.output.items[{i}].amount"] = new JsonObject { ["v"] = i * 7 + 3 };
        }

        Assert.Equal(expected.ToJsonString(), resolved);
        Assert.Equal(CalculateLines(), PropertiesOf(calc).Value<string>("Values"));
    }

    /// <summary>A worker restart (the whole history replayed as the past) issues no new command and does not diverge.</summary>
    [Fact]
    public void ReplayingTheRecordedHistory_IssuesNothingNew_AndDoesNotFail()
    {
        var (history, _, _) = Drive(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());

        var replayed = Execute(history);

        Assert.DoesNotContain(replayed.Actions, a => a is OrchestrationCompleteOrchestratorAction { OrchestrationStatus: OrchestrationStatus.Failed });
        Assert.Empty(replayed.Actions.OfType<ScheduleTaskOrchestratorAction>());
    }

    /// <summary>Replaying the recorded history up to EACH episode boundary (a restart at that point) does not fail and issues no command beyond what was recorded.</summary>
    [Fact]
    public void ReplayingAtEveryEpisodeBoundary_DoesNotFail()
    {
        var (history, _, boundaries) = Drive(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());

        foreach (var boundary in boundaries)
        {
            var replayed = Execute(history.Take(boundary).ToList());

            Assert.DoesNotContain(replayed.Actions, a => a is OrchestrationCompleteOrchestratorAction { OrchestrationStatus: OrchestrationStatus.Failed });
            Assert.Empty(replayed.Actions.OfType<ScheduleTaskOrchestratorAction>());
        }
    }

    /// <summary>Two independent drives (separate instances, separate caches) schedule byte-identical activity inputs for the node properties.</summary>
    [Fact]
    public void TwoDrives_ScheduleIdenticalCommands()
    {
        var tenant = Guid.NewGuid();
        var workflow = Guid.NewGuid();
        var (_, first, _) = Drive(tenant, workflow, Guid.NewGuid());
        var (_, second, _) = Drive(tenant, workflow, Guid.NewGuid());

        Assert.Equal(first.Select(c => (c.Name, c.Id)), second.Select(c => (c.Name, c.Id)));
        Assert.Equal(PropertiesOf(first.Last()).ToString(), PropertiesOf(second.Last()).ToString());
    }
}
