// File: QueueConsumerOperationsIntegrationTests.cs
// Real-database proof of the consumer operations added by build-queue-consumer, against the real schema (no mock of the claim statement):
//   - ClaimNextWithinLimitAsync never lets one consumer hold more InProgress items than its limit, even with many workers racing for one queue, released together by a barrier over 20 rounds (threat note QC8, ledger C8);
//   - the limit's boundary: the slot of a completed item is claimable again, a full consumer claims nothing;
//   - ReleaseClaimAsync gives an item back to New WITHOUT consuming a retry, and only to the consumer that holds the claim;
//   - the consumer is a SERVICE principal: svc.queues.consume is accepted for an account holding it, refused for one that does not, and the user path (queues.manage) is unchanged;
//   - a consumer limit is per consumer: another trigger's claims do not count against it.
// Tenants, queues and items are fresh per test and never cleaned (the project's convention for the shared test database).

namespace AgentPlatform.QueuesService.Tests.Integration;

using Microsoft.Data.SqlClient;

using AgentPlatform.QueuesService.Application.Interfaces;
using AgentPlatform.QueuesService.Domain.Enums;
using AgentPlatform.QueuesService.Domain.Exceptions;
using AgentPlatform.QueuesService.Infrastructure.Persistence;
using AgentPlatform.QueuesService.Tests.Fakes;

using Xunit;

/// <summary>Consumer operations: claim within a limit, release, service-principal permission.</summary>
public sealed class QueueConsumerOperationsIntegrationTests
{
    /// <summary>A service permission double that grants a fixed set of account ids.</summary>
    private sealed class FakeServiceChecker : IServicePrincipalPermissionChecker
    {
        private readonly HashSet<Guid> _granted;

        public FakeServiceChecker(params Guid[] granted) => _granted = granted.ToHashSet();

        public List<(Guid TenantId, Guid Account, string Code)> Checks { get; } = new();

        public Task<bool> HasPermissionAsync(Guid tenantId, Guid serviceAccountId, string permissionCode)
        {
            lock (Checks)
            {
                Checks.Add((tenantId, serviceAccountId, permissionCode));
            }

            return Task.FromResult(_granted.Contains(serviceAccountId) && permissionCode == EfQueueConsumer.QueuesConsumePermissionCode);
        }
    }

    private static EfQueueConsumer Consumer(Guid tenantId, Guid callerId, IPermissionChecker users, IServicePrincipalPermissionChecker? services = null) =>
        new(TestSupport.BuildContext(tenantId), users, TestSupport.MakeTenantAccessor(tenantId), new FixedCallerContextAccessor(callerId), TimeProvider.System, services);

