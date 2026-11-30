// File: ConcurrentResolveIntegrationTests.cs
// THE single most important test file in this chunk: a genuine, real-database proof that
// IApprovalTaskService.ResolveAsync's double-resolve race is closed at the database level, per
// component-technical-specification.md §5's exact Definition of Done wording: "two simultaneous
// ResolveAsync calls on the same task - exactly one succeeds, the other gets
// TaskAlreadyResolvedException."
//
// WHY THIS IS A REAL RACE, NOT TWO SEQUENTIAL CALLS THAT HAPPEN TO PASS: each trial launches two
// independent OS threads (via Task.Run, not two awaits on the same thread), each with its OWN
// ApprovalsHitlDbContext / EfApprovalTaskStore / EfAssigneeResolutionService / EfApprovalAuthorizationService
// stack (EF Core DbContext is not thread-safe, so genuinely concurrent callers in production would
// never share one either - two separate SqlConnections is the honest shape of two separate,
// simultaneous HTTP requests). Both threads build their entire call stack FIRST, then rendezvous
// on a System.Threading.Barrier with exactly 2 participants immediately before the one call that
// matters (service.ResolveAsync) - this maximizes the chance both real UPDATE statements are
// in flight against SQL Server at the same instant, rather than one finishing before the other
// even starts. The whole experiment is repeated NUM_TRIALS times against NUM_TRIALS freshly-seeded
// Pending tasks, so a single lucky (or unlucky) interleaving cannot make this test pass or fail by
// accident - every trial must independently show exactly one winner and one
// TaskAlreadyResolvedException loser.
//
// The real guarantee under test is SQL Server's own row-level X-lock on the UPDATE statement
// EfApprovalTaskStore.TryResolveAsync issues via ExecuteUpdateAsync (see that file's own header) -
// this test would fail immediately if TryResolveAsync were ever reimplemented as a read-then-write
// (both threads would read Status = 'Pending', both would then write, and this test would
// frequently observe BOTH calls reporting success - the exact bug this design closes).

namespace AgentPlatform.ApprovalsHitl.Tests.Integration;

using System.Collections.Concurrent;

using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

using AgentPlatform.ApprovalsHitl.Tests.Fakes;
using AgentPlatform.ApprovalsHitl.Application.Services;
using AgentPlatform.ApprovalsHitl.Domain.Entities;
using AgentPlatform.ApprovalsHitl.Domain.Enums;
using AgentPlatform.ApprovalsHitl.Domain.Exceptions;
using AgentPlatform.ApprovalsHitl.Domain.ValueObjects;
using AgentPlatform.ApprovalsHitl.Infrastructure.ExternalServices;
using AgentPlatform.ApprovalsHitl.Infrastructure.Persistence;

using Xunit;

/// <summary>
/// Real, genuinely-concurrent proof of the double-resolve race guard - see this file's header for
/// exactly how concurrency is forced and why the result is trustworthy.
/// </summary>
public sealed class ConcurrentResolveIntegrationTests : IAsyncLifetime
{
    private const int NumTrials = 10;

    private Guid _tenantId;
    private Guid _workflowVersionId;
    private Guid _approverUserId;

    private IAsyncDisposable _hold = null!;

    /// <summary>Holds Test Settings and seeds one workflow version and one fixed user (with the "Approver" persona) shared by every trial - only the ApprovalTasks/RunHistory rows are re-seeded per trial.</summary>
    public async Task InitializeAsync()
    {
        _hold = await TestSupport.HoldTenantsAsync();
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();

        _tenantId = await TestSupport.SeedTenantAsync(connection, "ConcurrentResolve");
        _workflowVersionId = await TestSupport.SeedWorkflowVersionAsync(connection, _tenantId, $"ApprovalsHitl IT Workflow {Guid.NewGuid():N}");
        _approverUserId = await TestSupport.SeedUserAsync(connection, _tenantId, "Concurrent Resolve Approver");
        await TestSupport.GrantRoleAsync(connection, _tenantId, _approverUserId, "Approver");
    }

    /// <summary>Releases the tenant hold, which purges the rows the trials made.</summary>
    public async Task DisposeAsync() => await _hold.DisposeAsync();

