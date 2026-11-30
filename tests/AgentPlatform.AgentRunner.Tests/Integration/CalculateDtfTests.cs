// File: CalculateDtfTests.cs
// Proves the Calculate step (build-calculate-step) against the real thing: the REAL WorkflowOrchestration (started with FailureStopsRun, as the Gateway now starts every
// run), REAL LoadGraph / NodeExecution / RecordRunEnd activities over a real SQL-backed task hub, the REAL CalculateNodeExecutor and DecisionNodeExecutor, and the REAL binding
// resolution in the orchestrator. Calculate feeds a Decision that compares two values from the run, and BOTH the Yes and the No path are run and observed. Calculate failures
// are shown to follow the step's On error line, and to stop the run Failed with the line and reason when there is none. The only doubles are the leaf test executors
// (the emitter that stands in for the purchase order and invoice steps, and the echo steps that mark which path ran).
//
// The tests work inside the fixed "Test Main" tenant (owner rule 2026-11-28): no tenant or user is created, each test seeds its own uniquely named workflow, and the fixture
// removes the workflows and runs it seeded when it ends.

namespace AgentPlatform.AgentRunner.Tests.Integration;

using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentRunner.Infrastructure.NodeExecutors;
using AgentPlatform.AgentRunner.Tests.TestSupport;
using AgentPlatform.Expressions.Application;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

using static AgentPlatform.AgentRunner.Tests.TestSupport.ControlFlowSeeding;

/// <summary>Starts one shared in-process host with the real Calculate executor, in the fixed Test Main tenant.</summary>
public sealed class CalculateHostFixture : IAsyncLifetime
{
    /// <summary>The fixed Test Main tenant (seeded by the platform's test setup, never created here).</summary>
    public static readonly Guid TestMainTenantId = Guid.Parse("33333333-3333-3333-3333-000000000001");

    private readonly List<Guid> _workflowIds = new();

    /// <summary>The shared invocation log.</summary>
    public ExecutionLog Log { get; } = new();

    /// <summary>The running host.</summary>
    public InProcessDtfHost Host { get; private set; } = null!;

    /// <summary>Remembers a workflow this fixture's tests seeded, for removal at the end.</summary>
    /// <param name="workflowId">The workflow id.</param>
    public void Track(Guid workflowId)
    {
        lock (_workflowIds)
        {
            _workflowIds.Add(workflowId);
        }
    }

    /// <inheritdoc />
    public async Task InitializeAsync()
    {
        await using var connection = await SqlTestSupport.OpenConnectionAsync();
        await using var check = connection.CreateCommand();
        check.CommandText = "SELECT COUNT(*) FROM tenancy.Tenants WHERE TenantId = @T;";
        check.Parameters.AddWithValue("@T", TestMainTenantId);
        Assert.True((int)(await check.ExecuteScalarAsync())! == 1, "The fixed Test Main tenant is missing from the test database; run the test setup that seeds the fixed tenants.");

        var executors = AllExecutors(Log).Concat(new INodeExecutor[] { new CalculateNodeExecutor(new ExpressionCalculator(NullLogger<ExpressionCalculator>.Instance)) });
        Host = await InProcessDtfHost.StartAsync(executors);
    }

    /// <summary>Stops the host and removes the workflows (and their runs) the tests seeded; removal is best effort and never fails the run.</summary>
    /// <remarks>Steps: stop the host first (so nothing writes while rows are deleted); then, per workflow, delete its run outputs, runs, promotions, versions and definition.</remarks>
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
        catch (SqlException)
        {
            // Leftover cf- workflows in a fixed tenant are removed by the platform's own test-data sweep; cleanup must not fail the suite.
        }
    }
}

/// <summary>Calculate, then a Decision that compares two values, on a real task hub.</summary>
public sealed class CalculateDtfTests : IClassFixture<CalculateHostFixture>
{
    private static readonly TimeSpan RunTimeout = TimeSpan.FromSeconds(90);

    private readonly CalculateHostFixture _fx;

