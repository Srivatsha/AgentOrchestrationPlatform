// File: InMemorySecretBackendChaosTests.cs
// Covers component-technical-specification.md §11's chaos-test requirement: "kill the Broker
// process immediately after issuance, before the caller's session opens - confirm the
// backend's own TTL still expires the credential without the Broker's help." This machine has
// no real Vault/CyberArk server to kill a real Broker process in front of (see this chunk's
// honest environment-limitation note, restated in InMemorySecretBackend.cs's own header) - the
// closest faithful simulation available is: issue a lease, deliberately NEVER call
// RevokeAsync at all (the exact effect a killed Broker process has - it never gets the chance
// to revoke), advance the clock past the TTL, and confirm the backend itself - independent of
// any Broker-side action - now considers the lease inactive.

namespace AgentPlatform.CredentialBroker.Tests;

using AgentPlatform.CredentialBroker.Domain.ValueObjects;
using AgentPlatform.CredentialBroker.Infrastructure.ExternalServices;
using AgentPlatform.CredentialBroker.Tests.Fakes;

using Xunit;

/// <summary>The chaos-test suite for <see cref="InMemorySecretBackend"/> - see this file's header for what it simulates and why.</summary>
public sealed class InMemorySecretBackendChaosTests
{
    private static readonly CredentialScope TestScope = new("Snowflake", "read-only");
    private static readonly TenantId TestTenant = new(Guid.NewGuid());

    /// <summary>The chaos test itself: a lease issued and then never revoked still becomes inactive once its TTL elapses, purely from the backend's own clock check.</summary>
    [Fact]
    public async Task Lease_ExpiresByBackendTtl_EvenWhenRevokeAsyncIsNeverCalled()
    {
        var clock = new ManualTimeProvider(DateTimeOffset.UtcNow);
        var backend = new InMemorySecretBackend(clock);

        var lease = await backend.IssueAsync(TestTenant, TestScope, TimeSpan.FromSeconds(30));

        // Immediately after issuance (before the caller's session would even open), the backend
        // itself considers the lease active - this is the state a real Vault lease would also
        // be in at this instant.
        Assert.True(backend.IsLeaseActive(lease));

        // Simulate the Broker process dying right here: RevokeAsync is deliberately never
        // called for the rest of this test. Advance the clock past the TTL.
        clock.Advance(TimeSpan.FromSeconds(31));

        // The backend's own TTL - not any action the (dead) Broker process took - is what makes
        // this assertion true.
        Assert.False(backend.IsLeaseActive(lease));
        Assert.Equal(0, backend.RevokeCallCount);
    }

    /// <summary>Negative control for the chaos test above: before the TTL elapses, the lease is still active.</summary>
    [Fact]
    public async Task Lease_RemainsActive_BeforeItsTtlElapses()
    {
        var clock = new ManualTimeProvider(DateTimeOffset.UtcNow);
        var backend = new InMemorySecretBackend(clock);

        var lease = await backend.IssueAsync(TestTenant, TestScope, TimeSpan.FromMinutes(15));
        clock.Advance(TimeSpan.FromMinutes(10));

        Assert.True(backend.IsLeaseActive(lease));
    }

    /// <summary>The deterministic-revocation path (distinct from TTL expiry above): an explicit RevokeAsync call marks the lease inactive immediately, even far from its TTL.</summary>
    [Fact]
    public async Task RevokeAsync_MarksLeaseInactive_ImmediatelyRegardlessOfTtl()
    {
        var clock = new ManualTimeProvider(DateTimeOffset.UtcNow);
        var backend = new InMemorySecretBackend(clock);

        var lease = await backend.IssueAsync(TestTenant, TestScope, TimeSpan.FromHours(1));
        Assert.True(backend.IsLeaseActive(lease));

        await backend.RevokeAsync(lease);

        Assert.False(backend.IsLeaseActive(lease));
        Assert.Equal(1, backend.RevokeCallCount);
    }
}
