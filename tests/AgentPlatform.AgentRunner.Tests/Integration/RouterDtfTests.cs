// File: RouterDtfTests.cs
// End-to-end proof of the Router step (build-router-step, 17.1a; ADR 0007 section 6) on the real engine over real SQL (OwnerTest): the REAL WorkflowOrchestration, REAL LoadGraph /
// NodeExecution / RecordRunEnd activities over a SQL-backed Durable Task store, the REAL AgentRouterNodeExecutor with the real Agent Catalog (a router agent published by the fixed Maker and
// Checker of Test Main), the real Harness loop and gateway pipeline, and the real binding resolution; the only double for the model path is the scripted model, and the line targets are the
// test echo steps that show which line ran. A workflow with a Router and three lines is run once per line, then a fallback run (the model invents a line twice), then a run whose Router
// cannot run at all (no fallback line in a hand-seeded graph: it fails Validation and stops the run). Each run is checked for the line that ran and the lines that did not, the recorded
// decision in the run output's history, and the number of model calls made.
// Fixed test data only: the Test Main tenant, tst- names; the fixture removes the workflows and runs it seeded.

namespace AgentPlatform.AgentRunner.Tests.Integration;

using System.Text.Json;
using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentRunner.Infrastructure.DependencyInjection;
using AgentPlatform.AgentRunner.Infrastructure.NodeExecutors;
using AgentPlatform.AgentRunner.Tests.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;
using static AgentPlatform.AgentRunner.Tests.TestSupport.AgentInvokeTestSupport;
using static AgentPlatform.AgentRunner.Tests.TestSupport.ControlFlowSeeding;
using static AgentPlatform.AgentRunner.Tests.TestSupport.RouterTestFixtures;
using static AgentPlatform.AgentRunner.Tests.TestSupport.ScriptedContractProvider;
using ISessionProvider = AgentPlatform.AgentRuntime.Application.Interfaces.ISessionProvider;

/// <summary>Starts one shared host with the real router executor and a router agent in Test Main.</summary>
public sealed class RouterHostFixture : IAsyncLifetime
{
    private readonly List<Guid> _workflowIds = new();
    private World _world = null!;
    private ServiceProvider _provider = null!;

    /// <summary>The shared invocation log of the echo steps.</summary>
    public ExecutionLog Log { get; } = new();

    /// <summary>The running host.</summary>
    public InProcessDtfHost Host { get; private set; } = null!;

    /// <summary>The scripted model every router run in this fixture uses.</summary>
    public ScriptedContractProvider Model { get; private set; } = null!;

    /// <summary>The Test Main tenant.</summary>
    public Guid TenantId => _world.TenantId;

    /// <summary>The router agent (published, Classifier / Router contract).</summary>
    public (Guid AgentId, Guid VersionId) Agent { get; private set; }

    /// <summary>Remembers a workflow this fixture's tests seeded, for removal at the end.</summary>
    /// <param name="workflowId">The workflow id.</param>
    public void Track(Guid workflowId)
    {
        lock (_workflowIds)
        {
            _workflowIds.Add(workflowId);
        }
    }

