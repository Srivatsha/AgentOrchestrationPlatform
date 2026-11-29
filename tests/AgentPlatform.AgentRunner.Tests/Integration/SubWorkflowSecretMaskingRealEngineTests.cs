// File: SubWorkflowSecretMaskingRealEngineTests.cs
// build-asset-secrets revision 2 (NEW-1): proof against the REAL engine that a run which calls a sub-workflow
// still renders in the Gateway, and shows the child's secret asset as "[secret withheld]".
//
// What is real: the real WorkflowOrchestration (parent and child, the child started by workflow.call with an
// explicit instance id "<parent>:w1"), the real ResolveAssetsActivity over the real SqlAssetValueSource and a real
// secret row in assets.Assets, a real DurableTask.SqlServer task hub in a private schema (dropped on dispose),
// and, on the Gateway side, the real DurableTaskRunTraceSource (history read through TaskHubClient, children listed
// from the engine's Instances table), the real RunSecretMaskerFactory, the real SqlSecretAssetNameReader, the real
// redactor and URL query remover, and the real RedactingWorkflowRunReader, RunStepDetailsService and
// RunTimelineService. Only the Gateway's database-backed run row reader, the cost ledger reader and the approval
// reader are small fakes (this run has no ledger rows or approvals, and the run row is just the engine's own output).
//
// Why it exists: the unit tests had hand-built histories in which the child's SubOrchestrationInstanceCreated event
// carried the child's instance id. The real engine writes that event with an EMPTY InstanceId and the engine's
// history has no other record of the child, so the first fix failed closed for every run that used a sub-workflow.

namespace AgentPlatform.AgentRunner.Tests.Integration;

using System.Text.Json;

using AgentPlatform.AgentRunner.Tests.TestSupport;
using AgentPlatform.Observability.Application.Services;
using AgentPlatform.WebApiGateway.Application.Interfaces;
using AgentPlatform.WebApiGateway.Application.Models;
using AgentPlatform.WebApiGateway.Application.Services;
using AgentPlatform.WebApiGateway.Domain.Enums;
using AgentPlatform.WebApiGateway.Domain.ValueObjects;
using AgentPlatform.WebApiGateway.Infrastructure.ExternalServices;

using RunSummary = AgentPlatform.WebApiGateway.Application.Dtos.RunSummary;
using RunDetails = AgentPlatform.WebApiGateway.Application.Dtos.RunDetails;
using RunListFilter = AgentPlatform.WebApiGateway.Application.Dtos.RunListFilter;

using DurableTask.Core;

using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging.Abstractions;

using Xunit;

using static AgentPlatform.AgentRunner.Tests.TestSupport.ControlFlowSeeding;

/// <summary>Runs a real parent and child workflow on the real engine and reads them back through the Gateway's masking path.</summary>
public sealed class SubWorkflowSecretMaskingRealEngineTests : IAsyncLifetime
{
    private const string Secret = "tok-CHILD-SECRET-7731-xQ";
    private const string Marker = "[secret withheld]";
    private static readonly TimeSpan RunTimeout = TimeSpan.FromSeconds(90);

    private readonly ExecutionLog _log = new();
    private readonly SqlTestSupport.RowSet _rows = new();
    private readonly string _assetName = "ChildSecret" + Guid.NewGuid().ToString("N")[..8]; // unique: Test Main is shared (queue step 16)
    private InProcessDtfHost _host = null!;
    private Guid _tenantId;

    /// <inheritdoc />
    public async Task InitializeAsync()
    {
        await using var connection = await SqlTestSupport.OpenConnectionAsync();
        _tenantId = await SqlTestSupport.SeedTenantAsync(connection, "Test Main");
        _rows.AddAssets(_tenantId, _assetName);
        await using var command = connection.CreateCommand();
        command.CommandText =
            "INSERT INTO assets.Assets (TenantId, ProjectId, Name, AssetTypeId, TextValue, IsSecret) VALUES (@T, NULL, @N, 1, @V, 1);";
        command.Parameters.AddWithValue("@T", _tenantId);
        command.Parameters.AddWithValue("@N", _assetName);
        command.Parameters.AddWithValue("@V", Secret);
        await command.ExecuteNonQueryAsync();
        _host = await InProcessDtfHost.StartAsync(AllExecutors(_log));
    }

    /// <inheritdoc />
    public async Task DisposeAsync()
    {
        await _host.DisposeAsync();
        await _rows.DisposeAsync();
    }

    /// <summary>The Gateway's run row reader, reduced to what the engine says about the finished run.</summary>
    private sealed class EngineRunReader : IWorkflowRunReader
    {
        private readonly RunSummary _run;

