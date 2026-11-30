// File: WorkflowLayoutStoreIntegrationTests.cs
// Real-database integration tests for EfWorkflowLayoutStore against the real
// studio.WorkflowLayouts table (0021_Studio_WorkflowLayoutsSchemaAndTable.sql). Same real,
// unmodified production DI wiring as ChatSessionStoreIntegrationTests - no mocked DbContext, and
// ApplyTenantFilters' real global query filter is what enforces tenant isolation here.

using AgentPlatform.WebApiGateway.Application.Interfaces;
using AgentPlatform.WebApiGateway.Domain.Exceptions;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AgentPlatform.WebApiGateway.Tests.Integration;

/// <summary>Real-database tests for <see cref="IWorkflowLayoutStore"/>'s EF Core implementation.</summary>
public sealed class WorkflowLayoutStoreIntegrationTests : IAsyncLifetime
{
    private ServiceProvider _root = null!;

    /// <summary>Builds the real DI container once before this class's tests run.</summary>
    public Task InitializeAsync()
    {
        _root = TestSupport.BuildServiceProvider();
        return Task.CompletedTask;
    }

    /// <summary>Disposes the DI container.</summary>
    public Task DisposeAsync()
    {
        _root.Dispose();
        return Task.CompletedTask;
    }

    /// <summary>Inserts a real registry.WorkflowDefinitions row for the tenant - the FK target of studio.WorkflowLayouts.</summary>
    private static async Task<Guid> CreateWorkflowAsync(Guid tenantId, Guid authorUserId)
    {
        var workflowId = Guid.NewGuid();
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync().ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "INSERT INTO registry.WorkflowDefinitions (WorkflowId, TenantId, Name, CreatedBy) VALUES (@Id, @TenantId, @Name, @CreatedBy);";
        command.Parameters.AddWithValue("@Id", workflowId);
        command.Parameters.AddWithValue("@TenantId", tenantId);
        command.Parameters.AddWithValue("@Name", $"layout-test-{workflowId:N}");
        command.Parameters.AddWithValue("@CreatedBy", authorUserId);
        await command.ExecuteNonQueryAsync().ConfigureAwait(false);
        return workflowId;
    }

    /// <summary>Nothing saved yet: Get returns null so the client falls back to the auto layout.</summary>
    [Fact]
    public async Task Get_NothingSaved_ReturnsNull()
    {
        var (tenantId, userId) = await TestSupport.CreateTestTenantAsync();
        var workflowId = await CreateWorkflowAsync(tenantId, userId);

        await TestSupport.RunAsTenantAsync(_root, tenantId, async scoped =>
        {
            var store = scoped.GetRequiredService<IWorkflowLayoutStore>();
            Assert.Null(await store.GetAsync(workflowId, tenantId, CancellationToken.None));
        });
    }

    /// <summary>Put then Get round-trips positions and direction; a second Put replaces (not merges) the first, which is how Tidy layout clears overrides.</summary>
    [Fact]
    public async Task Put_ThenGet_RoundTrips_AndSecondPutReplaces()
    {
        var (tenantId, userId) = await TestSupport.CreateTestTenantAsync();
        var workflowId = await CreateWorkflowAsync(tenantId, userId);

        await TestSupport.RunAsTenantAsync(_root, tenantId, async scoped =>
        {
            var store = scoped.GetRequiredService<IWorkflowLayoutStore>();

            await store.PutAsync(workflowId, tenantId, userId,
                new Dictionary<string, NodeLayoutPosition> { ["a"] = new(10.5, 20), ["b"] = new(300, -4) }, "vertical", CancellationToken.None);

            var loaded = await store.GetAsync(workflowId, tenantId, CancellationToken.None);
            Assert.NotNull(loaded);
            Assert.Equal("vertical", loaded!.Direction);
            Assert.Equal(2, loaded.Positions.Count);
            Assert.Equal(new NodeLayoutPosition(10.5, 20), loaded.Positions["a"]);
            Assert.Equal(new NodeLayoutPosition(300, -4), loaded.Positions["b"]);

            await store.PutAsync(workflowId, tenantId, userId, new Dictionary<string, NodeLayoutPosition>(), "horizontal", CancellationToken.None);

            var cleared = await store.GetAsync(workflowId, tenantId, CancellationToken.None);
            Assert.NotNull(cleared);
            Assert.Empty(cleared!.Positions);
            Assert.Equal("horizontal", cleared.Direction);
        });
    }

    /// <summary>Another tenant can neither read a layout nor write one against a workflow it does not own.</summary>
    [Fact]
    public async Task OtherTenant_CannotReadOrWrite()
    {
        var (tenantA, userA) = await TestSupport.CreateTestTenantAsync();
        var (tenantB, userB) = await TestSupport.CreateOtherTenantAsync();
        var workflowA = await CreateWorkflowAsync(tenantA, userA);

        await TestSupport.RunAsTenantAsync(_root, tenantA, async scoped =>
        {
            var store = scoped.GetRequiredService<IWorkflowLayoutStore>();
            await store.PutAsync(workflowA, tenantA, userA, new Dictionary<string, NodeLayoutPosition> { ["a"] = new(1, 2) }, "horizontal", CancellationToken.None);
        });

        await TestSupport.RunAsTenantAsync(_root, tenantB, async scoped =>
        {
            var store = scoped.GetRequiredService<IWorkflowLayoutStore>();
            Assert.Null(await store.GetAsync(workflowA, tenantB, CancellationToken.None));
            await Assert.ThrowsAsync<WorkflowLayoutWorkflowNotFoundException>(() =>
                store.PutAsync(workflowA, tenantB, userB, new Dictionary<string, NodeLayoutPosition> { ["evil"] = new(0, 0) }, "horizontal", CancellationToken.None));
        });

        // Tenant A's layout is untouched by B's rejected write.
        await TestSupport.RunAsTenantAsync(_root, tenantA, async scoped =>
        {
            var store = scoped.GetRequiredService<IWorkflowLayoutStore>();
            var layout = await store.GetAsync(workflowA, tenantA, CancellationToken.None);
            Assert.Single(layout!.Positions);
            Assert.True(layout.Positions.ContainsKey("a"));
        });
    }

    /// <summary>An unknown direction is rejected rather than stored (the table's CHECK would otherwise surface it as a raw SQL error).</summary>
    [Fact]
    public async Task Put_UnknownDirection_Throws()
    {
        var (tenantId, userId) = await TestSupport.CreateTestTenantAsync();
        var workflowId = await CreateWorkflowAsync(tenantId, userId);

        await TestSupport.RunAsTenantAsync(_root, tenantId, async scoped =>
        {
            var store = scoped.GetRequiredService<IWorkflowLayoutStore>();
            await Assert.ThrowsAsync<ArgumentException>(() =>
                store.PutAsync(workflowId, tenantId, userId, new Dictionary<string, NodeLayoutPosition>(), "diagonal", CancellationToken.None));
        });
    }
}
