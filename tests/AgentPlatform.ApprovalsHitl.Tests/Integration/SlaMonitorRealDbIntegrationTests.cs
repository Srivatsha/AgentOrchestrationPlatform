// File: SlaMonitorRealDbIntegrationTests.cs
// Real-database proof of two things the fake-clock unit tests (Services/SlaMonitorSweepServiceTests.cs)
// cannot prove on their own, since they use fakes throughout: (1) EfApprovalTaskStore.
// GetOwningTenantIdAsync's marker-commented .IgnoreQueryFilters() override genuinely is what lets
// the SLA sweep - which runs with NO ambient tenant, exactly like the real Worker host - read
// execution.RunHistory.TenantId at all, proven both by showing it succeeds from a tenant-free
// context AND by showing the SAME read throws TenantContextNotSetException without that override;
// (2) SlaMonitorSweepService really writes a real hitl.SlaEscalations row when run against the
// real schema with a fake clock advanced past a real, seeded task's deadline - fusing this
// chunk's two "SLA monitor" Definition of Done requirements (fake clock; real SlaEscalations
// writes) into one real, end-to-end proof.
//
// Seeding uses a shared IClassFixture, not per-class IAsyncLifetime - see
// ApprovalTaskStoreIntegrationTests.cs's header for why.

namespace AgentPlatform.ApprovalsHitl.Tests.Integration;

using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

using AgentPlatform.MultiTenancy.Domain.Exceptions;
using AgentPlatform.ApprovalsHitl.Application.Options;
using AgentPlatform.ApprovalsHitl.Application.Services;
using AgentPlatform.ApprovalsHitl.Domain.Entities;
using AgentPlatform.ApprovalsHitl.Domain.ValueObjects;
using AgentPlatform.ApprovalsHitl.Infrastructure.ExternalServices;
using AgentPlatform.ApprovalsHitl.Infrastructure.Persistence;
using AgentPlatform.ApprovalsHitl.Tests.Fakes;

using Xunit;

/// <summary>Seeds, once per test run, a tenant/workflow-version/run plus a user holding the default "Admin" escalation role.</summary>
public sealed class SlaMonitorRealDbIntegrationFixture : IAsyncLifetime
{
    /// <summary>The tenant every test in this class runs against.</summary>
    public Guid TenantId { get; private set; }

    /// <summary>A real run under <see cref="TenantId"/>.</summary>
    public Guid RunId { get; private set; }

    /// <summary>A real user holding the "Admin" role (the default <see cref="ApprovalsHitlOptions.EscalationRoleName"/>) in <see cref="TenantId"/>.</summary>
    public Guid ManagerUserId { get; private set; }

    /// <inheritdoc />
    public async Task InitializeAsync()
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();

        TenantId = await TestSupport.SeedTenantAsync(connection, $"ApprovalsHitl IT SlaMonitor {Guid.NewGuid():N}");
        var workflowVersionId = await TestSupport.SeedWorkflowVersionAsync(connection, TenantId, $"ApprovalsHitl IT SlaWorkflow {Guid.NewGuid():N}");
        RunId = await TestSupport.SeedRunHistoryAsync(connection, TenantId, workflowVersionId);

        ManagerUserId = await TestSupport.SeedUserAsync(connection, TenantId, "Escalation Manager");
        await TestSupport.GrantRoleAsync(connection, TenantId, ManagerUserId, "Admin");
    }

    /// <inheritdoc />
    public Task DisposeAsync() => Task.CompletedTask;
}

/// <summary>Real-database tests for the SLA monitor sweep and its tenant-free RunHistory read.</summary>
public sealed class SlaMonitorRealDbIntegrationTests : IClassFixture<SlaMonitorRealDbIntegrationFixture>
{
    private readonly SlaMonitorRealDbIntegrationFixture _fixture;

    /// <summary>Creates the test class, receiving the once-per-run seeded fixture from xUnit.</summary>
    public SlaMonitorRealDbIntegrationTests(SlaMonitorRealDbIntegrationFixture fixture)
    {
        _fixture = fixture;
    }

