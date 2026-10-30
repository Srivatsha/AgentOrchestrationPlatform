// File: QueueIdempotentAddIntegrationTests.cs
// Real-database proof of this chunk's Definition of Done: "two concurrent AddItemAsync calls with
// the same Reference produce exactly one row and both calls return the same ItemId; a null
// Reference never collides across items (filtered-index behavior verified directly, not assumed)."
// Uses the real EfQueueWriter/QueuesDbContext stack against the real, DbUp-migrated
// queues.QueueItems table and its filtered UQ_QueueItems_Queue_Reference index - never a fake or an
// EnsureCreated throwaway schema.

namespace AgentPlatform.QueuesService.Tests.Integration;

using Microsoft.Data.SqlClient;

using AgentPlatform.QueuesService.Infrastructure.Persistence;
using AgentPlatform.QueuesService.Tests.Fakes;

using Xunit;

public sealed class QueueIdempotentAddIntegrationTests
{
    [Fact]
    public async Task AddItemAsync_TwoConcurrentCallsSameReference_ProduceExactlyOneRow_BothReturnSameItemId()
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();

        var tenantId = await TestSupport.SeedTenantAsync(connection, $"QueuesService IT IdempotentAdd {Guid.NewGuid():N}");
        var userId = await TestSupport.SeedUserAsync(connection, tenantId, "Idempotent Add User");
        var queueId = await TestSupport.SeedQueueAsync(connection, tenantId, $"Idempotent Add Queue {Guid.NewGuid():N}");
        var reference = $"invoice-{Guid.NewGuid():N}";

        var barrier = new Barrier(2);

        async Task<Guid> AttemptAddAsync()
        {
            await using var db = TestSupport.BuildContext(tenantId);
            var writer = new EfQueueWriter(db, new FakePermissionChecker { GrantAll = true }, TestSupport.MakeTenantAccessor(tenantId), new FixedCallerContextAccessor(userId), TimeProvider.System);

            barrier.SignalAndWait();
            return await writer.AddItemAsync(queueId, "{\"x\":1}", reference, priority: 0, dueDate: null);
        }

        var taskA = Task.Run(AttemptAddAsync);
        var taskB = Task.Run(AttemptAddAsync);
        var results = await Task.WhenAll(taskA, taskB);

        Assert.Equal(results[0], results[1]);

        await using var verifyCommand = connection.CreateCommand();
        verifyCommand.CommandText = "SELECT COUNT(*) FROM queues.QueueItems WHERE QueueId = @QueueId AND Reference = @Reference;";
        verifyCommand.Parameters.AddWithValue("@QueueId", queueId);
        verifyCommand.Parameters.AddWithValue("@Reference", reference);
        var rowCount = (int)(await verifyCommand.ExecuteScalarAsync())!;
        Assert.Equal(1, rowCount);
    }

    [Fact]
    public async Task AddItemAsync_NullReference_NeverCollidesAcrossItems()
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();

        var tenantId = await TestSupport.SeedTenantAsync(connection, $"QueuesService IT NullRef {Guid.NewGuid():N}");
        var userId = await TestSupport.SeedUserAsync(connection, tenantId, "Null Ref User");
        var queueId = await TestSupport.SeedQueueAsync(connection, tenantId, $"Null Ref Queue {Guid.NewGuid():N}");

        await using var db = TestSupport.BuildContext(tenantId);
        var writer = new EfQueueWriter(db, new FakePermissionChecker { GrantAll = true }, TestSupport.MakeTenantAccessor(tenantId), new FixedCallerContextAccessor(userId), TimeProvider.System);

        var firstId = await writer.AddItemAsync(queueId, "{\"x\":1}", reference: null, priority: 0, dueDate: null);
        var secondId = await writer.AddItemAsync(queueId, "{\"x\":2}", reference: null, priority: 0, dueDate: null);
        var thirdId = await writer.AddItemAsync(queueId, "{\"x\":3}", reference: null, priority: 0, dueDate: null);

        Assert.NotEqual(firstId, secondId);
        Assert.NotEqual(secondId, thirdId);
        Assert.NotEqual(firstId, thirdId);

        await using var verifyCommand = connection.CreateCommand();
        verifyCommand.CommandText = "SELECT COUNT(*) FROM queues.QueueItems WHERE QueueId = @QueueId AND Reference IS NULL;";
        verifyCommand.Parameters.AddWithValue("@QueueId", queueId);
        var rowCount = (int)(await verifyCommand.ExecuteScalarAsync())!;
        Assert.Equal(3, rowCount);
    }

    [Fact]
    public async Task AddItemAsync_DifferentQueuesSameReference_BothSucceed_UniquenessIsPerQueue()
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();

        var tenantId = await TestSupport.SeedTenantAsync(connection, $"QueuesService IT PerQueueRef {Guid.NewGuid():N}");
        var userId = await TestSupport.SeedUserAsync(connection, tenantId, "Per Queue Ref User");
        var queueOneId = await TestSupport.SeedQueueAsync(connection, tenantId, $"Per Queue Ref One {Guid.NewGuid():N}");
        var queueTwoId = await TestSupport.SeedQueueAsync(connection, tenantId, $"Per Queue Ref Two {Guid.NewGuid():N}");
        var reference = $"shared-ref-{Guid.NewGuid():N}";

        await using var db = TestSupport.BuildContext(tenantId);
        var writer = new EfQueueWriter(db, new FakePermissionChecker { GrantAll = true }, TestSupport.MakeTenantAccessor(tenantId), new FixedCallerContextAccessor(userId), TimeProvider.System);

        var itemInQueueOne = await writer.AddItemAsync(queueOneId, "{}", reference, priority: 0, dueDate: null);
        var itemInQueueTwo = await writer.AddItemAsync(queueTwoId, "{}", reference, priority: 0, dueDate: null);

        Assert.NotEqual(itemInQueueOne, itemInQueueTwo);
    }
}