    /// <summary>
    /// Runs <see cref="NumTrials"/> independent trials, each racing two real, concurrent
    /// <c>ApprovalTaskService.ResolveAsync</c> calls (on two separate DbContexts/threads) against
    /// one freshly-seeded Pending task. Every trial must show exactly one
    /// <see cref="ApprovalResolutionTrialResult.Winner"/> and one
    /// <see cref="ApprovalResolutionTrialResult.Loser"/> that failed specifically with
    /// <see cref="TaskAlreadyResolvedException"/> - never both succeeding, never both failing,
    /// never a different exception type.
    /// </summary>
    [Fact]
    public async Task ResolveAsync_TwoGenuinelyConcurrentCallsOnSameTask_ExactlyOneSucceeds()
    {
        for (var trial = 0; trial < NumTrials; trial++)
        {
            var taskId = await SeedPendingTaskAsync();

            var result = await RaceTwoConcurrentResolvesAsync(taskId);

            Assert.True(result.ExactlyOneSucceeded, $"Trial {trial}: expected exactly one of the two concurrent ResolveAsync calls to succeed, but got: [{result.OutcomeA}] and [{result.OutcomeB}].");
            Assert.True(result.OtherThrewTaskAlreadyResolved, $"Trial {trial}: expected the losing call to throw TaskAlreadyResolvedException, but got: [{result.OutcomeA}] and [{result.OutcomeB}].");

            await AssertExactlyOneRowResolvedAsync(taskId);
        }
    }

    /// <summary>Seeds one fresh, real, Pending <c>hitl.ApprovalTasks</c> row (via a real RunHistory row) for a single trial.</summary>
    /// <returns>The new task's identity.</returns>
    private async Task<ApprovalTaskId> SeedPendingTaskAsync()
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        var runId = await TestSupport.SeedRunHistoryAsync(connection, _tenantId, _workflowVersionId);

        await using var db = TestSupport.BuildTenantScopedContext(_tenantId);
        var store = new EfApprovalTaskStore(db);
        var task = ApprovalTask.Create(new RunId(runId), "spend-approval", AssigneeRule.Role("Approver"), TimeSpan.FromHours(1), DateTimeOffset.UtcNow);
        await store.InsertAsync(task);

