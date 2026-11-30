// File: SlaMonitorRealDbIntegrationTests.cs
// Real-database proof of two things the fake-clock unit tests (Services/SlaMonitorSweepServiceTests.cs)
// cannot prove on their own, since they use fakes throughout: (1) EfApprovalTaskStore.
// GetOwningTenantIdAsync's marker-commented IgnoreQueryFilters() override genuinely is what lets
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

    /// <summary>A real user holding the Admin persona (personas.manage, the escalation recipient) in <see cref="TenantId"/>.</summary>
    public Guid ManagerUserId { get; private set; }

    private IAsyncDisposable _hold = null!;

    /// <inheritdoc />
    public async Task InitializeAsync()
    {
        _hold = await TestSupport.HoldTenantsAsync();
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();

        TenantId = await TestSupport.SeedTenantAsync(connection, "SlaMonitor");
        var workflowVersionId = await TestSupport.SeedWorkflowVersionAsync(connection, TenantId, $"ApprovalsHitl IT SlaWorkflow {Guid.NewGuid():N}");
        RunId = await TestSupport.SeedRunHistoryAsync(connection, TenantId, workflowVersionId);

        ManagerUserId = await TestSupport.SeedUserAsync(connection, TenantId, "Escalation Manager");
        await TestSupport.GrantRoleAsync(connection, TenantId, ManagerUserId, "Admin");
    }

    /// <summary>Releases the tenant hold, which purges the runs, tasks and escalations these tests made.</summary>
    public async Task DisposeAsync() => await _hold.DisposeAsync();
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
    /// (no IgnoreQueryFilters()) from a context with no ambient tenant throws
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
    /// IgnoreQueryFilters() call) needs to work around; this test asserts on the real, wrapped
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

    /// <summary>The real GetOwningTenantIdAsync, WITH its IgnoreQueryFilters() override, succeeds from a tenant-free context - the exact shape the real Worker host uses.</summary>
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
        var sweep = new SlaMonitorSweepService(sweepTaskStore, escalationStore, assigneeResolver, dispatcher, clock, NullLogger<SlaMonitorSweepService>.Instance);

        var escalatedCount = await sweep.RunSweepAsync(CancellationToken.None);

        Assert.True(escalatedCount >= 1);
        await AssertRealEscalationRowExistsAsync(task.ApprovalTaskId.Value, _fixture.ManagerUserId);
    }

    /// <summary>
    /// One pending row with an unparseable assignee ("any") sits among good breached rows: the sweep must skip
    /// it (no throw), still escalate the good ones, and write no escalation row for the bad one.
    /// </summary>
    /// <remarks>
    /// Steps:
    /// 1. Seed a good task, insert a bad row (AssigneeRule 'any') by raw SQL, seed a second good task, all past SLA.
    /// 2. Run the real sweep against a tenant-free context with a logger-aware store.
    /// 3. Assert both good tasks have an escalation row and the bad one has none; then cancel the bad row so it cannot leak into other tests.
    /// </remarks>
    [Fact]
    public async Task RunSweepAsync_OneUnreadableRowAmongGoodOnes_SkipsItAndEscalatesTheRest()
    {
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        await using var seedDb = TestSupport.BuildTenantScopedContext(_fixture.TenantId);
        var seedStore = new EfApprovalTaskStore(seedDb);
        var goodBefore = ApprovalTask.Create(new RunId(_fixture.RunId), "bad-row-before", AssigneeRule.Role("Approver"), TimeSpan.FromHours(1), clock.GetUtcNow());
        await seedStore.InsertAsync(goodBefore);
        var badId = Guid.NewGuid();
        await using (var connection = new SqlConnection(TestSupport.ConnectionString))
        {
            await connection.OpenAsync();
            await using var insert = connection.CreateCommand();
            insert.CommandText = "INSERT INTO hitl.ApprovalTasks (ApprovalTaskId, RunId, NodeId, Status, AssigneeRule, SlaDeadline, CreatedAt) VALUES (@Id, @RunId, 'bad-row', 'Pending', 'any', @Deadline, @Created);";
            insert.Parameters.AddWithValue("@Id", badId);
            insert.Parameters.AddWithValue("@RunId", _fixture.RunId);
            insert.Parameters.AddWithValue("@Deadline", clock.GetUtcNow().UtcDateTime.AddHours(1));
            insert.Parameters.AddWithValue("@Created", clock.GetUtcNow().UtcDateTime);
            await insert.ExecuteNonQueryAsync();
        }

        var goodAfter = ApprovalTask.Create(new RunId(_fixture.RunId), "bad-row-after", AssigneeRule.Role("Approver"), TimeSpan.FromHours(1), clock.GetUtcNow());
        await seedStore.InsertAsync(goodAfter);
        clock.Advance(TimeSpan.FromHours(2));

        try
        {
            await using var sweepDb = TestSupport.BuildTenantFreeContext();
            var sweep = new SlaMonitorSweepService(new EfApprovalTaskStore(sweepDb), new EfSlaEscalationStore(sweepDb), new EfAssigneeResolutionService(sweepDb), new RecordingNotificationDispatcher(), clock, NullLogger<SlaMonitorSweepService>.Instance);

            var escalated = await sweep.RunSweepAsync(CancellationToken.None);

            Assert.True(escalated >= 2);
            await AssertRealEscalationRowExistsAsync(goodBefore.ApprovalTaskId.Value, _fixture.ManagerUserId);
            await AssertRealEscalationRowExistsAsync(goodAfter.ApprovalTaskId.Value, _fixture.ManagerUserId);
            await using var check = new SqlConnection(TestSupport.ConnectionString);
            await check.OpenAsync();
            await using var count = check.CreateCommand();
            count.CommandText = "SELECT COUNT(*) FROM hitl.SlaEscalations WHERE ApprovalTaskId = @Id;";
            count.Parameters.AddWithValue("@Id", badId);
            Assert.Equal(0, (int)(await count.ExecuteScalarAsync())!);
        }
        finally
        {
            await using var cleanup = new SqlConnection(TestSupport.ConnectionString);
            await cleanup.OpenAsync();
            await using var cancel = cleanup.CreateCommand();
            cancel.CommandText = "UPDATE hitl.ApprovalTasks SET Status = 'Cancelled' WHERE ApprovalTaskId = @Id;";
            cancel.Parameters.AddWithValue("@Id", badId);
            await cancel.ExecuteNonQueryAsync();
        }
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