    /// <summary>
    /// The scripted model: chooses by what the item says, and invents lines for an item that says "garbage" (twice, so the one repair attempt does not help).
    /// </summary>
    private static Reply Decide(AgentPlatform.LlmGateway.Application.Dtos.LlmRequest request, int _)
    {
        var item = JsonDocument.Parse(request.Messages.Single(m => m.Role == "user").Content).RootElement.GetProperty("item").GetString() ?? string.Empty;
        if (item.Contains("boom", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("the scripted model failed");
        }

        return item.Contains("garbage", StringComparison.Ordinal) ? Submit(Choice("refund-line"))
            : item.Contains("invoice", StringComparison.Ordinal) ? Submit(Choice("invoice", "It is about an invoice."))
            : item.Contains("angry", StringComparison.Ordinal) ? Submit(Choice("complaint", "The sender is angry."))
            : Submit(Choice("other", "Nothing else fits."));
    }

    /// <inheritdoc />
    public async Task InitializeAsync()
    {
        _world = await CreateWorldAsync();
        Agent = await CreateRouterAgentAsync(_world);
        Model = new ScriptedContractProvider(Decide)
        {
            // An item that says "slow" keeps the model busy far longer than any test timeout; only cancellation ends the call.
            BeforeReply = async (request, _, ct) =>
            {
                var item = JsonDocument.Parse(request.Messages.Single(m => m.Role == "user").Content).RootElement.GetProperty("item").GetString() ?? string.Empty;
                if (item.Contains("slow", StringComparison.Ordinal))
                {
                    await Task.Delay(TimeSpan.FromSeconds(60), ct);
                }
            },
        };
        var services = new ServiceCollection();
        services.AddLogging(builder => builder.AddDebug());
        services.AddTestHostEnvironment("Development");
        services.AddAgentRunnerInfrastructureCore(BuildConfiguration("http://localhost:1"), "Development");
        ScriptedContractProvider.Replace(services, Model);
        services.AddSingleton<AgentPlatform.AgentToolkit.Application.Interfaces.IConnectorRegistry>(new RecordingConnectorRegistry());
        services.AddSingleton<ISessionProvider>(new RecordingSessionProvider());
        _provider = services.BuildServiceProvider();
        var router = _provider.GetServices<INodeExecutor>().OfType<AgentRouterNodeExecutor>().Single();
        Host = await InProcessDtfHost.StartAsync(AllExecutors(Log).Concat(new INodeExecutor[] { router }));
    }

    /// <summary>Stops the host and removes the workflows (and their runs) the tests seeded; removal is best effort and never fails the run.</summary>
    public async Task DisposeAsync()
    {
        await Host.DisposeAsync();
        try
        {
            await using var connection = await SqlTestSupport.OpenConnectionAsync();
            foreach (var workflowId in _workflowIds)
            {
                await using var command = connection.CreateCommand();
                command.CommandText = @"
                    DECLARE @versions TABLE (Id uniqueidentifier);
                    INSERT INTO @versions SELECT WorkflowVersionId FROM registry.WorkflowVersions WHERE WorkflowId = @W;
                    DELETE o FROM execution.RunOutputs o WHERE o.RunId IN (SELECT RunId FROM execution.RunHistory WHERE WorkflowVersionId IN (SELECT Id FROM @versions));
                    DELETE FROM execution.RunHistory WHERE WorkflowVersionId IN (SELECT Id FROM @versions);
                    DELETE FROM registry.WorkflowPromotions WHERE WorkflowId = @W;
                    DELETE FROM registry.WorkflowVersions WHERE WorkflowId = @W;
                    DELETE FROM registry.WorkflowDefinitions WHERE WorkflowId = @W;";
                command.Parameters.AddWithValue("@W", workflowId);
                await command.ExecuteNonQueryAsync();
            }
        }
        catch (Microsoft.Data.SqlClient.SqlException)
        {
            // Leftover tst- workflows in a fixed tenant are removed by the platform's own test-data sweep; cleanup must not fail the suite.
        }

        await _provider.DisposeAsync();
        await _world.DisposeAsync();
    }
}

/// <summary>A Router with three lines and a fallback, run on a real task hub.</summary>
public sealed class RouterDtfTests : IClassFixture<RouterHostFixture>
{
    private static readonly TimeSpan RunTimeout = TimeSpan.FromSeconds(90);

    private static string[] LineNodes => ThreeLines.Select(l => "hit-" + l.Name).ToArray();

    private readonly RouterHostFixture _fx;

    /// <summary>Receives the shared host.</summary>
    public RouterDtfTests(RouterHostFixture fixture) => _fx = fixture;

    private static string EdgeIdOf(string line) => $"route->hit-{line}:Always";