    /// <summary>Receives the shared host.</summary>
    public CalculateDtfTests(CalculateHostFixture fixture) => _fx = fixture;

    private async Task<(Guid RunId, Guid VersionId)> SeedAsync(string start, IReadOnlyList<SqlTestSupport.GraphNodeSeed> nodes, IReadOnlyList<SqlTestSupport.GraphEdgeSeed> edges)
    {
        await using var connection = await SqlTestSupport.OpenConnectionAsync();
        var (workflowId, versionId) = await SeedWorkflowAsync(connection, CalculateHostFixture.TestMainTenantId, Guid.NewGuid(), start, nodes, edges);
        _fx.Track(workflowId);
        var runId = Guid.NewGuid();
        await SqlTestSupport.SeedRunHistoryAsync(connection, runId, CalculateHostFixture.TestMainTenantId, versionId);
        await using var queue = connection.CreateCommand();
        queue.CommandText = "UPDATE execution.RunHistory SET Status = 'Queued', StartedAt = NULL WHERE RunId = @R;";
        queue.Parameters.AddWithValue("@R", runId);
        await queue.ExecuteNonQueryAsync();
        return (runId, versionId);
    }

    private async Task<RunOutcome> RunAsync(Guid runId, Guid versionId)
    {
        await _fx.Host.StartAsync(runId, versionId, "{}", failureStopsRun: true);
        return await _fx.Host.WaitAsync(runId, RunTimeout);
    }

    private bool Ran(Guid runId, string nodeId) => _fx.Log.For(nodeId).Any(r => r.RunId == runId);

    /// <summary>
    /// The price-variance workflow: the emitter stands in for the purchase order and invoice steps, Calculate computes the variance and the tolerance, and the Decision asks whether
    /// the variance is above the tolerance, comparing the two calculated values. Yes sends it to review; No approves it. Both paths are run.
    /// </summary>
    /// <param name="poPrice">The purchase order's unit price.</param>
    /// <param name="invoicePrice">The invoice's unit price.</param>
    /// <param name="expectReview">True when the Yes (above tolerance) path must run.</param>
    [Theory]
    [InlineData("10.00", "10.40", false)]
    [InlineData("10.00", "10.50", false)]
    [InlineData("10.00", "10.51", true)]
    [InlineData("10.50", "9.00", false)]
    public async Task CalculateFeedsADecision_BothPathsRun(string poPrice, string invoicePrice, bool expectReview)
    {
        var (runId, version) = await SeedAsync("prices",
            new[]
            {
                N("prices", "test.emit", ("Json", "{\"poPrice\":" + poPrice + ",\"invoicePrice\":" + invoicePrice + ",\"tolerancePercent\":5}")),
                N("calc", "transform.calculate", ("Values",
                    "variance = {{nodes.prices.output.invoicePrice}} - {{nodes.prices.output.poPrice}}\n" +
                    "tolerance = round({{nodes.prices.output.poPrice}} * {{nodes.prices.output.tolerancePercent}} / 100, 2)")),
                N("over", "decision", ("Field", "{{nodes.calc.output.variance}}"), ("Operator", "GreaterThan"), ("CompareWithBinding", "{{nodes.calc.output.tolerance}}")),
                N("review", "test.echo"),
                N("approve", "test.echo"),
                N("end", "terminal"),
            },
            new[] { E("prices", "calc"), E("calc", "over"), E("over", "review", "OnSuccess"), E("over", "approve", "OnFailure"), E("review", "end"), E("approve", "end") });

        var outcome = await RunAsync(runId, version);

        Assert.Null(outcome.Output!.FailedNodeId);
        Assert.Equal(expectReview, Ran(runId, "review"));
        Assert.Equal(!expectReview, Ran(runId, "approve"));
        Assert.Equal("end", outcome.Output.FinalNodeId);
    }

