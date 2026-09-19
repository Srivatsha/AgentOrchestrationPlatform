// File: FakeTenantResolutionStrategy.cs
// A configurable ITenantResolutionStrategy test double used to drive TenantResolutionMiddleware
// deterministically - resolving, or not, without depending on real claims/HTTP plumbing beyond
// what DefaultHttpContext already provides.

using Microsoft.AspNetCore.Http;

using AgentPlatform.MultiTenancy.Application.Interfaces;
using AgentPlatform.MultiTenancy.Domain.ValueObjects;

namespace AgentPlatform.MultiTenancy.Tests.TestDoubles;

/// <summary>Test-only strategy that always returns a fixed, configured result.</summary>
public sealed class FakeTenantResolutionStrategy : ITenantResolutionStrategy
{
    private readonly TenantId? _result;

    /// <summary>
    /// Creates the strategy with the fixed result it will always return.
    /// </summary>
    /// <param name="result">The tenant to resolve, or null to simulate a resolution miss.</param>
    public FakeTenantResolutionStrategy(TenantId? result)
    {
        _result = result;
    }

    /// <summary>Returns the fixed, configured result regardless of <paramref name="context"/>.</summary>
    /// <param name="context">Ignored.</param>
    public Task<TenantId?> TryResolveAsync(HttpContext context) => Task.FromResult(_result);
}
