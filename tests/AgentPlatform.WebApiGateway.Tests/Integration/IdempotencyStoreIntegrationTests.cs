// File: IdempotencyStoreIntegrationTests.cs
// Real-database integration tests for EfIdempotencyStore against the real
// execution.IdempotencyKeys table (0013_Execution_IdempotencyKeys.sql), including the real
// unique-constraint concurrency race TryReserveAsync's own doc comment describes - the
// insert-first design that replaced the original read-then-write shape after security-agent
// review of this chunk found the original shape did not actually close the race.

using System.Security.Cryptography;
using System.Text;
using AgentPlatform.WebApiGateway.Application.Interfaces;
using AgentPlatform.WebApiGateway.Domain.ValueObjects;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AgentPlatform.WebApiGateway.Tests.Integration;

/// <summary>Real-database tests for <see cref="IIdempotencyStore"/>'s EF Core implementation - see this file's own header.</summary>
public sealed class IdempotencyStoreIntegrationTests : IAsyncLifetime
{
    /// <summary>The real production DI container this test class's cases resolve services from.</summary>
    private ServiceProvider _root = null!;

    /// <summary>xUnit lifecycle hook: builds the real DI container once before this class's tests run.</summary>
    public Task InitializeAsync()
    {
        _root = TestSupport.BuildServiceProvider();
        return Task.CompletedTask;
    }

    /// <summary>xUnit lifecycle hook: disposes the DI container after this class's tests finish.</summary>
    public Task DisposeAsync()
    {
        _root.Dispose();
        return Task.CompletedTask;
    }

    /// <summary>Computes a SHA-256 digest of the given string, for use as a test request-body hash.</summary>
    /// <param name="content">The content to hash.</param>
    private static byte[] Hash(string content) => SHA256.HashData(Encoding.UTF8.GetBytes(content));

    /// <summary>Verifies a fresh key reserves successfully, and TryReserveAsync again for the same key reports Reserved = false with the (still in-flight) existing row.</summary>
    [Fact]
    public async Task TryReserveAsync_FreshKey_Reserves_AndSecondAttemptSeesInFlightRow()
    {
        var (tenantId, _) = await TestSupport.CreateTestTenantAsync();

        await TestSupport.RunAsTenantAsync(_root, tenantId, async scoped =>
        {
            var store = scoped.GetRequiredService<IIdempotencyStore>();
            var key = Guid.NewGuid().ToString();
            var hash = Hash("{\"a\":1}");

            var first = await store.TryReserveAsync(new TenantId(tenantId), "POST /api/v1/runs", key, hash);
            Assert.True(first.Reserved);
            Assert.Null(first.Existing);

            var second = await store.TryReserveAsync(new TenantId(tenantId), "POST /api/v1/runs", key, hash);
            Assert.False(second.Reserved);
            Assert.Equal(IIdempotencyStore.InFlightStatusCode, second.Existing!.ResponseStatusCode);
        });
    }

    /// <summary>Verifies CompleteAsync overwrites the reservation with the real response, and a later TryReserveAsync for the same key reports it as completed (no longer in-flight).</summary>
    [Fact]
    public async Task CompleteAsync_OverwritesReservation_WithRealResponse()
    {
        var (tenantId, _) = await TestSupport.CreateTestTenantAsync();

        await TestSupport.RunAsTenantAsync(_root, tenantId, async scoped =>
        {
            var store = scoped.GetRequiredService<IIdempotencyStore>();
            var key = Guid.NewGuid().ToString();
            var hash = Hash("{\"a\":1}");

            await store.TryReserveAsync(new TenantId(tenantId), "POST /api/v1/runs", key, hash);
            await store.CompleteAsync(new TenantId(tenantId), "POST /api/v1/runs", key, 202, "{\"runId\":\"x\"}");

            var reservation = await store.TryReserveAsync(new TenantId(tenantId), "POST /api/v1/runs", key, hash);
            Assert.False(reservation.Reserved);
            Assert.Equal(202, reservation.Existing!.ResponseStatusCode);
            Assert.Equal("{\"runId\":\"x\"}", reservation.Existing.ResponseBodyJson);
            Assert.Equal(hash, reservation.Existing.RequestBodyHash);
        });
    }