    /// <summary>
    /// PROVES THE OVERRIDE IS LOAD-BEARING, NOT INCIDENTAL: reading RunHistory.TenantId directly
    /// (no .IgnoreQueryFilters()) from a context with no ambient tenant throws
    /// TenantContextNotSetException - exactly the failure EfApprovalTaskStore.
    /// GetOwningTenantIdAsync's marker-commented override exists to avoid for the real Worker.
    ///
    /// REAL FINDING, kept as a comment rather than fixed away: EF Core's query pipeline evaluates
    /// the global filter's captured parameter expression (accessor.Current) INSIDE its own
    /// ParameterExtractingExpressionVisitor, and wraps whatever that evaluation throws in a plain
    /// InvalidOperationException ("An exception was thrown while attempting to evaluate a LINQ
    /// query parameter expression") - the real TenantContextNotSetException survives only as
    /// .InnerException, never as the exception LINQ callers actually see. This is an EF Core
    /// implementation detail of query COMPILATION, not something this component's own code (which
    /// never calls this unfiltered form in production - see GetOwningTenantIdAsync's real
    /// .IgnoreQueryFilters() call) needs to work around; this test asserts on the real, wrapped
    /// shape rather than a wrong expectation.
    /// </summary>
    [Fact]
    public async Task RunHistoryRead_WithoutIgnoreQueryFilters_FromTenantFreeContext_Throws()
    {
        await using var db = TestSupport.BuildTenantFreeContext();
        var runId = _fixture.RunId;

        var wrapper = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            db.RunHistory.Where(rh => rh.RunId == runId).Select(rh => rh.TenantId).SingleAsync());

        Assert.IsType<TenantContextNotSetException>(wrapper.InnerException);
    }

    /// <summary>The real GetOwningTenantIdAsync, WITH its .IgnoreQueryFilters() override, succeeds from a tenant-free context - the exact shape the real Worker host uses.</summary>
    [Fact]
    public async Task GetOwningTenantIdAsync_FromTenantFreeContext_Succeeds()
    {
        await using var db = TestSupport.BuildTenantFreeContext();
        var store = new EfApprovalTaskStore(db);

        var resolvedTenantId = await store.GetOwningTenantIdAsync(new RunId(_fixture.RunId));

        Assert.Equal(_fixture.TenantId, resolvedTenantId);
    }

    /// <summary>
    /// End-to-end, real-database proof: a real Pending task seeded past its SLA deadline (per a
    /// fake clock - no real elapsed time anywhere in this test) is escalated by a real
    /// SlaMonitorSweepService running against a tenant-free context, producing a real
    /// hitl.SlaEscalations row read back directly via ADO.NET.
    /// </summary>
    [Fact]
    public async Task RunSweepAsync_RealBreachedTask_WritesRealSlaEscalationRow()
    {
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));

        await using var seedDb = TestSupport.BuildTenantScopedContext(_fixture.TenantId);
        var seedStore = new EfApprovalTaskStore(seedDb);
        var task = ApprovalTask.Create(new RunId(_fixture.RunId), "spend-approval", AssigneeRule.Role("Approver"), TimeSpan.FromHours(1), clock.GetUtcNow());
        await seedStore.InsertAsync(task);

        clock.Advance(TimeSpan.FromHours(2));

        await using var sweepDb = TestSupport.BuildTenantFreeContext();
        var sweepTaskStore = new EfApprovalTaskStore(sweepDb);
        var escalationStore = new EfSlaEscalationStore(sweepDb);
        var assigneeResolver = new EfAssigneeResolutionService(sweepDb);
        var dispatcher = new RecordingNotificationDispatcher();
        var sweep = new SlaMonitorSweepService(sweepTaskStore, escalationStore, assigneeResolver, dispatcher, clock, Options.Create(new ApprovalsHitlOptions()), NullLogger<SlaMonitorSweepService>.Instance);

        var escalatedCount = await sweep.RunSweepAsync(CancellationToken.None);

        Assert.True(escalatedCount >= 1);
        await AssertRealEscalationRowExistsAsync(task.ApprovalTaskId.Value, _fixture.ManagerUserId);
    }

    /// <summary>Reads hitl.SlaEscalations back directly via ADO.NET (never through this component's own store) to confirm a real row was written.</summary>
    private static async Task AssertRealEscalationRowExistsAsync(Guid taskId, Guid expectedEscalatedTo)
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();

        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT EscalatedTo FROM hitl.SlaEscalations WHERE ApprovalTaskId = @TaskId;";
        command.Parameters.AddWithValue("@TaskId", taskId);

        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync(), "Expected a real hitl.SlaEscalations row for the breached task.");
        Assert.Equal(expectedEscalatedTo, reader.GetGuid(0));
    }

    /// <summary>Records every dispatched task without touching a real notification channel.</summary>
    private sealed class RecordingNotificationDispatcher : Application.Interfaces.INotificationDispatcher
    {
        /// <summary>Does nothing - this test asserts on the real hitl.SlaEscalations row, not on notification delivery.</summary>
        public Task DispatchAsync(ApprovalTask task, Guid tenantId, CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