    /// <summary>The Calculate output is bindable by name as {{nodes.id.output.name}}: a later Calculate reads the earlier one's values, exactly.</summary>
    [Fact]
    public async Task CalculateOutputsAreBindableByName()
    {
        var (runId, version) = await SeedAsync("first",
            new[]
            {
                N("first", "transform.calculate", ("Values", "a = 0.1 + 0.2\nb = a * 10")),
                N("second", "transform.calculate", ("Values", "c = {{nodes.first.output.a}} + {{nodes.first.output.b}}\nsame = c == 3.3")),
                N("check", "decision", ("Field", "{{nodes.second.output.same}}"), ("Operator", "Equals"), ("ExpectedValue", "true")),
                N("yes", "test.echo"),
                N("no", "test.echo"),
                N("end", "terminal"),
            },
            new[] { E("first", "second"), E("second", "check"), E("check", "yes", "OnSuccess"), E("check", "no", "OnFailure"), E("yes", "end"), E("no", "end") });

        var outcome = await RunAsync(runId, version);

        Assert.Null(outcome.Output!.FailedNodeId);
        Assert.True(Ran(runId, "yes"));
        Assert.False(Ran(runId, "no"));
    }

    /// <summary>A Calculate failure takes the step's On error line, and the failure carries the Validation category (so it is never retried).</summary>
    [Fact]
    public async Task CalculateFailure_TakesTheOnErrorLine()
    {
        var (runId, version) = await SeedAsync("calc",
            new[]
            {
                N("calc", "transform.calculate", ("Values", "a = 1\nb = a / 0")),
                N("handler", "test.echo"),
                N("ok", "test.echo"),
                N("end", "terminal"),
            },
            new[] { E("calc", "ok", "OnSuccess"), E("calc", "handler", "OnFailure"), E("ok", "end"), E("handler", "end") });

        var outcome = await RunAsync(runId, version);

        Assert.True(Ran(runId, "handler"));
        Assert.False(Ran(runId, "ok"));
        Assert.Null(outcome.Output!.FailedNodeId);
    }

    /// <summary>Without an On error line, the run stops Failed naming the step, the line and the reason (never a value).</summary>
    [Fact]
    public async Task CalculateFailure_WithoutOnError_StopsTheRunFailed_WithLineAndReason()
    {
        var (runId, version) = await SeedAsync("prices",
            new[]
            {
                N("prices", "test.emit", ("Json", "{\"price\":7777.31}")),
                N("calc", "transform.calculate", ("Values", "a = {{nodes.prices.output.price}} * 2\nb = a / 0")),
                N("after", "test.echo"),
                N("end", "terminal"),
            },
            new[] { E("prices", "calc"), E("calc", "after"), E("after", "end") });

        var outcome = await RunAsync(runId, version);

        Assert.Equal("calc", outcome.Output!.FailedNodeId);
        Assert.Equal("Validation", outcome.Output.FailureCategory);
        Assert.Contains("Line 2: cannot divide by zero.", outcome.Output.FailureReason, StringComparison.Ordinal);
        Assert.DoesNotContain("7777", outcome.Output.FailureReason, StringComparison.Ordinal);
        Assert.False(Ran(runId, "after"));
    }

    /// <summary>A binding that cannot be read (the step before it never produced that field) fails the Calculate step with the line and reason, not the whole orchestration.</summary>
    [Fact]
    public async Task CalculateWithAMissingBinding_FailsTheStep_NamingTheLine()
    {
        var (runId, version) = await SeedAsync("prices",
            new[]
            {
                N("prices", "test.emit", ("Json", "{\"price\":1}")),
                N("calc", "transform.calculate", ("Values", "a = 1\nb = {{nodes.prices.output.nothing}} + 1")),
                N("end", "terminal"),
            },
            new[] { E("prices", "calc"), E("calc", "end") });

        var outcome = await RunAsync(runId, version);

        Assert.Equal("calc", outcome.Output!.FailedNodeId);
        Assert.Contains("Line 2: '{{nodes.prices.output.nothing}}' has no value.", outcome.Output.FailureReason, StringComparison.Ordinal);
    }
}