    private static async Task<int> InProgressCountAsync(SqlConnection connection, Guid queueId, Guid consumerId)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM queues.QueueItems WHERE QueueId = @Q AND StatusId = 2 AND ProcessedByConsumerId = @C;";
        command.Parameters.AddWithValue("@Q", queueId);
        command.Parameters.AddWithValue("@C", consumerId);
        return (int)(await command.ExecuteScalarAsync())!;
    }

    /// <summary>
    /// Many workers racing for one queue never claim more than the limit between them. Twenty rounds (limit 1 and 2 alternating), each on a FRESH queue with eight items: all eight consumers are
    /// built first, then released at the same instant by a barrier, so the claims genuinely overlap (without the start barrier the first worker could finish before the next began, and the test
    /// passed even with the application lock removed). Each round must claim exactly the limit, and the database must agree.
    /// </summary>
    [Fact]
    public async Task ClaimWithinLimit_RacingWorkers_NeverExceedTheLimit()
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        var tenantId = await TestSupport.SeedTenantAsync(connection, $"QueuesService IT LimitRace {Guid.NewGuid():N}");
        var accountId = Guid.NewGuid();
        const int workers = 8;
        const int rounds = 20;

        for (var round = 0; round < rounds; round++)
        {
            var limit = (round % 2) + 1;
            var queueId = await TestSupport.SeedQueueAsync(connection, tenantId, $"Limit Race Queue {Guid.NewGuid():N}");
            for (var i = 0; i < workers; i++)
            {
                await TestSupport.SeedQueueItemAsync(connection, queueId);
            }

            var triggerLikeConsumerId = Guid.NewGuid();
            var consumers = Enumerable.Range(0, workers)
                .Select(_ => Consumer(tenantId, accountId, new FakePermissionChecker { GrantAll = false }, new FakeServiceChecker(accountId)))
                .ToArray();
            using var barrier = new Barrier(workers);
            var attempts = consumers.Select(consumer => Task.Factory.StartNew(async () =>
            {
                barrier.SignalAndWait();
                return await consumer.ClaimNextWithinLimitAsync(queueId, triggerLikeConsumerId, tenantId, maxInProgress: limit);
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default).Unwrap()).ToArray();
            var results = await Task.WhenAll(attempts);

            Assert.True(results.Count(r => r is not null) == limit, $"round {round}: limit {limit} but {results.Count(r => r is not null)} claims were granted");
            Assert.Equal(limit, results.Where(r => r is not null).Select(r => r!.ItemId).Distinct().Count());
            Assert.Equal(limit, await InProgressCountAsync(connection, queueId, triggerLikeConsumerId));
        }
    }

    /// <summary>At the boundary: a full consumer claims nothing; completing an item frees exactly one slot.</summary>
    [Fact]
    public async Task ClaimWithinLimit_AtTheBoundary_FreesASlotWhenAnItemIsCompleted()
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        var tenantId = await TestSupport.SeedTenantAsync(connection, $"QueuesService IT LimitBoundary {Guid.NewGuid():N}");
        var accountId = Guid.NewGuid();
        var queueId = await TestSupport.SeedQueueAsync(connection, tenantId, $"Limit Boundary Queue {Guid.NewGuid():N}");
        for (var i = 0; i < 3; i++)
        {
            await TestSupport.SeedQueueItemAsync(connection, queueId);
        }

        var consumerId = Guid.NewGuid();
        var consumer = Consumer(tenantId, accountId, new FakePermissionChecker(), new FakeServiceChecker(accountId));

        var first = await consumer.ClaimNextWithinLimitAsync(queueId, consumerId, tenantId, 1);
        Assert.NotNull(first);
        Assert.Null(await consumer.ClaimNextWithinLimitAsync(queueId, consumerId, tenantId, 1));

        await consumer.CompleteAsync(first!.ItemId, consumerId, null);
        var second = await consumer.ClaimNextWithinLimitAsync(queueId, consumerId, tenantId, 1);
        Assert.NotNull(second);
        Assert.NotEqual(first.ItemId, second!.ItemId);
        Assert.Equal(1, await InProgressCountAsync(connection, queueId, consumerId));
    }

    /// <summary>The limit is per consumer: a second trigger on the same queue has its own slots.</summary>
    [Fact]
    public async Task ClaimWithinLimit_IsPerConsumer()
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        var tenantId = await TestSupport.SeedTenantAsync(connection, $"QueuesService IT LimitPerConsumer {Guid.NewGuid():N}");
        var accountId = Guid.NewGuid();
        var queueId = await TestSupport.SeedQueueAsync(connection, tenantId, $"Limit Per Consumer Queue {Guid.NewGuid():N}");
        for (var i = 0; i < 4; i++)
        {
            await TestSupport.SeedQueueItemAsync(connection, queueId);
        }

        var consumer = Consumer(tenantId, accountId, new FakePermissionChecker(), new FakeServiceChecker(accountId));
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        Assert.NotNull(await consumer.ClaimNextWithinLimitAsync(queueId, a, tenantId, 1));
        Assert.Null(await consumer.ClaimNextWithinLimitAsync(queueId, a, tenantId, 1));
        Assert.NotNull(await consumer.ClaimNextWithinLimitAsync(queueId, b, tenantId, 1));
    }

    /// <summary>Release returns the item to New with the claim cleared and the retry count and last error untouched; a wrong consumer is refused.</summary>
    [Fact]
    public async Task ReleaseClaim_ReturnsToNew_WithoutConsumingARetry_AndRefusesAnotherConsumer()
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        var tenantId = await TestSupport.SeedTenantAsync(connection, $"QueuesService IT Release {Guid.NewGuid():N}");
        var accountId = Guid.NewGuid();
        var queueId = await TestSupport.SeedQueueAsync(connection, tenantId, $"Release Queue {Guid.NewGuid():N}");
        var itemId = await TestSupport.SeedQueueItemAsync(connection, queueId);

        var consumerId = Guid.NewGuid();
        var consumer = Consumer(tenantId, accountId, new FakePermissionChecker(), new FakeServiceChecker(accountId));
        var claimed = await consumer.ClaimNextWithinLimitAsync(queueId, consumerId, tenantId, 1);
        Assert.Equal(itemId, claimed!.ItemId);

        await Assert.ThrowsAsync<QueueItemClaimMismatchException>(() => consumer.ReleaseClaimAsync(itemId, Guid.NewGuid()));
        await consumer.ReleaseClaimAsync(itemId, consumerId);

        var (status, retryCount, processedBy) = await TestSupport.ReadItemStateAsync(connection, itemId);
        Assert.Equal((byte)1, status);
        Assert.Equal(0, retryCount);
        Assert.Null(processedBy);
        Assert.Equal(QueueItemStatus.New, await consumer.GetItemStatusAsync(itemId));
    }

    /// <summary>
    /// NB1: the claim-tied writes. Claim, release, re-claim (a new StartedAt), then a LATE release, fail and complete carrying the OLD claim time change nothing (false, no exception, still
    /// InProgress, no retry consumed); the same three with the CURRENT claim time work.
    /// </summary>
    [Fact]
    public async Task ClaimTiedWrites_WithAStaleClaimTime_ChangeNothing()
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        var tenantId = await TestSupport.SeedTenantAsync(connection, $"QueuesService IT StaleClaim {Guid.NewGuid():N}");
        var accountId = Guid.NewGuid();
        var queueId = await TestSupport.SeedQueueAsync(connection, tenantId, $"Stale Claim Queue {Guid.NewGuid():N}");
        var itemId = await TestSupport.SeedQueueItemAsync(connection, queueId);
        var consumerId = Guid.NewGuid();
        var consumer = Consumer(tenantId, accountId, new FakePermissionChecker(), new FakeServiceChecker(accountId));

        var first = await consumer.ClaimNextWithinLimitAsync(queueId, consumerId, tenantId, 1);
        Assert.True(await consumer.ReleaseClaimAsync(itemId, consumerId, first!.StartedAt.UtcDateTime));
        await Task.Delay(20);
        var second = await consumer.ClaimNextWithinLimitAsync(queueId, consumerId, tenantId, 1);
        Assert.Equal(itemId, second!.ItemId);
        Assert.NotEqual(first.StartedAt, second.StartedAt);
        var stale = first.StartedAt.UtcDateTime;

        Assert.False(await consumer.ReleaseClaimAsync(itemId, consumerId, stale));
        Assert.False(await consumer.FailClaimAsync(itemId, consumerId, stale, "late"));
        Assert.False(await consumer.CompleteClaimAsync(itemId, consumerId, stale, null));
        var (status, retryCount, processedBy) = await TestSupport.ReadItemStateAsync(connection, itemId);
        Assert.Equal((byte)2, status);
        Assert.Equal(0, retryCount);
        Assert.Equal(consumerId, processedBy);

        var current = second.StartedAt.UtcDateTime;
        Assert.True(await consumer.FailClaimAsync(itemId, consumerId, current, "real"));
        var afterFail = await TestSupport.ReadItemStateAsync(connection, itemId);
        Assert.Equal(1, afterFail.Item2);

        var third = await consumer.ClaimNextWithinLimitAsync(queueId, consumerId, tenantId, 1);
        Assert.True(await consumer.CompleteClaimAsync(itemId, consumerId, third!.StartedAt.UtcDateTime, null));
        Assert.Equal((byte)3, (await TestSupport.ReadItemStateAsync(connection, itemId)).Item1);
    }

    /// <summary>A service account holding svc.queues.consume may claim and complete; one that does not is refused; a user needs queues.manage.</summary>
    [Fact]
    public async Task ServicePrincipal_NeedsTheConsumePermission_AndUsersStillNeedQueuesManage()
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        var tenantId = await TestSupport.SeedTenantAsync(connection, $"QueuesService IT ServiceAuth {Guid.NewGuid():N}");
        var queueId = await TestSupport.SeedQueueAsync(connection, tenantId, $"Service Auth Queue {Guid.NewGuid():N}");
        await TestSupport.SeedQueueItemAsync(connection, queueId);
        await TestSupport.SeedQueueItemAsync(connection, queueId);

        var allowedAccount = Guid.NewGuid();
        var otherAccount = Guid.NewGuid();
        var services = new FakeServiceChecker(allowedAccount);

        // A service account without the permission: refused on every consumer method.
        var refused = Consumer(tenantId, otherAccount, new FakePermissionChecker(), services);
        await Assert.ThrowsAsync<QueueAuthorizationException>(() => refused.ClaimNextAsync(queueId, Guid.NewGuid(), tenantId));
        await Assert.ThrowsAsync<QueueAuthorizationException>(() => refused.ClaimNextWithinLimitAsync(queueId, Guid.NewGuid(), tenantId, 1));
        await Assert.ThrowsAsync<QueueAuthorizationException>(() => refused.CompleteAsync(Guid.NewGuid(), Guid.NewGuid(), null));

        // The account holding svc.queues.consume: allowed.
        var consumerId = Guid.NewGuid();
        var allowed = Consumer(tenantId, allowedAccount, new FakePermissionChecker(), services);
        var claimed = await allowed.ClaimNextWithinLimitAsync(queueId, consumerId, tenantId, 1);
        Assert.NotNull(claimed);
        await allowed.CompleteAsync(claimed!.ItemId, consumerId, null);

        // The user path is unchanged: queues.manage works, and a user without it is refused (the service checker is never consulted FOR the user's grant).
        var userId = Guid.NewGuid();
        var user = Consumer(tenantId, userId, new FakePermissionChecker { GrantAll = true }, services);
        Assert.NotNull(await user.ClaimNextAsync(queueId, Guid.NewGuid(), tenantId));
        var noPermissionUser = Consumer(tenantId, userId, new FakePermissionChecker { GrantAll = false }, services);
        await Assert.ThrowsAsync<QueueAuthorizationException>(() => noPermissionUser.ClaimNextAsync(queueId, Guid.NewGuid(), tenantId));
    }

    /// <summary>A tenant cannot be reached through the limit-aware claim: another tenant's queue yields nothing and is not modified.</summary>
    [Fact]
    public async Task ClaimWithinLimit_ForeignTenantQueue_ClaimsNothing()
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        var ownerTenant = await TestSupport.SeedTenantAsync(connection, $"QueuesService IT LimitOwner {Guid.NewGuid():N}");
        var otherTenant = await TestSupport.SeedTenantAsync(connection, $"QueuesService IT LimitOther {Guid.NewGuid():N}");
        var queueId = await TestSupport.SeedQueueAsync(connection, ownerTenant, $"Limit Foreign Queue {Guid.NewGuid():N}");
        var itemId = await TestSupport.SeedQueueItemAsync(connection, queueId);

        var account = Guid.NewGuid();
        var consumer = Consumer(otherTenant, account, new FakePermissionChecker(), new FakeServiceChecker(account));
        Assert.Null(await consumer.ClaimNextWithinLimitAsync(queueId, Guid.NewGuid(), otherTenant, 5));

        var (status, _, _) = await TestSupport.ReadItemStateAsync(connection, itemId);
        Assert.Equal((byte)1, status);
    }
}
