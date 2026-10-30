// File: QueueAuthorizationIntegrationTests.cs
// Real-database proof of this chunk's Definition of Done: "A real unauthorized-caller test confirms
// IQueueWriter/IQueueConsumer mutations are rejected server-side when the caller lacks
// queues.manage." Uses the real EfQueueWriter/EfQueueConsumer composed over the real
// QueuesDbContext stack against the real, DbUp-migrated queues tables; only IPermissionChecker is a
// fake, because build-identity-access-service's real implementation does not exist yet (see
// IPermissionChecker.cs's header) - everything downstream of that one seam is real, matching
// build-projects-service's own ProjectMembershipAuthorizationIntegrationTests.cs precedent.

namespace AgentPlatform.QueuesService.Tests.Integration;

using Microsoft.Data.SqlClient;

using AgentPlatform.QueuesService.Domain.Exceptions;
using AgentPlatform.QueuesService.Infrastructure.Persistence;
using AgentPlatform.QueuesService.Tests.Fakes;

using Xunit;

public sealed class QueueAuthorizationIntegrationTests
{
    [Fact]
    public async Task AddItemAsync_UnauthorizedCaller_RejectedServerSide_AndNoRowIsPersisted()
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();

        var tenantId = await TestSupport.SeedTenantAsync(connection, $"QueuesService IT AddAuthz {Guid.NewGuid():N}");
        var unauthorizedUserId = await TestSupport.SeedUserAsync(connection, tenantId, "Unauthorized Add Caller");
        var queueId = await TestSupport.SeedQueueAsync(connection, tenantId, $"Add Authz Queue {Guid.NewGuid():N}");

        await using var db = TestSupport.BuildContext(tenantId);
        var permissionChecker = new FakePermissionChecker { GrantAll = false };
        var writer = new EfQueueWriter(db, permissionChecker, TestSupport.MakeTenantAccessor(tenantId), new FixedCallerContextAccessor(unauthorizedUserId), TimeProvider.System);

        await Assert.ThrowsAsync<QueueAuthorizationException>(
            () => writer.AddItemAsync(queueId, "{}", null, 0, null));

        await using var verifyCommand = connection.CreateCommand();
        verifyCommand.CommandText = "SELECT COUNT(*) FROM queues.QueueItems WHERE QueueId = @QueueId;";
        verifyCommand.Parameters.AddWithValue("@QueueId", queueId);
        var rowCount = (int)(await verifyCommand.ExecuteScalarAsync())!;
        Assert.Equal(0, rowCount);

