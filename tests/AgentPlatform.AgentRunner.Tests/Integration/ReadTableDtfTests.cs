// File: ReadTableDtfTests.cs
// build-tabular-file-reading T2, the end-to-end shape of the owner's workflow under the real Durable Task Framework: file.read_table -> loop.foreach (Path = rows) -> transform.set using
// {{item.Amount}} and {{item._row}} -> a recording call that proves the iteration values, and, after the loop, a step that reads {{nodes.read.output.rowCount}} (the output is small enough
// to stay referenceable: the 256 KiB cap, TF-C13). The real WorkflowOrchestration, real graph source and SQL task hub run it; the real ReadTableNodeExecutor and the real TabularFileReader
// parse the file; the artifact store, run attribution and audit are in-memory fakes here (the real ones are proved in ReadTableScopingTests). Every passing test is also evidence the node needs no
// orchestration change (TF-C20: the orchestrator only resolves ArtifactId and the loop reads the previous output; OrchestrationVersion stays "1.0" and every replay of the history is deterministic).
// A 501-row file fails the step with TABLE_TOO_MANY_ROWS and the run ends Failed.

namespace AgentPlatform.AgentRunner.Tests.Integration;

using System.Text.Json;
using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentRunner.Infrastructure.NodeExecutors;
using AgentPlatform.AgentRunner.Infrastructure.Options;
using AgentPlatform.AgentRunner.Tests.TestSupport;
using AgentPlatform.TabularFiles.Application;
using DurableTask.Core;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using static AgentPlatform.AgentRunner.Tests.TestSupport.ControlFlowSeeding;

/// <summary>Starts one shared in-process host with the real read-table executor over an in-memory artifact store.</summary>
public sealed class ReadTableHostFixture : IAsyncLifetime
{
    /// <summary>The project every run is attributed to by the fake attribution reader.</summary>
    public static readonly Guid ProjectId = Guid.NewGuid();

    /// <summary>The artifacts the tests add.</summary>
    public FakeArtifactStore Store { get; } = new();

    /// <summary>Records the toolkit calls.</summary>
    public RecordingToolkitExecutor Toolkit { get; } = new();

    /// <summary>Records the audit records.</summary>
    public RecordingTableAudit Audit { get; } = new();

    /// <summary>Shared invocation log for the generic test executors.</summary>
    public ExecutionLog Log { get; } = new();

    /// <summary>The running host.</summary>
    public InProcessDtfHost Host { get; private set; } = null!;

    /// <summary>The workflows and runs the class seeds in the fixed Test Main tenant; removed when the fixture is disposed (queue step 16).</summary>
    public SqlTestSupport.RowSet Rows { get; } = new();

    /// <summary>The fixed Test Main tenant, which owns every seeded workflow.</summary>
    public Guid TenantId { get; private set; }

    /// <inheritdoc/>
    public async Task InitializeAsync()
    {
        await using var connection = await SqlTestSupport.OpenConnectionAsync();
        TenantId = await SqlTestSupport.SeedTenantAsync(connection, "Test Main");
        var options = Microsoft.Extensions.Options.Options.Create(new TabularFileReadingOptions());
        var scope = new AgentPlatform.AgentRunner.Infrastructure.AgentInvoke.RunArtifactScope(Store, new FakeAttribution { ProjectId = ProjectId }, null);
        var executor = new ReadTableNodeExecutor(scope, Store, new TabularFileReader(), new TableReadGate(options), Audit, options, NullLogger<ReadTableNodeExecutor>.Instance);
        Host = await InProcessDtfHost.StartAsync(AllExecutors(Log).Append(Toolkit).Append(executor));
    }

    /// <inheritdoc/>
    public async Task DisposeAsync()
    {
        await Host.DisposeAsync();
        await Rows.DisposeAsync();
    }
}

/// <summary>file.read_table then For Each over its rows under the real Durable Task Framework.</summary>
public sealed class ReadTableDtfTests : IClassFixture<ReadTableHostFixture>
{
    private static readonly TimeSpan RunTimeout = TimeSpan.FromSeconds(120);

    private readonly ReadTableHostFixture _fx;

    /// <summary>Receives the shared host.</summary>
    /// <param name="fixture">The fixture.</param>
    public ReadTableDtfTests(ReadTableHostFixture fixture) => _fx = fixture;

    private async Task<(Guid RunId, Guid VersionId)> SeedAsync(string start, IReadOnlyList<SqlTestSupport.GraphNodeSeed> nodes, IReadOnlyList<SqlTestSupport.GraphEdgeSeed> edges)
    {
        await using var connection = await SqlTestSupport.OpenConnectionAsync();
        var (_, versionId) = await SeedWorkflowAsync(connection, _fx.TenantId, Guid.NewGuid(), start, nodes, edges, rows: _fx.Rows);
        return (Guid.NewGuid(), versionId);
    }

