// File: ClaimBasedTenantResolutionStrategyTests.cs
// Unit-level tests for the mandatory claim-based strategy: it must resolve a well-formed claim,
// and return null (never throw) for every kind of "not found" - missing claim, malformed value,
// unauthenticated request - since the middleware's fall-through-to-next-strategy behavior (and,
// with only one strategy registered, its fail-closed rejection) depends on that LSP contract
// holding exactly.

using System.Security.Claims;

using Microsoft.AspNetCore.Http;

using AgentPlatform.MultiTenancy.Domain.ValueObjects;
using AgentPlatform.MultiTenancy.Infrastructure.Resolution;

using Xunit;

namespace AgentPlatform.MultiTenancy.Tests;

/// <summary>Tests for <see cref="ClaimBasedTenantResolutionStrategy"/>.</summary>
public sealed class ClaimBasedTenantResolutionStrategyTests
{
    private readonly ClaimBasedTenantResolutionStrategy _strategy = new();

    /// <summary>A well-formed <c>tenant_id</c> claim resolves to the matching <see cref="TenantId"/>.</summary>
    [Fact]
    public async Task TryResolveAsync_WithValidClaim_ResolvesTenant()
    {
        var expected = TenantId.New();
        var context = ContextWithClaim(ClaimBasedTenantResolutionStrategy.TenantIdClaimType, expected.Value.ToString());

        var result = await _strategy.TryResolveAsync(context);

        Assert.Equal(expected, result);
    }

    /// <summary>No <c>tenant_id</c> claim at all resolves to null, not an exception.</summary>
    [Fact]
    public async Task TryResolveAsync_WithNoClaim_ReturnsNull()
    {
        var context = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity()) };

        var result = await _strategy.TryResolveAsync(context);

        Assert.Null(result);
    }

    /// <summary>A malformed (non-GUID) claim value resolves to null, not an exception.</summary>
    [Fact]
    public async Task TryResolveAsync_WithMalformedClaim_ReturnsNull()
    {
        var context = ContextWithClaim(ClaimBasedTenantResolutionStrategy.TenantIdClaimType, "not-a-guid");

        var result = await _strategy.TryResolveAsync(context);

        Assert.Null(result);
    }

    /// <summary>An unauthenticated request (no principal at all) resolves to null, not an exception.</summary>
    [Fact]
    public async Task TryResolveAsync_WithNoPrincipal_ReturnsNull()
    {
        var context = new DefaultHttpContext();

        var result = await _strategy.TryResolveAsync(context);

        Assert.Null(result);
    }

    /// <summary>
    /// Builds a request context carrying a single claim of the given type/value.
    /// </summary>
    /// <param name="claimType">The claim type to add.</param>
    /// <param name="claimValue">The claim value to add.</param>
    /// <returns>An <see cref="HttpContext"/> whose <see cref="HttpContext.User"/> carries the claim.</returns>
    private static HttpContext ContextWithClaim(string claimType, string claimValue)
    {
        var identity = new ClaimsIdentity(new[] { new Claim(claimType, claimValue) }, authenticationType: "Test");
        return new DefaultHttpContext { User = new ClaimsPrincipal(identity) };
    }
}