        Assert.Contains(permissionChecker.Checks, c => c.TenantId == tenantId && c.UserId == unauthorizedUserId && c.PermissionCode == "queues.manage");
    }

    [Fact]
    public async Task ClaimNextAsync_UnauthorizedCaller_RejectedServerSide_ItemRemainsNew()
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();

        var tenantId = await TestSupport.SeedTenantAsync(connection, $"QueuesService IT ClaimAuthz {Guid.NewGuid():N}");
        var unauthorizedUserId = await TestSupport.SeedUserAsync(connection, tenantId, "Unauthorized Claim Caller");
        var queueId = await TestSupport.SeedQueueAsync(connection, tenantId, $"Claim Authz Queue {Guid.NewGuid():N}");
        var itemId = await TestSupport.SeedQueueItemAsync(connection, queueId);

        await using var db = TestSupport.BuildContext(tenantId);
        var consumer = new EfQueueConsumer(db, new FakePermissionChecker { GrantAll = false }, TestSupport.MakeTenantAccessor(tenantId), new FixedCallerContextAccessor(unauthorizedUserId), TimeProvider.System);

        await Assert.ThrowsAsync<QueueAuthorizationException>(
            () => consumer.ClaimNextAsync(queueId, Guid.NewGuid(), tenantId));

        var (statusId, _, processedBy) = await TestSupport.ReadItemStateAsync(connection, itemId);
        Assert.Equal((byte)1, statusId); // still New
        Assert.Null(processedBy);
    }

    [Fact]
    public async Task CompleteAsync_UnauthorizedCaller_RejectedServerSide_ItemRemainsInProgress()
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();

        var tenantId = await TestSupport.SeedTenantAsync(connection, $"QueuesService IT CompleteAuthz {Guid.NewGuid():N}");
        var authorizedUserId = await TestSupport.SeedUserAsync(connection, tenantId, "Authorized Claimer");
        var unauthorizedUserId = await TestSupport.SeedUserAsync(connection, tenantId, "Unauthorized Completer");
        var queueId = await TestSupport.SeedQueueAsync(connection, tenantId, $"Complete Authz Queue {Guid.NewGuid():N}");
        await TestSupport.SeedQueueItemAsync(connection, queueId);

        await using var dbForClaim = TestSupport.BuildContext(tenantId);
        var authorizedConsumer = new EfQueueConsumer(dbForClaim, new FakePermissionChecker { GrantAll = true }, TestSupport.MakeTenantAccessor(tenantId), new FixedCallerContextAccessor(authorizedUserId), TimeProvider.System);
        var claimed = await authorizedConsumer.ClaimNextAsync(queueId, Guid.NewGuid(), tenantId);
        Assert.NotNull(claimed);

        await using var dbForComplete = TestSupport.BuildContext(tenantId);
        var unauthorizedConsumer = new EfQueueConsumer(dbForComplete, new FakePermissionChecker { GrantAll = false }, TestSupport.MakeTenantAccessor(tenantId), new FixedCallerContextAccessor(unauthorizedUserId), TimeProvider.System);

        await Assert.ThrowsAsync<QueueAuthorizationException>(
            () => unauthorizedConsumer.CompleteAsync(claimed!.ItemId, claimed.ProcessedByConsumerId, "{}"));

        var (statusId, _, processedBy) = await TestSupport.ReadItemStateAsync(connection, claimed.ItemId);
        Assert.Equal((byte)2, statusId); // still InProgress - never completed
        Assert.Equal(claimed.ProcessedByConsumerId, processedBy);
    }

    [Fact]
    public async Task FailAsync_UnauthorizedCaller_RejectedServerSide_ItemRemainsInProgress()
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();

        var tenantId = await TestSupport.SeedTenantAsync(connection, $"QueuesService IT FailAuthz {Guid.NewGuid():N}");
        var authorizedUserId = await TestSupport.SeedUserAsync(connection, tenantId, "Authorized Claimer 2");
        var unauthorizedUserId = await TestSupport.SeedUserAsync(connection, tenantId, "Unauthorized Failer");
        var queueId = await TestSupport.SeedQueueAsync(connection, tenantId, $"Fail Authz Queue {Guid.NewGuid():N}");
        await TestSupport.SeedQueueItemAsync(connection, queueId);

        await using var dbForClaim = TestSupport.BuildContext(tenantId);
        var authorizedConsumer = new EfQueueConsumer(dbForClaim, new FakePermissionChecker { GrantAll = true }, TestSupport.MakeTenantAccessor(tenantId), new FixedCallerContextAccessor(authorizedUserId), TimeProvider.System);
        var claimed = await authorizedConsumer.ClaimNextAsync(queueId, Guid.NewGuid(), tenantId);
        Assert.NotNull(claimed);

        await using var dbForFail = TestSupport.BuildContext(tenantId);
        var unauthorizedConsumer = new EfQueueConsumer(dbForFail, new FakePermissionChecker { GrantAll = false }, TestSupport.MakeTenantAccessor(tenantId), new FixedCallerContextAccessor(unauthorizedUserId), TimeProvider.System);

        await Assert.ThrowsAsync<QueueAuthorizationException>(
            () => unauthorizedConsumer.FailAsync(claimed!.ItemId, claimed.ProcessedByConsumerId, "boom"));

        var (statusId, retryCount, _) = await TestSupport.ReadItemStateAsync(connection, claimed.ItemId);
        Assert.Equal((byte)2, statusId); // still InProgress - never failed
        Assert.Equal(0, retryCount);
    }
}