    /// <summary>Seeds the Router workflow: route, then one echo step per line. <paramref name="fallback"/> null leaves the fallback out.</summary>
    private async Task<(Guid RunId, Guid VersionId)> SeedAsync(string? fallback = "other", int timeoutSeconds = 0)
    {
        var routeProperties = new List<(string, string)>
        {
            ("AgentId", _fx.Agent.AgentId.ToString()),
            ("AgentVersionId", _fx.Agent.VersionId.ToString()),
            ("TaskInput", "{{input.message}}"),
            ("Lines", LinesProperty(ThreeLines, EdgeIdOf)),
        };
        if (fallback is not null)
        {
            routeProperties.Add(("FallbackLine", fallback));
        }

        if (timeoutSeconds > 0)
        {
            routeProperties.Add(("TimeoutSeconds", timeoutSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        }

        var nodes = new List<SqlTestSupport.GraphNodeSeed> { N("route", "agent.router", routeProperties.ToArray()) };
        nodes.AddRange(LineNodes.Select(id => N(id, "test.echo")));
        var edges = LineNodes.Select(id => E("route", id)).ToArray();

        await using var connection = await SqlTestSupport.OpenConnectionAsync();
        var (workflowId, versionId) = await SeedWorkflowAsync(connection, _fx.TenantId, Guid.NewGuid(), "route", nodes, edges);
        _fx.Track(workflowId);
        var runId = Guid.NewGuid();
        await SqlTestSupport.SeedRunHistoryAsync(connection, runId, _fx.TenantId, versionId);
        await using var queue = connection.CreateCommand();
        queue.CommandText = "UPDATE execution.RunHistory SET Status = 'Queued', StartedAt = NULL WHERE RunId = @R;";
        queue.Parameters.AddWithValue("@R", runId);
        await queue.ExecuteNonQueryAsync();
        return (runId, versionId);
    }

    private async Task<RunOutcome> RunAsync(Guid runId, Guid versionId, string message)
    {
        await _fx.Host.StartAsync(runId, versionId, JsonSerializer.Serialize(new { message }), failureStopsRun: true);
        return await _fx.Host.WaitAsync(runId, RunTimeout);
    }

    private bool Ran(Guid runId, string nodeId) => _fx.Log.For(nodeId).Any(r => r.RunId == runId);

    /// <summary>The Router with three lines runs each line in turn: only the chosen line's step runs, the model is called once per run, and the recorded decision holds the line and the reason.</summary>
    [Theory]
    [InlineData("Please find invoice 17 attached", "invoice")]
    [InlineData("I am angry about my last delivery", "complaint")]
    [InlineData("Are you open on Saturday?", "other")]
    public async Task EachLine_RunsInTurn_AndOnlyThatLineRuns(string message, string expectedLine)
    {
        var (runId, versionId) = await SeedAsync();
        var before = _fx.Model.CallCount;

        var outcome = await RunAsync(runId, versionId, message);

        Assert.True(outcome.Output!.Succeeded, outcome.RawOutput);
        foreach (var line in ThreeLines.Select(l => l.Name))
        {
            Assert.Equal(line == expectedLine, Ran(runId, "hit-" + line));
        }

        Assert.Equal(before + 1, _fx.Model.CallCount);
        var history = await RecordedDecisionAsync(runId);
        Assert.Contains("\"line\":\"" + expectedLine + "\"", history, StringComparison.Ordinal);
        Assert.Contains("\"fallback\":false", history, StringComparison.Ordinal);
    }

    /// <summary>The run's recorded history with its JSON string escaping removed (the activity result is a string inside a string), so a test can look for the router's recorded members.</summary>
    /// <param name="runId">The run.</param>
    /// <returns>The unescaped history text.</returns>
    /// <remarks>Steps: read the raw history exactly as the timeline endpoint does, then unescape it twice (event, then result string).</remarks>
    private async Task<string> RecordedDecisionAsync(Guid runId) =>
        System.Text.RegularExpressions.Regex.Unescape(System.Text.RegularExpressions.Regex.Unescape(await _fx.Host.GetHistoryJsonAsync(runId)));

    /// <summary>When the model invents a line twice, the fallback line runs, the run still succeeds, and the recorded decision says fallback with a cause.</summary>
    [Fact]
    public async Task InventedLineTwice_RunsTheFallbackLine()
    {
        var (runId, versionId) = await SeedAsync();
        var before = _fx.Model.CallCount;

        var outcome = await RunAsync(runId, versionId, "garbage in");

        Assert.True(outcome.Output!.Succeeded, outcome.RawOutput);
        Assert.True(Ran(runId, "hit-other"));
        Assert.False(Ran(runId, "hit-invoice"));
        Assert.False(Ran(runId, "hit-complaint"));
        Assert.Equal(before + 2, _fx.Model.CallCount); // the first answer and the one repair attempt
        var history = await RecordedDecisionAsync(runId);
        Assert.Contains("\"fallback\":true", history, StringComparison.Ordinal);
        Assert.Contains("\"reason\":\"fallback\"", history, StringComparison.Ordinal);
    }

    /// <summary>A Router that cannot be run at all (a hand-seeded graph with no fallback line, which publish would have refused) fails Validation and stops the run Failed; no line runs and the model is not called.</summary>
    [Fact]
    public async Task RouterWithoutFallback_StopsTheRun_NoLineRuns()
    {
        var (runId, versionId) = await SeedAsync(fallback: null);
        var before = _fx.Model.CallCount;

        var outcome = await RunAsync(runId, versionId, "Please find invoice 17 attached");

        Assert.NotNull(outcome.Output!.FailedNodeId);
        Assert.Equal("route", outcome.Output.FailedNodeId);
        Assert.All(LineNodes, id => Assert.False(Ran(runId, id)));
        Assert.Equal(before, _fx.Model.CallCount);
    }

    /// <summary>A model that is too slow for the Router's TimeoutSeconds (1) takes the fallback line: the run succeeds, the fallback step runs, the recorded decision says fallback with the timeout cause.</summary>
    [Fact]
    public async Task ModelTimeout_RunsTheFallbackLine_WithTheCauseRecorded()
    {
        var (runId, versionId) = await SeedAsync(timeoutSeconds: 1);

        var outcome = await RunAsync(runId, versionId, "slow invoice please");

        Assert.True(outcome.Output!.Succeeded, outcome.RawOutput);
        Assert.True(Ran(runId, "hit-other"));
        Assert.False(Ran(runId, "hit-invoice"));
        Assert.False(Ran(runId, "hit-complaint"));
        var history = await RecordedDecisionAsync(runId);
        Assert.Contains("\"line\":\"other\"", history, StringComparison.Ordinal);
        Assert.Contains("\"fallback\":true", history, StringComparison.Ordinal);
        Assert.True(history.Contains("the model timed out", StringComparison.Ordinal), "recorded: " + CauseOf(history));
    }

    /// <summary>A model call that fails (the provider throws) takes the fallback line: the run succeeds and the decision records fallback and a plain cause, never the exception text.</summary>
    [Fact]
    public async Task ModelError_RunsTheFallbackLine_WithTheCauseRecorded()
    {
        var (runId, versionId) = await SeedAsync();

        var outcome = await RunAsync(runId, versionId, "boom");

        Assert.True(outcome.Output!.Succeeded, outcome.RawOutput);
        Assert.True(Ran(runId, "hit-other"));
        var history = await RecordedDecisionAsync(runId);
        Assert.Contains("\"line\":\"other\"", history, StringComparison.Ordinal);
        Assert.Contains("\"fallback\":true", history, StringComparison.Ordinal);
        Assert.True(history.Contains("\"cause\":\"the model call failed", StringComparison.Ordinal), "recorded: " + CauseOf(history));
        Assert.DoesNotContain("the scripted model failed", history, StringComparison.Ordinal);
    }

    /// <summary>
    /// Replaying the stored history of a completed Router run (a worker restart) re-runs the real orchestration over the recorded events only: no model call is made, no activity is scheduled again,
    /// the run does not diverge, and the step that ran is the same hit-* step the first execution took.
    /// </summary>
    [Fact]
    public async Task ReplayingTheStoredHistory_MakesNoModelCall_AndTheSameLineStepRan()
    {
        var (runId, versionId) = await SeedAsync();
        var outcome = await RunAsync(runId, versionId, "Please find invoice 17 attached");
        Assert.True(outcome.Output!.Succeeded, outcome.RawOutput);
        var callsAfterRun = _fx.Model.CallCount;
        var stored = DeserializeHistory(await _fx.Host.GetHistoryJsonAsync(runId));
        var scheduledNodes = stored.OfType<DurableTask.Core.History.TaskScheduledEvent>().Select(e => e.Input ?? string.Empty).Where(i => i.Contains("\"NodeId\"", StringComparison.Ordinal)).ToList();
        Assert.Single(scheduledNodes, i => i.Contains("\"NodeId\":\"hit-invoice\"", StringComparison.Ordinal));
        Assert.Single(scheduledNodes, i => i.Contains("\"NodeId\":\"route\"", StringComparison.Ordinal));
        Assert.DoesNotContain(scheduledNodes, i => i.Contains("\"NodeId\":\"hit-complaint\"", StringComparison.Ordinal) || i.Contains("\"NodeId\":\"hit-other\"", StringComparison.Ordinal));

        var state = new DurableTask.Core.OrchestrationRuntimeState(stored);
        var orchestration = new AgentPlatform.AgentRunner.Infrastructure.Orchestration.WorkflowOrchestration(
            new AgentPlatform.AgentRunner.Application.Services.GraphInterpreterService(new AgentPlatform.AgentRunner.Application.Services.EdgeConditionEvaluatorService()),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<AgentPlatform.AgentRunner.Infrastructure.Orchestration.WorkflowOrchestration>.Instance);
        var replayed = new DurableTask.Core.TaskOrchestrationExecutor(state, orchestration, DurableTask.Core.BehaviorOnContinueAsNew.Carryover, null, DurableTask.Core.ErrorPropagationMode.SerializeExceptions).Execute();

        Assert.Equal(callsAfterRun, _fx.Model.CallCount);
        Assert.Empty(replayed.Actions.OfType<DurableTask.Core.Command.ScheduleTaskOrchestratorAction>());
        Assert.DoesNotContain(replayed.Actions, a => a is DurableTask.Core.Command.OrchestrationCompleteOrchestratorAction { OrchestrationStatus: DurableTask.Core.OrchestrationStatus.Failed });
        Assert.Equal(DurableTask.Core.OrchestrationStatus.Completed, state.OrchestrationStatus);
        Assert.True(Ran(runId, "hit-invoice"));
        Assert.False(Ran(runId, "hit-complaint"));
        Assert.False(Ran(runId, "hit-other"));
    }

    /// <summary>The recorded cause member of the router decision, for a readable failure message.</summary>
    private static string CauseOf(string history) =>
        System.Text.RegularExpressions.Regex.Match(history, "\"cause\":\"[^\"]*\"").Value;

    /// <summary>Reads the stored history JSON (as DTF writes it, with type names) back into events.</summary>
    private static List<DurableTask.Core.History.HistoryEvent> DeserializeHistory(string json)
    {
        var settings = new Newtonsoft.Json.JsonSerializerSettings { ConstructorHandling = Newtonsoft.Json.ConstructorHandling.AllowNonPublicDefaultConstructor };
        var events = new List<DurableTask.Core.History.HistoryEvent>();
        foreach (var token in Newtonsoft.Json.Linq.JArray.Parse(json))
        {
            var kind = ((DurableTask.Core.History.EventType)token.Value<int>("EventType")).ToString();
            var type = typeof(DurableTask.Core.History.HistoryEvent).Assembly.GetTypes()
                .Single(t => !t.IsAbstract && typeof(DurableTask.Core.History.HistoryEvent).IsAssignableFrom(t) && (t.Name == kind + "Event" || t.Name == kind));
            events.Add((DurableTask.Core.History.HistoryEvent)token.ToObject(type, Newtonsoft.Json.JsonSerializer.Create(settings))!);
        }

        return events;
    }
}
