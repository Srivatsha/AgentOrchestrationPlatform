// File: QueueCrossTenantClaimIntegrationTests.cs
// Real-database proof of this chunk's Definition of Done: "tenant B's ClaimNextAsync call against
// tenant A's real queue id claims nothing - the identical isolation proof build-approvals-hitl
// already gave for hitl.ApprovalTasks, applied here since QueueItems has the same no-own-TenantId
// shape." Proves the raw-SQL EXISTS(...WorkQueues.TenantId = @TenantId...) predicate inside
// EfQueueConsumer.ClaimNextAsync's single UPDATE statement is real, not assumed.

namespace AgentPlatform.QueuesService.Tests.Integration;

using Microsoft.Data.SqlClient;

using AgentPlatform.QueuesService.Infrastructure.Persistence;
using AgentPlatform.QueuesService.Tests.Fakes;

using Xunit;

public sealed class QueueCrossTenantClaimIntegrationTests
{
    [Fact]
    public async Task ClaimNextAsync_TenantBCallingAgainstTenantAsRealQueueId_ClaimsNothing_AndItemRemainsNew()
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();

        var tenantAId = await TestSupport.SeedTenantAsync(connection, $"QueuesService IT CrossClaimA {Guid.NewGuid():N}");
        var tenantAUserId = await TestSupport.SeedUserAsync(connection, tenantAId, "Tenant A User");
        var queueOwnedByA = await TestSupport.SeedQueueAsync(connection, tenantAId, $"Cross Claim Queue {Guid.NewGuid():N}");
        var itemOwnedByA = await TestSupport.SeedQueueItemAsync(connection, queueOwnedByA, "{}");

        var tenantBId = await TestSupport.SeedTenantAsync(connection, $"QueuesService IT CrossClaimB {Guid.NewGuid():N}");
        var tenantBUserId = await TestSupport.SeedUserAsync(connection, tenantBId, "Tenant B User");

        // Tenant B's own consumer, operating within tenant B's own tenant scope (the explicit
        // tenantId parameter is tenantBId - exactly what a real tenant B caller would legitimately
        // pass), but calling ClaimNextAsync against tenant A's REAL queue id - simulating a caller
        // who somehow learned tenant A's real QueueId (e.g. a leaked/guessed identifier) and tries
        // to claim from it anyway. The permission check is granted (FakePermissionChecker GrantAll),
        // to isolate the SQL tenant predicate specifically as the one thing standing between tenant B
        // and tenant A's item.
        await using var dbAsTenantB = TestSupport.BuildContext(tenantBId);
        var permissionChecker = new FakePermissionChecker { GrantAll = true };
        var consumerAsTenantB = new EfQueueConsumer(dbAsTenantB, permissionChecker, TestSupport.MakeTenantAccessor(tenantBId), new FixedCallerContextAccessor(tenantBUserId), TimeProvider.System);

        var result = await consumerAsTenantB.ClaimNextAsync(queueOwnedByA, Guid.NewGuid(), tenantBId);

        // If this test were ever to observe a NON-null result, the real tenant-join predicate
        // inside ClaimNextAsync's SQL (EXISTS ... WorkQueues.TenantId = @TenantId, @TenantId bound
        // to tenantBId here) would have been bypassed - queueOwnedByA's real TenantId is tenantAId,
        // which never equals tenantBId, so the CTE can never find a candidate at all.
        Assert.Null(result);

        var (statusId, _, processedBy) = await TestSupport.ReadItemStateAsync(connection, itemOwnedByA);
        Assert.Equal((byte)1, statusId); // still New - never touched
        Assert.Null(processedBy);
    }

    [Fact]
    public async Task ClaimNextAsync_NonexistentQueueId_ClaimsNothing()
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();

        var tenantId = await TestSupport.SeedTenantAsync(connection, $"QueuesService IT NonexistentQueue {Guid.NewGuid():N}");
        var userId = await TestSupport.SeedUserAsync(connection, tenantId, "Nonexistent Queue User");

        await using var db = TestSupport.BuildContext(tenantId);
        var consumer = new EfQueueConsumer(db, new FakePermissionChecker { GrantAll = true }, TestSupport.MakeTenantAccessor(tenantId), new FixedCallerContextAccessor(userId), TimeProvider.System);

        var result = await consumer.ClaimNextAsync(Guid.NewGuid(), Guid.NewGuid(), tenantId);

        Assert.Null(result);
    }
}
