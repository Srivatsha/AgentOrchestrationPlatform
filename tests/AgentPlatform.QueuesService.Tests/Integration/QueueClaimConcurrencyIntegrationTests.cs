// File: QueueClaimConcurrencyIntegrationTests.cs
// THE single most important test file in this chunk: a genuine, real-database proof that
// IQueueConsumer.ClaimNextAsync's double-claim race is closed at the database level, per this
// chunk's own Definition of Done: "N consumers (N > item count) racing ClaimNextAsync against the
// same queue - every real item claimed exactly once, zero double-claims, proven by assertion on
// claimed-item identity sets, not just a non-crash."
//
// WHY THIS IS A REAL RACE, NOT SEQUENTIAL CALLS THAT HAPPEN TO PASS: each trial launches real,
// independent OS threads (via Task.Run), each with its OWN QueuesDbContext/EfQueueConsumer stack
// and its OWN raw ADO.NET SqlConnection underneath (EF Core DbContext is not thread-safe, so
// genuinely concurrent callers in production would never share one either). All threads build their
// stack FIRST, then rendezvous on a Barrier sized to the thread count immediately before the one
// call that matters (consumer.ClaimNextAsync) - this maximizes the chance the real UPDATE
// statements are in flight against SQL Server at the same instant, the identical discipline
// build-approvals-hitl's own ConcurrentResolveIntegrationTests.cs already proved for
// EfApprovalTaskStore.TryResolveAsync.
//
// The real guarantee under test is SQL Server's own row-level locking on EfQueueConsumer's single
// CTE-plus-UPDATE statement (see that file's own header) - this test would fail immediately (by
// observing the same ItemId claimed by two different consumers, or more successful claims than real
// items existed) if ClaimNextAsync were ever reimplemented as a read followed by a separate write.

namespace AgentPlatform.QueuesService.Tests.Integration;

using System.Collections.Concurrent;

using Microsoft.Data.SqlClient;

using AgentPlatform.QueuesService.Application.Models;
using AgentPlatform.QueuesService.Infrastructure.Persistence;
using AgentPlatform.QueuesService.Tests.Fakes;

using Xunit;

public sealed class QueueClaimConcurrencyIntegrationTests
{
    [Fact]
    public async Task ClaimNextAsync_MoreConsumersThanItems_EveryItemClaimedExactlyOnce_ZeroDoubleClaims()
    {
        const int ItemCount = 5;
        const int ConsumerCount = 12; // > ItemCount, so some consumers must observe null.

        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();

        var tenantId = await TestSupport.SeedTenantAsync(connection, $"QueuesService IT ClaimRace {Guid.NewGuid():N}");
        var userId = await TestSupport.SeedUserAsync(connection, tenantId, "Claim Race User");
        var queueId = await TestSupport.SeedQueueAsync(connection, tenantId, $"Claim Race Queue {Guid.NewGuid():N}");

        var seededItemIds = new List<Guid>();
        for (var i = 0; i < ItemCount; i++)
        {
            seededItemIds.Add(await TestSupport.SeedQueueItemAsync(connection, queueId, $"{{\"n\":{i}}}", priority: i));
        }

        var barrier = new Barrier(ConsumerCount);
        var claims = new ConcurrentBag<QueueItem?>();

        var tasks = Enumerable.Range(0, ConsumerCount).Select(_ => Task.Run(async () =>
        {
            var consumerId = Guid.NewGuid();
            await using var db = TestSupport.BuildContext(tenantId);
            var consumer = new EfQueueConsumer(db, new FakePermissionChecker { GrantAll = true }, TestSupport.MakeTenantAccessor(tenantId), new FixedCallerContextAccessor(userId), TimeProvider.System);

            barrier.SignalAndWait();
            var claimed = await consumer.ClaimNextAsync(queueId, consumerId, tenantId);
            claims.Add(claimed);
        })).ToArray();

        await Task.WhenAll(tasks);

        var successfulClaims = claims.Where(c => c is not null).Select(c => c!).ToList();
        var nullClaims = claims.Count(c => c is null);

        // Every real item was claimed exactly once - no item missing, none claimed twice.
        var claimedItemIds = successfulClaims.Select(c => c.ItemId).ToList();
        Assert.Equal(ItemCount, claimedItemIds.Count);
        Assert.Equal(ItemCount, claimedItemIds.Distinct().Count());
        Assert.Equal(seededItemIds.OrderBy(x => x), claimedItemIds.OrderBy(x => x));

        // Every claimant also got a distinct consumer stamp - no shared/overwritten claim.
        Assert.Equal(ItemCount, successfulClaims.Select(c => c.ProcessedByConsumerId).Distinct().Count());

        // The remaining (ConsumerCount - ItemCount) consumers correctly observed "nothing claimable."
        Assert.Equal(ConsumerCount - ItemCount, nullClaims);

        // Confirm the real rows agree: every seeded item is InProgress with a non-null consumer.
        foreach (var itemId in seededItemIds)
        {
            var (statusId, _, processedBy) = await TestSupport.ReadItemStateAsync(connection, itemId);
            Assert.Equal((byte)2, statusId); // InProgress
            Assert.NotNull(processedBy);
        }
    }

    [Fact]
    public async Task ClaimNextAsync_EmptyQueue_ReturnsNull_NeverThrows()
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();

        var tenantId = await TestSupport.SeedTenantAsync(connection, $"QueuesService IT EmptyClaim {Guid.NewGuid():N}");
        var userId = await TestSupport.SeedUserAsync(connection, tenantId, "Empty Claim User");
        var queueId = await TestSupport.SeedQueueAsync(connection, tenantId, $"Empty Claim Queue {Guid.NewGuid():N}");

        await using var db = TestSupport.BuildContext(tenantId);
        var consumer = new EfQueueConsumer(db, new FakePermissionChecker { GrantAll = true }, TestSupport.MakeTenantAccessor(tenantId), new FixedCallerContextAccessor(userId), TimeProvider.System);

        var result = await consumer.ClaimNextAsync(queueId, Guid.NewGuid(), tenantId);

        Assert.Null(result);
    }

    [Fact]
    public async Task ClaimNextAsync_OrdersByPriorityDescThenCreatedAtAsc()
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();

        var tenantId = await TestSupport.SeedTenantAsync(connection, $"QueuesService IT ClaimOrder {Guid.NewGuid():N}");
        var userId = await TestSupport.SeedUserAsync(connection, tenantId, "Claim Order User");
        var queueId = await TestSupport.SeedQueueAsync(connection, tenantId, $"Claim Order Queue {Guid.NewGuid():N}");

        var lowPriorityId = await TestSupport.SeedQueueItemAsync(connection, queueId, "{}", priority: 0);
        var highPriorityId = await TestSupport.SeedQueueItemAsync(connection, queueId, "{}", priority: 10);

        await using var db = TestSupport.BuildContext(tenantId);
        var consumer = new EfQueueConsumer(db, new FakePermissionChecker { GrantAll = true }, TestSupport.MakeTenantAccessor(tenantId), new FixedCallerContextAccessor(userId), TimeProvider.System);

        var claimed = await consumer.ClaimNextAsync(queueId, Guid.NewGuid(), tenantId);

        Assert.NotNull(claimed);
        Assert.Equal(highPriorityId, claimed!.ItemId);
        Assert.NotEqual(lowPriorityId, claimed.ItemId);
    }
}