        /// <summary>Creates the reader over one finished run.</summary>
        public EngineRunReader(RunSummary run) => _run = run;

        /// <inheritdoc />
        public Task<RunSummary> GetAsync(RunId runId, TenantId tenantId, CancellationToken cancellationToken = default) => Task.FromResult(_run);

        /// <inheritdoc />
        public Task<IReadOnlyList<RunSummary>> ListAsync(TenantId tenantId, RunListFilter filter, int pageSize, int offset, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<RunSummary>>(new[] { _run });
    }

    /// <summary>No ledger rows.</summary>
    private sealed class NoUsage : IRunStepUsageReader
    {
        /// <inheritdoc />
        public Task<StepUsageLedger> ReadAsync(RunId runId, TenantId tenantId, string nodeId, DateTime from, DateTime? to, CancellationToken cancellationToken = default) =>
            Task.FromResult(new StepUsageLedger(Array.Empty<StepUsageCall>(), 0, 0, 0, 0m, false));
    }

    /// <summary>No approvals.</summary>
    private sealed class NoApprovals : IRunApprovalWaitReader
    {
        /// <inheritdoc />
        public Task<RunApprovalWait?> GetPendingAsync(RunId runId, TenantId tenantId, CancellationToken cancellationToken = default) => Task.FromResult<RunApprovalWait?>(null);
    }

    /// <summary>Seeds a child that binds the secret asset and returns it, and a parent that calls it (and optionally runs a test.echo node after it).</summary>
    /// <param name="withAfterNode">True to put a test.echo node after the call, so the child's output reaches a step input as its previous output.</param>
    private async Task<Guid> SeedParentAsync(bool withAfterNode)
    {
        await using var connection = await SqlTestSupport.OpenConnectionAsync();
        var (childWorkflowId, _) = await SeedWorkflowAsync(
            connection, _tenantId, Guid.NewGuid(), "c1",
            new[] { N("c1", "transform.set", ("Fields", "echoed = {{assets." + _assetName + "}}")), N("cend", "terminal") },
            new[] { E("c1", "cend") }, rows: _rows);
        var (_, parentVersion) = withAfterNode
            ? await SeedWorkflowAsync(
                connection, _tenantId, Guid.NewGuid(), "call",
                new[] { N("call", "workflow.call", ("TargetWorkflowId", childWorkflowId.ToString())), N("after", "test.echo"), N("end", "terminal") },
                new[] { E("call", "after", "OnSuccess"), E("after", "end") }, rows: _rows)
            : await SeedWorkflowAsync(
                connection, _tenantId, Guid.NewGuid(), "call",
                new[] { N("call", "workflow.call", ("TargetWorkflowId", childWorkflowId.ToString())), N("end", "terminal") },
                new[] { E("call", "end", "OnSuccess") }, rows: _rows);
        return parentVersion;
    }

    /// <summary>Runs a parent on the real engine, started the way the Gateway starts runs today (cancellation-aware, so the child gets the explicit id "run:w1").</summary>
    /// <param name="parentVersion">The seeded parent version.</param>
    private async Task<(Guid RunId, RunOutcome Outcome, string History)> RunParentAsync(Guid parentVersion)
    {
        var runId = Guid.NewGuid();
        await _host.StartAsync(runId, parentVersion, "{}", cancellationAware: true, runStatusAware: true);
        var outcome = await _host.WaitAsync(runId, RunTimeout);
        Assert.True(outcome.Output!.Succeeded, outcome.Output.OutputSummary);
        return (runId, outcome, await _host.GetHistoryJsonAsync(runId));
    }

    /// <summary>The Gateway's read services over the real engine, the real masker factory and the real name reader.</summary>
    private sealed record Gateway(DurableTaskRunTraceSource Trace, RunSecretMaskerFactory Factory, RunPayloadRedactor Redactor, RedactingWorkflowRunReader Reader);

    private Gateway BuildGateway(Guid runId, string? rawOutput)
    {
        var trace = new DurableTaskRunTraceSource(_host.Client, SqlTestSupport.ConnectionString, _host.Schema);
        var factory = new RunSecretMaskerFactory(new SqlSecretAssetNameReader(SqlTestSupport.ConnectionString), trace, NullLogger<RunSecretMaskerFactory>.Instance);
        var redactor = new RunPayloadRedactor(new ObservabilityRunTextRedactionFilterAdapter(new DefaultRedactionFilter()), NullLogger<RunPayloadRedactor>.Instance);
        var rawRun = new RunSummary(
            new RunId(runId), RunStatus.Completed, new WorkflowVersionId(Guid.NewGuid()), DateTime.UtcNow.AddMinutes(-1), DateTime.UtcNow, rawOutput,
            new RunDetails(null, "parent", 1, null, null, "Manual", null, false, null, $"{{\"echo\":\"{Secret}\"}}"));
        return new Gateway(trace, factory, redactor, new RedactingWorkflowRunReader(new EngineRunReader(rawRun), redactor, trace, factory));
    }

