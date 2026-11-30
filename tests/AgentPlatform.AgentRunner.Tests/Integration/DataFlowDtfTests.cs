// File: DataFlowDtfTests.cs
// Proves node-to-node data flow works under the real Durable Task Framework: the real
// WorkflowOrchestration, real graph source, real SQL-backed task hub, and the REAL SQL-backed asset
// lookup against rows seeded into assets.Assets. The only test double is "toolkit.http", replaced by
// a recording executor that returns a realistic connector-shaped output ({statusCode, body-as-JSON-text})
// so we can assert exactly which resolved property values the activity received.
//
// DTF re-runs the orchestration function from the start of its history every time a task completes,
// so every passing test here is also evidence the resolution is deterministic across replays
// (the hard-kill replay proof itself stays in WorkflowReplayTests).

namespace AgentPlatform.AgentRunner.Tests.Integration;

using System.Collections.Concurrent;
using System.Text.Json;

using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentRunner.Application.Models;
using AgentPlatform.AgentRunner.Tests.TestSupport;

using DurableTask.Core;

using Microsoft.Data.SqlClient;

using Xunit;

using static AgentPlatform.AgentRunner.Tests.TestSupport.ControlFlowSeeding;

/// <summary>Stands in for the real Toolkit executor: records the resolved properties it was handed and returns a connector-shaped output.</summary>
public sealed class RecordingToolkitExecutor : INodeExecutor
{
    /// <summary>One recorded call.</summary>
    public sealed record Call(Guid RunId, string NodeId, IReadOnlyDictionary<string, string> Properties);

    private readonly ConcurrentQueue<Call> _calls = new();

    /// <summary>All calls in arrival order.</summary>
    public IReadOnlyList<Call> Calls => _calls.ToArray();

    /// <inheritdoc />
    public bool CanHandle(string nodeType) => nodeType == "toolkit.http";

    /// <inheritdoc />
    public Task<NodeResult> ExecuteAsync(NodeContext context, CancellationToken cancellationToken)
    {
        _calls.Enqueue(new Call(context.RunId, context.NodeId, new Dictionary<string, string>(context.Properties)));
        var output = JsonSerializer.Serialize(new { statusCode = 200, body = JsonSerializer.Serialize(new { rate = 1.5, node = context.NodeId }) });
        return Task.FromResult(NodeResult.Succeeded(context.NodeId, output, "toolkit call"));
    }
}

/// <summary>Starts one shared in-process host (real asset lookup) for the whole class.</summary>
public sealed class DataFlowHostFixture : IAsyncLifetime
{
    /// <summary>Records toolkit calls.</summary>
    public RecordingToolkitExecutor Toolkit { get; } = new();

    /// <summary>Shared invocation log for the generic test executors.</summary>
    public ExecutionLog Log { get; } = new();

    /// <summary>The running host.</summary>
    public InProcessDtfHost Host { get; private set; } = null!;

    /// <summary>
    /// The rows the class seeds. The fixture holds the Test Isolation lock for its whole life: its tenant-level assets have fixed names that the workflows bind
    /// ("ApiBase", "Limit", ...), so no other test may add or read assets in that tenant meanwhile (queue step 16).
    /// </summary>
    public SqlTestSupport.RowSet Rows { get; private set; } = null!;

    /// <summary>The fixed Test Isolation tenant, which owns every seeded workflow and asset while the fixture holds its lock.</summary>
    public Guid TenantId { get; private set; }

    /// <summary>A project in that tenant, for project-overrides-tenant asset tests.</summary>
    public Guid ProjectId { get; private set; }

