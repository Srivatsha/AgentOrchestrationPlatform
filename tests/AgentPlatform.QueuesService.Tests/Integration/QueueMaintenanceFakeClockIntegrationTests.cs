// File: QueueMaintenanceFakeClockIntegrationTests.cs
// Real-database proof of this chunk's Definition of Done: "IQueueMaintenanceService tested with a
// fake clock; an item artificially aged past the threshold is swept, one aged less is not."
// Changed 2026-11-08 (owner decision, "option B"): a stale item with retries left goes back to New
// with its claim cleared; one whose retries are used up is written Abandoned (StatusId 5) instead of
// Failed, keeping the dead worker's claim. See QueueOperationsIntegrationTests for the
// late-completion refusal in both cases.
// Mirrors build-approvals-hitl's SlaMonitorSweepServiceTests fake-clock discipline exactly - zero
// wall-clock waiting, using AgentPlatform.QueuesService.Tests.Fakes.ManualTimeProvider. Also proves
// EfQueueMaintenanceService's own TENANT-ISOLATION-OVERRIDE is real: it is built over a
// QueuesDbContext with NO ambient tenant resolved at all (simulating the Worker host), and still
// finds and requeues a stale item.

namespace AgentPlatform.QueuesService.Tests.Integration;

using Microsoft.Data.SqlClient;

using AgentPlatform.QueuesService.Infrastructure.Persistence;
using AgentPlatform.QueuesService.Tests.Fakes;

using Xunit;

/// <summary>Fake-clock sweep tests; in the QueueSweep collection so no other class's sweep can touch these fake-dated rows.</summary>
[Collection(TestSupport.QueueSweepCollection)]
public sealed class QueueMaintenanceFakeClockIntegrationTests
{
    /// <summary>A claim older than the threshold with retries left goes back to New; a younger one is left alone.</summary>
    [Fact]
    public async Task RequeueAbandonedItemsAsync_ItemAgedPastThreshold_IsRetried_ItemAgedLessIsNot()
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();

        var tenantId = await TestSupport.SeedTenantAsync(connection, $"QueuesService IT StaleSweep {Guid.NewGuid():N}");
        var queueId = await TestSupport.SeedQueueAsync(connection, tenantId, $"Stale Sweep Queue {Guid.NewGuid():N}", maxRetries: 5);

        var now = new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
        var staleThreshold = TimeSpan.FromMinutes(30);

        // Claimed 45 minutes ago - older than the 30-minute threshold as of `now`. Must be requeued.
        var staleItemId = await TestSupport.SeedInProgressQueueItemAsync(connection, queueId, Guid.NewGuid(), now.UtcDateTime.AddMinutes(-45));

        // Claimed 10 minutes ago - younger than the threshold. Must NOT be requeued.
        var freshConsumerId = Guid.NewGuid();
        var freshItemId = await TestSupport.SeedInProgressQueueItemAsync(connection, queueId, freshConsumerId, now.UtcDateTime.AddMinutes(-10));

        var clock = new ManualTimeProvider(now);
        await using var db = TestSupport.BuildContext(tenantId: null); // no ambient tenant - simulates the Worker host
        var maintenance = new EfQueueMaintenanceService(db, clock);

        await maintenance.RequeueAbandonedItemsAsync(staleThreshold);

        var (staleStatusId, staleRetryCount, staleProcessedBy) = await TestSupport.ReadItemStateAsync(connection, staleItemId);
        Assert.Equal((byte)1, staleStatusId); // New - retried automatically, 1 of 5 retries used
        Assert.Equal(1, staleRetryCount);
        Assert.Null(staleProcessedBy); // claim cleared so another consumer can pick it up

        var (freshStatusId, freshRetryCount, freshProcessedBy) = await TestSupport.ReadItemStateAsync(connection, freshItemId);
        Assert.Equal((byte)2, freshStatusId); // still InProgress - untouched
        Assert.Equal(0, freshRetryCount);
        Assert.Equal(freshConsumerId, freshProcessedBy);
    }

    /// <summary>A stale item whose retries are used up is Abandoned, not Failed.</summary>
    [Fact]
    public async Task RequeueAbandonedItemsAsync_StaleItemAtMaxRetries_IsAbandoned_NotFailed()
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();

        var tenantId = await TestSupport.SeedTenantAsync(connection, $"QueuesService IT StaleSweepExhausted {Guid.NewGuid():N}");
        var queueId = await TestSupport.SeedQueueAsync(connection, tenantId, $"Stale Sweep Exhausted Queue {Guid.NewGuid():N}", maxRetries: 1);

        var now = new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
        var staleThreshold = TimeSpan.FromMinutes(30);

        // MaxRetries is 1, so this stale claim uses the last retry: it lands in Abandoned (a crashed
        // worker is not a genuine Failed), and RetryCount goes up by one.
        var staleItemId = await TestSupport.SeedInProgressQueueItemAsync(connection, queueId, Guid.NewGuid(), now.UtcDateTime.AddMinutes(-45), retryCount: 0);

        var clock = new ManualTimeProvider(now);
        await using var db = TestSupport.BuildContext(tenantId: null);
        var maintenance = new EfQueueMaintenanceService(db, clock);

        await maintenance.RequeueAbandonedItemsAsync(staleThreshold);

        var (statusId, retryCount, _) = await TestSupport.ReadItemStateAsync(connection, staleItemId);
        Assert.Equal((byte)5, statusId); // Abandoned, not Failed
        Assert.Equal(1, retryCount);
    }
}