        return task.ApprovalTaskId;
    }

    /// <summary>
    /// Launches two independent threads, each with its own full ApprovalTaskService stack over its
    /// own DbContext, rendezvousing on a 2-participant Barrier immediately before calling
    /// ResolveAsync - see this file's header for why this genuinely forces concurrent execution of
    /// the real UPDATE statement, not two sequential calls.
    /// </summary>
    /// <param name="taskId">The Pending task both callers race to resolve.</param>
    private async Task<RaceResult> RaceTwoConcurrentResolvesAsync(ApprovalTaskId taskId)
    {
        var barrier = new Barrier(2);
        var eventPublisher = new InMemoryWorkflowEventPublisher(TimeProvider.System);

        var taskA = Task.Run(() => AttemptResolveAsync(taskId, barrier, eventPublisher, "Caller A"));
        var taskB = Task.Run(() => AttemptResolveAsync(taskId, barrier, eventPublisher, "Caller B"));

        var outcomes = await Task.WhenAll(taskA, taskB);
        return new RaceResult(outcomes[0], outcomes[1]);
    }

    /// <summary>
    /// One caller's attempt: builds its own complete, independent stack (its own DbContext -
    /// EF Core DbContext is not thread-safe, so two genuinely concurrent callers in production
    /// never share one either), waits at the barrier for the other caller to be equally ready,
    /// then calls the real, public <c>ApprovalTaskService.ResolveAsync</c>.
    /// </summary>
    private async Task<TrialOutcome> AttemptResolveAsync(ApprovalTaskId taskId, Barrier barrier, InMemoryWorkflowEventPublisher sharedEventPublisher, string callerLabel)
    {
        await using var db = TestSupport.BuildTenantScopedContext(_tenantId);
        var store = new EfApprovalTaskStore(db);
        var assigneeResolver = new EfAssigneeResolutionService(db);
        var authorizationService = new ApprovalAuthorizationService(assigneeResolver, new FakeApprovalProjectAccess());
        var dispatcher = new NoOpDispatcher();
        var service = new ApprovalTaskService(store, dispatcher, authorizationService, sharedEventPublisher, new FakeApprovalProjectAccess(), TimeProvider.System, NullLogger<ApprovalTaskService>.Instance);

        // Rendezvous point: both threads have now fully constructed their independent stacks and
        // are about to make the one call under test - this is what maximizes real overlap of the
        // two UPDATE statements at SQL Server, rather than one finishing before the other begins.
        barrier.SignalAndWait();

        try
        {
            await service.ResolveAsync(taskId, ApprovalDecision.Approved, new UserId(_approverUserId), callerLabel);
            return TrialOutcome.Succeeded;
        }
        catch (TaskAlreadyResolvedException)
        {
            return TrialOutcome.AlreadyResolved;
        }
        catch (Exception ex)
        {
            return TrialOutcome.UnexpectedException(ex);
        }
    }

    /// <summary>Reads the real row back directly (never through this component's own store, so the assertion never trusts the same code path it's verifying) and confirms exactly one resolution was recorded, not a corrupted/double-applied state.</summary>
    /// <param name="taskId">The task both callers raced on.</param>
    private static async Task AssertExactlyOneRowResolvedAsync(ApprovalTaskId taskId)
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();

        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT Status, Comment FROM hitl.ApprovalTasks WHERE ApprovalTaskId = @Id;";
        command.Parameters.AddWithValue("@Id", taskId.Value);

        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        Assert.Equal("Resolved", reader.GetString(0));
        var comment = reader.IsDBNull(1) ? null : reader.GetString(1);
        Assert.True(comment is "Caller A" or "Caller B", $"Expected the winning caller's own comment to be recorded exactly once, got: '{comment}'.");
    }

    /// <summary>No-op INotificationDispatcher - this test does not exercise notification fan-out.</summary>
    private sealed class NoOpDispatcher : Application.Interfaces.INotificationDispatcher
    {
        /// <summary>Does nothing - notification fan-out is out of scope for this test file.</summary>
        public Task DispatchAsync(ApprovalTask task, Guid tenantId, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    /// <summary>One caller's outcome from a single trial.</summary>
    private readonly record struct TrialOutcome(bool Succeeded_, bool AlreadyResolved_, Exception? Unexpected)
    {
        /// <summary>The call completed successfully - this caller won the race.</summary>
        public static readonly TrialOutcome Succeeded = new(true, false, null);

        /// <summary>The call threw <see cref="TaskAlreadyResolvedException"/> - this caller lost the race, as expected.</summary>
        public static readonly TrialOutcome AlreadyResolved = new(false, true, null);

        /// <summary>The call threw some other, unexpected exception - always a test failure.</summary>
        /// <param name="ex">The unexpected exception.</param>
        public static TrialOutcome UnexpectedException(Exception ex) => new(false, false, ex);

        /// <summary>Renders this outcome for a readable assertion failure message.</summary>
        public override string ToString() => Unexpected is not null ? $"UNEXPECTED: {Unexpected}" : Succeeded_ ? "Succeeded" : "AlreadyResolved";
    }

    /// <summary>The combined result of one trial's two racing callers.</summary>
    private readonly struct RaceResult
    {
        /// <summary>Creates the result from both callers' individual outcomes.</summary>
        /// <param name="a">Caller A's outcome.</param>
        /// <param name="b">Caller B's outcome.</param>
        public RaceResult(TrialOutcome a, TrialOutcome b)
        {
            OutcomeA = a;
            OutcomeB = b;
        }

        /// <summary>Caller A's outcome.</summary>
        public TrialOutcome OutcomeA { get; }

        /// <summary>Caller B's outcome.</summary>
        public TrialOutcome OutcomeB { get; }

        /// <summary>Exactly one of the two outcomes was a real success.</summary>
        public bool ExactlyOneSucceeded => (OutcomeA.Succeeded_ ? 1 : 0) + (OutcomeB.Succeeded_ ? 1 : 0) == 1;

        /// <summary>The non-winning outcome was specifically TaskAlreadyResolvedException, not a different failure.</summary>
        public bool OtherThrewTaskAlreadyResolved => (OutcomeA.AlreadyResolved_ ? 1 : 0) + (OutcomeB.AlreadyResolved_ ? 1 : 0) == 1;
    }
}