    /// <inheritdoc />
    public async Task InitializeAsync()
    {
        Rows = await SqlTestSupport.RowSet.LockAsync(FixedTestData.TestIsolation);
        await using var connection = await SqlTestSupport.OpenConnectionAsync();
        TenantId = FixedTestData.TestIsolation;
        var userId = FixedTestData.Users.IsolationAuthor;
        ProjectId = Guid.NewGuid();
        Rows.AddProject(ProjectId);

        await using (var command = connection.CreateCommand())
        {
            command.CommandText = "INSERT INTO projects.Projects (ProjectId, TenantId, Name, StatusId, CreatedBy) VALUES (@P, @T, @N, 1, @U);";
            command.Parameters.AddWithValue("@P", ProjectId);
            command.Parameters.AddWithValue("@T", TenantId);
            command.Parameters.AddWithValue("@N", $"df-project-{ProjectId:N}");
            command.Parameters.AddWithValue("@U", userId);
            await command.ExecuteNonQueryAsync();
        }

        await SeedAssetAsync(connection, null, "ApiBase", 1, textValue: "https://tenant.test");
        await SeedAssetAsync(connection, ProjectId, "ApiBase", 1, textValue: "https://project.test");
        await SeedAssetAsync(connection, null, "Limit", 2, integerValue: 5);
        await SeedAssetAsync(connection, null, "Cfg", 4, jsonValue: "{\"region\":\"eu\"}");
        await SeedAssetAsync(connection, null, "ProdCred", 5, credentialTarget: "HttpApi", credentialScope: CredentialScopeMarker);

        Host = await InProcessDtfHost.StartAsync(AllExecutors(Log).Append(Toolkit));
    }

    /// <summary>A distinctive string used as the credential pointer's scope name, so tests can prove it never appears anywhere.</summary>
    public const string CredentialScopeMarker = "SECRET-SCOPE-MARKER-9f3a";

    /// <summary>Seeds one real asset row of the given type, at tenant level or under a project.</summary>
    private async Task SeedAssetAsync(
        SqlConnection connection, Guid? projectId, string name, byte typeId,
        string? textValue = null, long? integerValue = null, string? jsonValue = null, string? credentialTarget = null, string? credentialScope = null)
    {
        Rows.AddAssets(TenantId, name);
        await using var command = connection.CreateCommand();
        command.CommandText =
            "INSERT INTO assets.Assets (TenantId, ProjectId, Name, AssetTypeId, TextValue, IntegerValue, JsonValue, CredentialTargetType, CredentialScopeName) " +
            "VALUES (@T, @P, @N, @Type, @Text, @Int, @Json, @CT, @CS);";
        command.Parameters.AddWithValue("@T", TenantId);
        command.Parameters.AddWithValue("@P", (object?)projectId ?? DBNull.Value);
        command.Parameters.AddWithValue("@N", name);
        command.Parameters.AddWithValue("@Type", typeId);
        command.Parameters.AddWithValue("@Text", (object?)textValue ?? DBNull.Value);
        command.Parameters.AddWithValue("@Int", (object?)integerValue ?? DBNull.Value);
        command.Parameters.AddWithValue("@Json", (object?)jsonValue ?? DBNull.Value);
        command.Parameters.AddWithValue("@CT", (object?)credentialTarget ?? DBNull.Value);
        command.Parameters.AddWithValue("@CS", (object?)credentialScope ?? DBNull.Value);
        await command.ExecuteNonQueryAsync();
    }

    /// <inheritdoc />
    public async Task DisposeAsync()
    {
        await Host.DisposeAsync();
        await Rows.DisposeAsync();
    }
}

/// <summary>DTF-backed behavioural tests for bindings, transform, for-each / fork scoping and assets.</summary>
public sealed class DataFlowDtfTests : IClassFixture<DataFlowHostFixture>
{
    private static readonly TimeSpan RunTimeout = TimeSpan.FromSeconds(90);

    private readonly DataFlowHostFixture _fx;

    /// <summary>Receives the shared host.</summary>
    public DataFlowDtfTests(DataFlowHostFixture fixture) => _fx = fixture;

