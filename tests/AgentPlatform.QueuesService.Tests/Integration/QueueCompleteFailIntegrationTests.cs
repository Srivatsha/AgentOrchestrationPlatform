// File: QueueCompleteFailIntegrationTests.cs
// Real-database proof of this chunk's Definition of Done: "A consumer attempting to
// CompleteAsync/FailAsync an item it does not hold the current claim on is rejected - proven with a
// real second-consumer test, not just a code-review claim," plus FailAsync's MaxRetries enforcement
// (requeue to New while retries remain, move to Failed once exhausted - enforced inside the service,
// never left to the caller).

namespace AgentPlatform.QueuesService.Tests.Integration;

using Microsoft.Data.SqlClient;

using AgentPlatform.QueuesService.Domain.Exceptions;
using AgentPlatform.QueuesService.Infrastructure.Persistence;
using AgentPlatform.QueuesService.Tests.Fakes;

using Xunit;

public sealed class QueueCompleteFailIntegrationTests
{
    [Fact]
    public async Task CompleteAsync_RealClaimHolder_TransitionsToSuccessful()
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();

        var tenantId = await TestSupport.SeedTenantAsync(connection, $"QueuesService IT CompleteHappy {Guid.NewGuid():N}");
        var userId = await TestSupport.SeedUserAsync(connection, tenantId, "Complete Happy User");
        var queueId = await TestSupport.SeedQueueAsync(connection, tenantId, $"Complete Happy Queue {Guid.NewGuid():N}");
        await TestSupport.SeedQueueItemAsync(connection, queueId);

        await using var db = TestSupport.BuildContext(tenantId);
        var consumer = new EfQueueConsumer(db, new FakePermissionChecker { GrantAll = true }, TestSupport.MakeTenantAccessor(tenantId), new FixedCallerContextAccessor(userId), TimeProvider.System);

        var claimed = await consumer.ClaimNextAsync(queueId, Guid.NewGuid(), tenantId);
        Assert.NotNull(claimed);

        await consumer.CompleteAsync(claimed!.ItemId, claimed.ProcessedByConsumerId, "{\"result\":\"ok\"}");