    /// <summary>The loop: read the table, loop over rows, shape each, record each; then read the row count after the loop.</summary>
    private static (IReadOnlyList<SqlTestSupport.GraphNodeSeed> Nodes, IReadOnlyList<SqlTestSupport.GraphEdgeSeed> Edges) Graph(Guid artifactId, params (string Key, string Value)[] readProperties) =>
        (new[]
        {
            N("read", ReadTableNodeExecutor.NodeType, readProperties.Prepend(("ArtifactId", "artifact:" + artifactId.ToString("D"))).ToArray()),
            N("loop", "loop.foreach", ("Source", "previous"), ("Path", "rows")),
            N("shape", "transform.set", ("Fields", "amount = {{item.Amount}}\nrow = {{item._row}}")),
            N("call", "toolkit.http", ("Url", "https://x.test/{{nodes.shape.output.amount}}/{{nodes.shape.output.row}}/{{index}}/{{count}}"), ("Body", "{{item.Invoice_Number}}")),
            N("after", "toolkit.http", ("Url", "https://x.test/after"), ("Body", "{{nodes.read.output.rowCount}}")),
            N("end", "terminal"),
        },
        new[] { E("read", "loop", "OnSuccess"), E("loop", "shape", "OnSuccess"), E("shape", "call"), E("call", "loop", "OnSuccess"), E("loop", "after", "Always"), E("after", "end") });

    /// <summary>Read, then For Each over rows: every row is visited once with its values and _row, and the row count is still referenceable after the loop.</summary>
    [Fact]
    public async Task ReadThenForEach_ThenStepReferencesRowCount()
    {
        var runId = Guid.NewGuid();
        var artifact = _fx.Store.Add(_fx.TenantId, ReadTableHostFixture.ProjectId, runId, TableTestFiles.InvoiceCsv(3));
        var (_, version) = await SeedRunAsync(runId, artifact, ("ColumnTypes", "Amount = number"));

        var outcome = await _fx.Host.RunAsync(runId, version, "{}", RunTimeout);

        Assert.Equal(OrchestrationStatus.Completed, outcome.Status);
        Assert.True(outcome.Output!.Succeeded, outcome.RawOutput);
        var calls = _fx.Toolkit.Calls.Where(c => c.RunId == runId).ToList();
        var iterations = calls.Where(c => c.NodeId == "call").ToList();
        Assert.Equal(3, iterations.Count);
        Assert.Equal(new[] { "https://x.test/1.5/2/0/3", "https://x.test/2.5/3/1/3", "https://x.test/3.5/4/2/3" }, iterations.Select(c => c.Properties["Url"]));
        Assert.Equal(new[] { "INV-001", "INV-002", "INV-003" }, iterations.Select(c => c.Properties["Body"]));
        Assert.Equal("3", calls.Single(c => c.NodeId == "after").Properties["Body"]);
        Assert.Contains(_fx.Audit.Records, r => r.Record.RunId == runId && r.Required && r.Record.RowCount == 3);
    }

    /// <summary>Seeds a run whose read node points at an artifact of that run.</summary>
    private async Task<(Guid RunId, Guid VersionId)> SeedRunAsync(Guid runId, Guid artifactId, params (string Key, string Value)[] readProperties)
    {
        var (nodes, edges) = Graph(artifactId, readProperties);
        var (_, version) = await SeedAsync("read", nodes, edges);
        return (runId, version);
    }

    /// <summary>A file of 501 data rows fails the step with TABLE_TOO_MANY_ROWS (never cut short), the loop never starts and the run ends Failed.</summary>
    [Fact]
    public async Task FiveHundredAndOneRows_FailsWithTableTooManyRows()
    {
        var runId = Guid.NewGuid();
        var artifact = _fx.Store.Add(_fx.TenantId, ReadTableHostFixture.ProjectId, runId, TableTestFiles.InvoiceCsv(501));
        var (_, version) = await SeedRunAsync(runId, artifact);

        var outcome = await _fx.Host.RunAsync(runId, version, "{}", RunTimeout);

        Assert.False(outcome.Output!.Succeeded, outcome.RawOutput);
        Assert.Equal("read", outcome.Output.FinalNodeId);
        var history = await _fx.Host.GetHistoryJsonAsync(runId);
        Assert.True((outcome.RawOutput + history).Contains("TABLE_TOO_MANY_ROWS", StringComparison.Ordinal), outcome.RawOutput);
        Assert.DoesNotContain(_fx.Toolkit.Calls, c => c.RunId == runId);
        Assert.Contains(_fx.Audit.Records, r => r.Record.RunId == runId && r.Record.ReasonCode == "TABLE_TOO_MANY_ROWS" && !r.Required);
    }
}