    /// <summary>Seeds a promoted workflow, optionally under the fixture's project, and picks a fresh run id.</summary>
    private async Task<(Guid RunId, Guid VersionId)> SeedAsync(
        string start, IReadOnlyList<SqlTestSupport.GraphNodeSeed> nodes, IReadOnlyList<SqlTestSupport.GraphEdgeSeed> edges, bool inProject = false)
    {
        await using var connection = await SqlTestSupport.OpenConnectionAsync();
        var (workflowId, versionId) = await SeedWorkflowAsync(connection, _fx.TenantId, Guid.NewGuid(), start, nodes, edges, rows: _fx.Rows);
        if (inProject)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = "UPDATE registry.WorkflowDefinitions SET ProjectId = @P WHERE WorkflowId = @W;";
            command.Parameters.AddWithValue("@P", _fx.ProjectId);
            command.Parameters.AddWithValue("@W", workflowId);
            await command.ExecuteNonQueryAsync();
        }

        return (Guid.NewGuid(), versionId);
    }

    /// <summary>The toolkit calls one run made. The host is shared, so tests must filter to their own run.</summary>
    private IReadOnlyList<RecordingToolkitExecutor.Call> CallsOf(Guid runId) => _fx.Toolkit.Calls.Where(c => c.RunId == runId).ToList();

    // ------------------------------------------------------------------ flow between nodes

    /// <summary>input -> node A output -> transform -> node B: values arrive resolved, and types survive a whole-binding.</summary>
    [Fact]
    public async Task Binding_FlowsBetweenNodes_ThroughATransform()
    {
        var (runId, ver) = await SeedAsync("fetch",
            new[]
            {
                N("fetch", "toolkit.http", ("Url", "https://x.test/{{input.path}}")),
                N("shape", "transform.set", ("Fields", "rate = {{nodes.fetch.output.body.rate}}\nlabel = {{input.ccy}}-{{nodes.fetch.output.statusCode}}")),
                N("post", "toolkit.http", ("Url", "https://x.test/post"), ("Body", "{{nodes.shape.output}}")),
                N("end", "terminal")
            },
            new[] { E("fetch", "shape"), E("shape", "post"), E("post", "end") });

        var outcome = await _fx.Host.RunAsync(runId, ver, "{\"path\":\"rates\",\"ccy\":\"EUR\"}", RunTimeout);

        Assert.Equal(OrchestrationStatus.Completed, outcome.Status);
        Assert.True(outcome.Output!.Succeeded, outcome.RawOutput);
        var calls = CallsOf(runId);
        Assert.Equal("https://x.test/rates", calls.Single(c => c.NodeId == "fetch").Properties["Url"]);
        using var body = JsonDocument.Parse(calls.Single(c => c.NodeId == "post").Properties["Body"]);
        Assert.Equal(1.5, body.RootElement.GetProperty("rate").GetDouble());
        Assert.Equal("EUR-200", body.RootElement.GetProperty("label").GetString());

        // A transform runs without an activity, so the output is its only record. It must state a
        // count, never the resolved values, because this text is shown in run history.
        var transform = Assert.Single(outcome.Output.InlineSteps!);
        Assert.Equal("shape", transform.NodeId);
        Assert.True(transform.Succeeded);
        Assert.DoesNotContain("EUR", transform.Summary);
    }

    /// <summary>
    /// The engine's first step marks a dispatched run Running. Nothing else does for a run nobody
    /// reads, and the Credential Broker refuses any run not marked Running, so without this every
    /// scheduled or webhook run failed at its first HTTP node.
    /// </summary>
    [Fact]
    public async Task FirstStep_MarksAQueuedRunRunning_WithoutAnyoneReadingIt()
    {
        var (runId, ver) = await SeedAsync("end", new[] { N("end", "terminal") }, Array.Empty<SqlTestSupport.GraphEdgeSeed>());
        await using var connection = await SqlTestSupport.OpenConnectionAsync();
        await SqlTestSupport.SeedRunHistoryAsync(connection, runId, _fx.TenantId, ver, _fx.Rows);
        await using (var queue = connection.CreateCommand())
        {
            queue.CommandText = "UPDATE execution.RunHistory SET Status = 'Queued', StartedAt = NULL WHERE RunId = @R;";
            queue.Parameters.AddWithValue("@R", runId);
            await queue.ExecuteNonQueryAsync();
        }

        // A run from before final statuses were recorded (RunStatusAware false) isolates the first step.
        await _fx.Host.StartAsync(runId, ver, "{}", runStatusAware: false);
        await _fx.Host.WaitAsync(runId, RunTimeout);

        await using var read = connection.CreateCommand();
        read.CommandText = "SELECT Status FROM execution.RunHistory WHERE RunId = @R;";
        read.Parameters.AddWithValue("@R", runId);
        Assert.Equal("Running", await read.ExecuteScalarAsync());
    }

    /// <summary>
    /// A sub-workflow must share its caller's project. Otherwise a promotion in another project changes
    /// what this project's approved runs do, with nobody here reviewing it. No project matches only no project.
    /// </summary>
    [Fact]
    public async Task SubWorkflow_InADifferentProject_IsNotCallable()
    {
        var childWf = Guid.NewGuid();
        var parentWf = Guid.NewGuid();
        await using var connection = await SqlTestSupport.OpenConnectionAsync();
        await SeedWorkflowAsync(connection, _fx.TenantId, childWf, "cend", new[] { N("cend", "terminal") }, Array.Empty<SqlTestSupport.GraphEdgeSeed>(), rows: _fx.Rows);
        var (_, parentVer) = await SeedWorkflowAsync(connection, _fx.TenantId, parentWf, "call",
            new[] { N("call", "workflow.call", ("TargetWorkflowId", childWf.ToString())), N("end", "terminal") },
            new[] { E("call", "end", "OnSuccess") }, rows: _fx.Rows);
        await using (var move = connection.CreateCommand())
        {
            move.CommandText = "UPDATE registry.WorkflowDefinitions SET ProjectId = @P WHERE WorkflowId = @W;";
            move.Parameters.AddWithValue("@P", _fx.ProjectId);
            move.Parameters.AddWithValue("@W", parentWf);
            await move.ExecuteNonQueryAsync();
        }

        var outcome = await _fx.Host.RunAsync(Guid.NewGuid(), parentVer, "{}", RunTimeout);

        Assert.False(outcome.Output!.Succeeded);
        Assert.Contains("no promoted version", outcome.RawOutput);
    }

    /// <summary>A graph with no bindings hands the executor exactly its authored properties.</summary>
    [Fact]
    public async Task NoBindings_PropertiesAreUnchanged()
    {
        var (runId, ver) = await SeedAsync("a",
            new[] { N("a", "toolkit.http", ("Url", "https://x.test/{ not a binding }"), ("Body", "{\"a\":{\"b\":1}}")), N("end", "terminal") },
            new[] { E("a", "end") });

        var outcome = await _fx.Host.RunAsync(runId, ver, "{}", RunTimeout);

        Assert.True(outcome.Output!.Succeeded, outcome.RawOutput);
        var call = CallsOf(runId).Single();
        Assert.Equal("https://x.test/{ not a binding }", call.Properties["Url"]);
        Assert.Equal("{\"a\":{\"b\":1}}", call.Properties["Body"]);
    }

    /// <summary>A missing path fails the node with a clear message, and the node's activity never runs.</summary>
    [Fact]
    public async Task MissingPath_FailsTheNode_AndNeverExecutesIt()
    {
        var (runId, ver) = await SeedAsync("fetch",
            new[]
            {
                N("fetch", "toolkit.http", ("Url", "https://x.test/ok")),
                N("bad", "toolkit.http", ("Url", "https://x.test/{{nodes.fetch.output.nope}}")),
                N("end", "terminal")
            },
            new[] { E("fetch", "bad"), E("bad", "end", "OnSuccess") });

        var outcome = await _fx.Host.RunAsync(runId, ver, "{}", RunTimeout);

        Assert.Equal(OrchestrationStatus.Completed, outcome.Status);
        Assert.False(outcome.Output!.Succeeded);
        Assert.Equal("bad", outcome.Output.FinalNodeId);
        Assert.Contains("Property 'Url'", outcome.Output.OutputSummary);
        Assert.Contains("nodes.fetch.output.nope", outcome.Output.OutputSummary);
        Assert.DoesNotContain(CallsOf(runId), c => c.NodeId == "bad");

        // No activity ran, so engine history has nothing on this node: the output must carry the reason.
        var failed = Assert.Single(outcome.Output.InlineSteps!);
        Assert.Equal("bad", failed.NodeId);
        Assert.False(failed.Succeeded);
        Assert.Equal("Validation", failed.ErrorCategory);
        Assert.Contains("nodes.fetch.output.nope", failed.ErrorMessage);
    }

    /// <summary>The failed-binding node routes like any failed node, so an author can handle it.</summary>
    [Fact]
    public async Task MissingPath_RoutesOnFailure()
    {
        var (runId, ver) = await SeedAsync("bad",
            new[] { N("bad", "toolkit.http", ("Url", "{{input.absent}}")), N("handler", "test.echo"), N("end", "terminal") },
            new[] { E("bad", "handler", "OnFailure"), E("handler", "end") });

        var outcome = await _fx.Host.RunAsync(runId, ver, "{}", RunTimeout);

        Assert.True(outcome.Output!.Succeeded, outcome.RawOutput);
        Assert.Single(_fx.Log.For("handler"), r => r.RunId == runId);
    }

    /// <summary>A decision whose Field is a binding tests that value, not a field of the previous node.</summary>
    [Fact]
    public async Task Decision_WithBoundField_TestsTheBoundValue()
    {
        var (runId, ver) = await SeedAsync("src",
            new[]
            {
                N("src", "test.emit", ("Json", "{\"n\":7}")),
                N("mid", "test.echo"),
                N("dec", "decision", ("Field", "{{nodes.src.output.n}}"), ("Operator", "GreaterThanOrEqual"), ("ExpectedValue", "5")),
                N("yes", "test.echo"), N("no", "test.echo"), N("end", "terminal")
            },
            new[] { E("src", "mid"), E("mid", "dec"), E("dec", "yes", "OnSuccess"), E("dec", "no", "OnFailure"), E("yes", "end"), E("no", "end") });

        var outcome = await _fx.Host.RunAsync(runId, ver, "{}", RunTimeout);

        Assert.True(outcome.Output!.Succeeded, outcome.RawOutput);
        Assert.Single(_fx.Log.For("yes"), r => r.RunId == runId);
        Assert.DoesNotContain(_fx.Log.For("no"), r => r.RunId == runId);
    }

    // ------------------------------------------------------------------ scoping

    /// <summary>Inside a for-each body, item/index/count are per iteration and outer node outputs stay readable.</summary>
    [Fact]
    public async Task ForEach_ExposesItemIndexCount_AndOuterOutputs()
    {
        var (runId, ver) = await SeedAsync("src",
            new[]
            {
                N("src", "test.emit", ("Json", "{\"orders\":[{\"sku\":\"a\"},{\"sku\":\"b\"},{\"sku\":\"c\"}]}")),
                N("loop", "loop.foreach", ("Source", "previous"), ("Path", "orders")),
                N("call", "toolkit.http", ("Url", "https://x.test/{{item.sku}}/{{index}}/{{count}}"), ("Body", "{{nodes.src.output.orders[0].sku}}")),
                N("end", "terminal")
            },
            new[] { E("src", "loop"), E("loop", "call", "OnSuccess"), E("call", "loop", "OnSuccess"), E("loop", "end", "Always") });

        var outcome = await _fx.Host.RunAsync(runId, ver, "{}", RunTimeout);

        Assert.True(outcome.Output!.Succeeded, outcome.RawOutput);
        var calls = CallsOf(runId);
        Assert.Equal(new[] { "https://x.test/a/0/3", "https://x.test/b/1/3", "https://x.test/c/2/3" }, calls.Select(c => c.Properties["Url"]));
        Assert.All(calls, c => Assert.Equal("a", c.Properties["Body"]));
    }

    /// <summary>'item' outside a loop body is a clear failure, not a blank.</summary>
    [Fact]
    public async Task Item_OutsideForEach_Fails()
    {
        var (runId, ver) = await SeedAsync("a",
            new[] { N("a", "toolkit.http", ("Url", "https://x.test/{{item.sku}}")), N("end", "terminal") },
            new[] { E("a", "end", "OnSuccess") });

        var outcome = await _fx.Host.RunAsync(runId, ver, "{}", RunTimeout);

        Assert.False(outcome.Output!.Succeeded);
        Assert.Contains("only available inside the body of a for-each", outcome.Output.OutputSummary);
    }

    /// <summary>Fork branches read what ran before the fork, and the join's output is addressable by index.</summary>
    [Fact]
    public async Task Fork_BranchesReadEarlierOutputs_AndJoinOutputIsAddressable()
    {
        var (runId, ver) = await SeedAsync("pre",
            new[]
            {
                N("pre", "test.emit", ("Json", "{\"seed\":\"S1\"}")),
                N("fork", "parallel.fork"),
                N("b1", "toolkit.http", ("Url", "https://x.test/b1/{{nodes.pre.output.seed}}")),
                N("b2", "toolkit.http", ("Url", "https://x.test/b2/{{nodes.pre.output.seed}}")),
                N("join", "parallel.join"),
                N("after", "toolkit.http", ("Url", "https://x.test/after/{{nodes.join.output.branches[1].output.statusCode}}/{{nodes.join.output.branches[0].nodeId}}")),
                N("end", "terminal")
            },
            new[] { E("pre", "fork"), E("fork", "b1"), E("fork", "b2"), E("b1", "join"), E("b2", "join"), E("join", "after"), E("after", "end") });

        var outcome = await _fx.Host.RunAsync(runId, ver, "{}", RunTimeout);

        Assert.True(outcome.Output!.Succeeded, outcome.RawOutput);
        var urls = CallsOf(runId).ToDictionary(c => c.NodeId, c => c.Properties["Url"]);
        Assert.Equal("https://x.test/b1/S1", urls["b1"]);
        Assert.Equal("https://x.test/b2/S1", urls["b2"]);
        Assert.Equal("https://x.test/after/200/b1", urls["after"]);
    }

    // ------------------------------------------------------------------ assets

    /// <summary>A project asset overrides the tenant asset of the same name; a tenant-only asset still resolves.</summary>
    [Fact]
    public async Task Assets_ProjectOverridesTenant_AndTenantOnlyAssetsResolve()
    {
        var url = "{{assets.ApiBase}}/x?limit={{assets.Limit}}&region={{assets.Cfg.region}}";

        var (projectRun, projectVer) = await SeedAsync("a", new[] { N("a", "toolkit.http", ("Url", url)), N("end", "terminal") }, new[] { E("a", "end") }, inProject: true);
        var (tenantRun, tenantVer) = await SeedAsync("a", new[] { N("a", "toolkit.http", ("Url", url)), N("end", "terminal") }, new[] { E("a", "end") });

        var projectOutcome = await _fx.Host.RunAsync(projectRun, projectVer, "{}", RunTimeout);
        var tenantOutcome = await _fx.Host.RunAsync(tenantRun, tenantVer, "{}", RunTimeout);

        Assert.True(projectOutcome.Output!.Succeeded, projectOutcome.RawOutput);
        Assert.True(tenantOutcome.Output!.Succeeded, tenantOutcome.RawOutput);
        Assert.Equal("https://project.test/x?limit=5&region=eu", CallsOf(projectRun).Single().Properties["Url"]);
        Assert.Equal("https://tenant.test/x?limit=5&region=eu", CallsOf(tenantRun).Single().Properties["Url"]);
    }

    /// <summary>An asset that does not exist fails the node by name.</summary>
    [Fact]
    public async Task Assets_Missing_FailsTheNode()
    {
        var (runId, ver) = await SeedAsync("a",
            new[] { N("a", "toolkit.http", ("Url", "{{assets.DoesNotExist}}/x")), N("end", "terminal") },
            new[] { E("a", "end", "OnSuccess") });

        var outcome = await _fx.Host.RunAsync(runId, ver, "{}", RunTimeout);

        Assert.False(outcome.Output!.Succeeded);
        Assert.Contains("no asset named 'DoesNotExist'", outcome.Output.OutputSummary);
        Assert.Empty(CallsOf(runId));
    }

    /// <summary>
    /// A credential asset cannot be bound into any value: the node fails, the toolkit executor is never
    /// called, and neither the pointer's scope name nor anything derived from it appears in the run
    /// output, the failure message, or the raw DTF output of the run.
    /// </summary>
    [Fact]
    public async Task CredentialAsset_CannotReachOutputsOrExecutors()
    {
        var (runId, ver) = await SeedAsync("a",
            new[]
            {
                N("a", "transform.set", ("Fields", "k = {{assets.ProdCred}}")),
                N("b", "toolkit.http", ("Url", "https://x.test/"), ("Body", "Bearer {{assets.ProdCred}}")),
                N("end", "terminal")
            },
            new[] { E("a", "b", "OnSuccess"), E("b", "end", "OnSuccess") });

        var outcome = await _fx.Host.RunAsync(runId, ver, "{}", RunTimeout);

        Assert.False(outcome.Output!.Succeeded);
        Assert.Equal("a", outcome.Output.FinalNodeId);
        Assert.Contains("credential asset", outcome.Output.OutputSummary);
        Assert.DoesNotContain(DataFlowHostFixture.CredentialScopeMarker, outcome.RawOutput ?? string.Empty);
        Assert.Empty(CallsOf(runId));

        // Same guarantee when it is a toolkit property rather than a transform field.
        var (runId2, ver2) = await SeedAsync("b",
            new[] { N("b", "toolkit.http", ("Url", "https://x.test/"), ("Body", "Bearer {{assets.ProdCred}}")), N("end", "terminal") },
            new[] { E("b", "end", "OnSuccess") });
        var outcome2 = await _fx.Host.RunAsync(runId2, ver2, "{}", RunTimeout);
        Assert.False(outcome2.Output!.Succeeded);
        Assert.DoesNotContain(DataFlowHostFixture.CredentialScopeMarker, outcome2.RawOutput ?? string.Empty);
        Assert.Empty(CallsOf(runId2));
    }

    /// <summary>The real SQL lookup reports a credential row as a pointer-kind with no value.</summary>
    [Fact]
    public async Task SqlAssetValueSource_ReportsCredentialsWithoutValues()
    {
        var source = new AgentPlatform.AgentRunner.Infrastructure.ExternalServices.SqlAssetValueSource(
            SqlTestSupport.ConnectionString, Microsoft.Extensions.Logging.Abstractions.NullLogger<AgentPlatform.AgentRunner.Infrastructure.ExternalServices.SqlAssetValueSource>.Instance);

        var found = await source.ResolveAsync(_fx.TenantId, null, new[] { "ProdCred", "ApiBase", "Nope" }, CancellationToken.None);

        Assert.Equal(AgentPlatform.AgentRunner.Application.Bindings.AssetBindingKind.Credential, found["ProdCred"].Kind);
        Assert.Null(found["ProdCred"].ValueJson);
        Assert.Equal("\"https://tenant.test\"", found["ApiBase"].ValueJson);
        Assert.Equal(AgentPlatform.AgentRunner.Application.Bindings.AssetBindingKind.Missing, found["Nope"].Kind);
    }
}