        var (statusId, _, _) = await TestSupport.ReadItemStateAsync(connection, claimed.ItemId);
        Assert.Equal((byte)3, statusId); // Successful
    }

    [Fact]
    public async Task CompleteAsync_WrongConsumer_Rejected_RealSecondConsumerTest_ItemUnaffected()
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();

        var tenantId = await TestSupport.SeedTenantAsync(connection, $"QueuesService IT CompleteWrongConsumer {Guid.NewGuid():N}");
        var userId = await TestSupport.SeedUserAsync(connection, tenantId, "Complete Wrong Consumer User");
        var queueId = await TestSupport.SeedQueueAsync(connection, tenantId, $"Complete Wrong Consumer Queue {Guid.NewGuid():N}");
        await TestSupport.SeedQueueItemAsync(connection, queueId);

        await using var db = TestSupport.BuildContext(tenantId);
        var consumer = new EfQueueConsumer(db, new FakePermissionChecker { GrantAll = true }, TestSupport.MakeTenantAccessor(tenantId), new FixedCallerContextAccessor(userId), TimeProvider.System);

        var claimed = await consumer.ClaimNextAsync(queueId, Guid.NewGuid(), tenantId);
        Assert.NotNull(claimed);

        // A REAL second, distinct consumer identity attempting to complete the same item it was
        // never granted the claim on.
        var impostorConsumerId = Guid.NewGuid();
        await using var dbForImpostor = TestSupport.BuildContext(tenantId);
        var impostorConsumer = new EfQueueConsumer(dbForImpostor, new FakePermissionChecker { GrantAll = true }, TestSupport.MakeTenantAccessor(tenantId), new FixedCallerContextAccessor(userId), TimeProvider.System);

        await Assert.ThrowsAsync<QueueItemClaimMismatchException>(
            () => impostorConsumer.CompleteAsync(claimed!.ItemId, impostorConsumerId, "{\"result\":\"stolen\"}"));

        // The real claim holder's row is untouched - still InProgress under the REAL consumer.
        var (statusId, _, processedBy) = await TestSupport.ReadItemStateAsync(connection, claimed!.ItemId);
        Assert.Equal((byte)2, statusId); // still InProgress
        Assert.Equal(claimed.ProcessedByConsumerId, processedBy);
    }

    [Fact]
    public async Task FailAsync_WrongConsumer_Rejected_RealSecondConsumerTest()
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();

        var tenantId = await TestSupport.SeedTenantAsync(connection, $"QueuesService IT FailWrongConsumer {Guid.NewGuid():N}");
        var userId = await TestSupport.SeedUserAsync(connection, tenantId, "Fail Wrong Consumer User");
        var queueId = await TestSupport.SeedQueueAsync(connection, tenantId, $"Fail Wrong Consumer Queue {Guid.NewGuid():N}");
        await TestSupport.SeedQueueItemAsync(connection, queueId);

        await using var db = TestSupport.BuildContext(tenantId);
        var consumer = new EfQueueConsumer(db, new FakePermissionChecker { GrantAll = true }, TestSupport.MakeTenantAccessor(tenantId), new FixedCallerContextAccessor(userId), TimeProvider.System);

        var claimed = await consumer.ClaimNextAsync(queueId, Guid.NewGuid(), tenantId);
        Assert.NotNull(claimed);

        await using var dbForImpostor = TestSupport.BuildContext(tenantId);
        var impostorConsumer = new EfQueueConsumer(dbForImpostor, new FakePermissionChecker { GrantAll = true }, TestSupport.MakeTenantAccessor(tenantId), new FixedCallerContextAccessor(userId), TimeProvider.System);

        await Assert.ThrowsAsync<QueueItemClaimMismatchException>(
            () => impostorConsumer.FailAsync(claimed!.ItemId, Guid.NewGuid(), "impostor failure"));
    }

    [Fact]
    public async Task CompleteAsync_NonexistentItemId_ThrowsQueueItemNotFoundException()
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();

        var tenantId = await TestSupport.SeedTenantAsync(connection, $"QueuesService IT CompleteNotFound {Guid.NewGuid():N}");
        var userId = await TestSupport.SeedUserAsync(connection, tenantId, "Complete Not Found User");

        await using var db = TestSupport.BuildContext(tenantId);
        var consumer = new EfQueueConsumer(db, new FakePermissionChecker { GrantAll = true }, TestSupport.MakeTenantAccessor(tenantId), new FixedCallerContextAccessor(userId), TimeProvider.System);

        await Assert.ThrowsAsync<QueueItemNotFoundException>(
            () => consumer.CompleteAsync(Guid.NewGuid(), Guid.NewGuid(), null));
    }

    [Fact]
    public async Task FailAsync_UnderMaxRetries_RequeuesToNew_AndIncrementsRetryCount()
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();

        var tenantId = await TestSupport.SeedTenantAsync(connection, $"QueuesService IT FailUnderMax {Guid.NewGuid():N}");
        var userId = await TestSupport.SeedUserAsync(connection, tenantId, "Fail Under Max User");
        var queueId = await TestSupport.SeedQueueAsync(connection, tenantId, $"Fail Under Max Queue {Guid.NewGuid():N}", maxRetries: 3);
        await TestSupport.SeedQueueItemAsync(connection, queueId);

        await using var db = TestSupport.BuildContext(tenantId);
        var consumer = new EfQueueConsumer(db, new FakePermissionChecker { GrantAll = true }, TestSupport.MakeTenantAccessor(tenantId), new FixedCallerContextAccessor(userId), TimeProvider.System);

        var claimed = await consumer.ClaimNextAsync(queueId, Guid.NewGuid(), tenantId);
        Assert.NotNull(claimed);

        await consumer.FailAsync(claimed!.ItemId, claimed.ProcessedByConsumerId, "transient failure");

        var (statusId, retryCount, processedBy) = await TestSupport.ReadItemStateAsync(connection, claimed.ItemId);
        Assert.Equal((byte)1, statusId); // New again - eligible for reclaim
        Assert.Equal(1, retryCount);
        Assert.Null(processedBy);
    }

    [Fact]
    public async Task FailAsync_AtMaxRetries_MovesToFailed_Terminal()
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();

        var tenantId = await TestSupport.SeedTenantAsync(connection, $"QueuesService IT FailAtMax {Guid.NewGuid():N}");
        var userId = await TestSupport.SeedUserAsync(connection, tenantId, "Fail At Max User");
        var queueId = await TestSupport.SeedQueueAsync(connection, tenantId, $"Fail At Max Queue {Guid.NewGuid():N}", maxRetries: 1);
        await TestSupport.SeedQueueItemAsync(connection, queueId);

        await using var db = TestSupport.BuildContext(tenantId);
        var consumer = new EfQueueConsumer(db, new FakePermissionChecker { GrantAll = true }, TestSupport.MakeTenantAccessor(tenantId), new FixedCallerContextAccessor(userId), TimeProvider.System);

        var claimed = await consumer.ClaimNextAsync(queueId, Guid.NewGuid(), tenantId);
        Assert.NotNull(claimed);

        // MaxRetries = 1: RetryCount goes from 0 to 1, which is NOT < 1, so this single failure
        // already exhausts the ceiling - Failed, not requeued.
        await consumer.FailAsync(claimed!.ItemId, claimed.ProcessedByConsumerId, "fatal failure");

        var (statusId, retryCount, _) = await TestSupport.ReadItemStateAsync(connection, claimed.ItemId);
        Assert.Equal((byte)4, statusId); // Failed - terminal
        Assert.Equal(1, retryCount);
    }
}