    /// <summary>
    /// A run whose child workflow binds a secret asset and returns it, read back through the Gateway: run detail (output and
    /// input), the timeline and step details all render (nothing withheld) and show the child's secret as the marker.
    /// </summary>
    [Fact]
    public async Task RunCallingASubWorkflow_Renders_AndMasksTheChildsSecret_ThroughTheRealEngine()
    {
        var tenant = new TenantId(_tenantId);

        // Run A: call then terminal, so the child's output is the run's output.
        var (runId, outcome, history) = await RunParentAsync(await SeedParentAsync(withAfterNode: false));
        var gateway = BuildGateway(runId, outcome.RawOutput);

        // The facts this test exists for: the real engine's history names no child, the Instances table does, and the secret is really in the data.
        using (var events = JsonDocument.Parse(history))
        {
            var created = events.RootElement.EnumerateArray().Where(e => e.GetProperty("EventType").GetInt32() == 7).ToList();
            Assert.Single(created);
            Assert.Equal(string.Empty, created[0].TryGetProperty("InstanceId", out var id) ? id.GetString() ?? string.Empty : string.Empty);
        }

        Assert.Contains(Secret, outcome.RawOutput);
        Assert.Equal(new[] { $"{runId}:w1" }, await gateway.Trace.GetChildInstanceIdsAsync(runId.ToString()));

        var masker = await gateway.Factory.CreateAsync(history, tenant);
        Assert.False(masker.IsInert, "the masker found the child's secret");
        Assert.NotNull(masker.Mask("{\"ok\":true}")); // not failed closed

        var run = await gateway.Reader.GetAsync(new RunId(runId), tenant);
        var timeline = await new RunTimelineService(gateway.Reader, gateway.Trace, new NoApprovals(), gateway.Redactor, gateway.Factory).GetTimelineAsync(new RunId(runId), tenant);
        var callStep = await new RunStepDetailsService(gateway.Reader, gateway.Trace, new NoUsage(), gateway.Redactor, gateway.Factory).GetStepDetailsAsync(new RunId(runId), tenant, "call", 1);

        // (a) renders: not withheld, fields present.
        Assert.False(run.OutputWithheld);
        Assert.False(run.InputWithheld);
        Assert.NotNull(run.OutputPayloadJson);
        Assert.NotNull(run.Details!.InputPayloadJson);
        Assert.True(timeline.HistoryAvailable);
        Assert.NotNull(timeline.OutcomeSummary);
        Assert.NotEmpty(timeline.Nodes);
        Assert.All(timeline.Nodes, n => Assert.NotNull(n.Summary));
        Assert.NotNull(callStep);
        Assert.False(callStep!.InputWithheld);
        Assert.False(callStep.OutputWithheld);

        // (b) the child's secret is the marker.
        Assert.Contains(Marker, run.OutputPayloadJson);
        Assert.Contains(Marker, run.Details.InputPayloadJson);

        // Run B: call, then a test.echo node whose step input carries the child's output as its previous output.
        var (runB, outcomeB, historyB) = await RunParentAsync(await SeedParentAsync(withAfterNode: true));
        var gatewayB = BuildGateway(runB, outcomeB.RawOutput);
        Assert.Contains(Secret, historyB); // the child's result is recorded in the parent's own history, so the step input really holds it
        var after = await new RunStepDetailsService(gatewayB.Reader, gatewayB.Trace, new NoUsage(), gatewayB.Redactor, gatewayB.Factory).GetStepDetailsAsync(new RunId(runB), tenant, "after", 1);
        Assert.NotNull(after);
        Assert.False(after!.InputWithheld);
        Assert.False(after.OutputWithheld);
        Assert.NotNull(after.Input);
        Assert.Contains(Marker, after.Input);

        var everything = JsonSerializer.Serialize(run) + JsonSerializer.Serialize(timeline) + JsonSerializer.Serialize(callStep) + JsonSerializer.Serialize(after);
        Assert.DoesNotContain(Secret, everything);
        Assert.DoesNotContain(Secret, Uri.EscapeDataString(everything));
    }
}