    /// <summary>Verifies ReleaseAsync deletes the reservation entirely, so the same key can be reserved again from scratch - the "action faulted, allow a real retry" path.</summary>
    [Fact]
    public async Task ReleaseAsync_DeletesReservation_KeyBecomesReservableAgain()
    {
        var (tenantId, _) = await TestSupport.CreateTestTenantAsync();

        await TestSupport.RunAsTenantAsync(_root, tenantId, async scoped =>
        {
            var store = scoped.GetRequiredService<IIdempotencyStore>();
            var key = Guid.NewGuid().ToString();
            var hash = Hash("{\"a\":1}");

            await store.TryReserveAsync(new TenantId(tenantId), "POST /api/v1/runs", key, hash);
            await store.ReleaseAsync(new TenantId(tenantId), "POST /api/v1/runs", key);

            var reservation = await store.TryReserveAsync(new TenantId(tenantId), "POST /api/v1/runs", key, hash);
            Assert.True(reservation.Reserved);
        });
    }

    /// <summary>Verifies the Multi-Tenancy global query filter prevents one tenant's idempotency key from ever being visible to another tenant, even with an identical literal key string.</summary>
    [Fact]
    public async Task TryReserveAsync_DifferentTenant_NeverSeesAnotherTenantsKey()
    {
        var (tenantA, _) = await TestSupport.CreateTestTenantAsync();
        var (tenantB, _) = await TestSupport.CreateOtherTenantAsync();
        var sharedKeyString = Guid.NewGuid().ToString();

        await TestSupport.RunAsTenantAsync(_root, tenantA, async scoped =>
        {
            var store = scoped.GetRequiredService<IIdempotencyStore>();
            await store.TryReserveAsync(new TenantId(tenantA), "POST /api/v1/runs", sharedKeyString, Hash("a"));
            await store.CompleteAsync(new TenantId(tenantA), "POST /api/v1/runs", sharedKeyString, 202, "a-response");
        });

        await TestSupport.RunAsTenantAsync(_root, tenantB, async scoped =>
        {
            var store = scoped.GetRequiredService<IIdempotencyStore>();
            // Tenant B reserving the identical key string must succeed (Reserved = true) - if the
            // tenant filter were broken, this would instead see tenant A's completed row.
            var reservation = await store.TryReserveAsync(new TenantId(tenantB), "POST /api/v1/runs", sharedKeyString, Hash("a"));
            Assert.True(reservation.Reserved);
        });
    }

    /// <summary>Verifies the real unique-constraint concurrency guard: two concurrent TryReserveAsync calls for the same key against real SQL Server never throw, and exactly one wins.</summary>
    [Fact]
    public async Task TryReserveAsync_ConcurrentReservationsForSameKey_ExactlyOneWins_OtherIsToldSoNotThrown()
    {
        var (tenantId, _) = await TestSupport.CreateTestTenantAsync();

        await TestSupport.RunAsTenantAsync(_root, tenantId, async scoped =>
        {
            var key = Guid.NewGuid().ToString();
            var hash = Hash("concurrent");

            // Two separate scopes (separate DbContext instances), racing to insert the identical
            // (tenant, endpoint, key) row - modeling two concurrent HTTP requests carrying the
            // same Idempotency-Key header.
            using var scopeA = _root.CreateScope();
            using var scopeB = _root.CreateScope();
            var storeA = scopeA.ServiceProvider.GetRequiredService<IIdempotencyStore>();
            var storeB = scopeB.ServiceProvider.GetRequiredService<IIdempotencyStore>();

            var taskA = storeA.TryReserveAsync(new TenantId(tenantId), "POST /api/v1/runs", key, hash);
            var taskB = storeB.TryReserveAsync(new TenantId(tenantId), "POST /api/v1/runs", key, hash);

            // Neither call should throw - EfIdempotencyStore.TryReserveAsync narrowly catches only
            // the real unique-constraint violation and reports the loser's result, never an exception.
            var results = await Task.WhenAll(taskA, taskB);

            Assert.Single(results, r => r.Reserved);
            Assert.Single(results, r => !r.Reserved);
        });
    }
}
