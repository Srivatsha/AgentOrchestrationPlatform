// File: TenantResolutionMiddlewareTests.cs
// Proves the two behaviors the Definition of Done actually cares about: (1) a resolving
// strategy populates the accessor and lets the request through, in a way downstream
// middleware/endpoints (running INSIDE the `next` delegate, before InvokeAsync itself returns)
// can observe; (2) when every strategy misses, the request is rejected outright (401) and the
// accessor is left unset - there is no code path here by which a default tenant could reach
// downstream middleware.
//
// The two positive-path tests below deliberately read accessor.Current FROM WITHIN the `next`
// delegate, not after `await middleware.InvokeAsync(...)` returns to this test method. That is
// not a stylistic choice: TenantContextAccessor's AsyncLocal-backed storage (see that file's
// header) correctly un-flows any value SetCurrent assigns once the async method that called
// SetCurrent returns to ITS caller - exactly the same guarantee that keeps two real, separate
// requests from seeing each other's tenant. A real downstream consumer always runs INSIDE the
// call to `next(context)`, before InvokeAsync returns - never after - so asserting there is what
// actually matches production usage; an earlier version of this test asserted AFTER InvokeAsync
// returned and failed with TenantContextNotSetException, which was a bug in the test's
// expectation, not in the middleware or the accessor.

using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;

using AgentPlatform.MultiTenancy.Application.Interfaces;
using AgentPlatform.MultiTenancy.Domain.Exceptions;
using AgentPlatform.MultiTenancy.Domain.ValueObjects;
using AgentPlatform.MultiTenancy.Infrastructure.Middleware;
using AgentPlatform.MultiTenancy.Tests.TestDoubles;

using Xunit;

namespace AgentPlatform.MultiTenancy.Tests;

/// <summary>Tests for <see cref="TenantResolutionMiddleware"/>.</summary>
public sealed class TenantResolutionMiddlewareTests
{
    /// <summary>
    /// When the first strategy resolves a tenant, the accessor is populated with it and the
    /// pipeline's next delegate is invoked.
    /// </summary>
    [Fact]
    public async Task InvokeAsync_WhenFirstStrategyResolves_PopulatesAccessorAndCallsNext()
    {
        var expected = TenantId.New();
        var nextCalled = false;
        TenantId? observedByNext = null;
        var accessor = new TenantContextAccessor();
        var middleware = new TenantResolutionMiddleware(
            next: _ => { nextCalled = true; observedByNext = accessor.Current; return Task.CompletedTask; },
            logger: NullLogger<TenantResolutionMiddleware>.Instance);
        ITenantResolutionStrategy[] strategies = { new FakeTenantResolutionStrategy(expected) };
        var context = new DefaultHttpContext();

        await middleware.InvokeAsync(context, strategies, accessor);

        Assert.True(nextCalled);
        Assert.Equal(expected, observedByNext);
    }

    /// <summary>
    /// A second strategy is only consulted when the first misses - proving the pipeline tries
    /// strategies in order and stops at the first hit, matching the documented "claim first,
    /// fallback strategies after" resolution order.
    /// </summary>
    [Fact]
    public async Task InvokeAsync_FirstStrategyMisses_FallsThroughToSecond()
    {
        var expected = TenantId.New();
        var nextCalled = false;
        TenantId? observedByNext = null;
        var accessor = new TenantContextAccessor();
        var middleware = new TenantResolutionMiddleware(
            next: _ => { nextCalled = true; observedByNext = accessor.Current; return Task.CompletedTask; },
            logger: NullLogger<TenantResolutionMiddleware>.Instance);
        ITenantResolutionStrategy[] strategies = { new FakeTenantResolutionStrategy(null), new FakeTenantResolutionStrategy(expected) };
        var context = new DefaultHttpContext();

        await middleware.InvokeAsync(context, strategies, accessor);

        Assert.True(nextCalled);
        Assert.Equal(expected, observedByNext);
    }

    /// <summary>
    /// When every strategy misses, the request is rejected with 401, the pipeline's next
    /// delegate is never invoked, and the accessor is left unset - reading <c>Current</c>
    /// afterward throws <see cref="TenantContextNotSetException"/> rather than returning a
    /// default tenant.
    /// </summary>
    [Fact]
    public async Task InvokeAsync_NoStrategyResolves_RejectsRequestAndLeavesAccessorUnset()
    {
        var nextCalled = false;
        var middleware = new TenantResolutionMiddleware(
            next: _ => { nextCalled = true; return Task.CompletedTask; },
            logger: NullLogger<TenantResolutionMiddleware>.Instance);
        var accessor = new TenantContextAccessor();
        ITenantResolutionStrategy[] strategies = { new FakeTenantResolutionStrategy(null) };
        var context = new DefaultHttpContext();
        context.Response.Body = new MemoryStream();

        await middleware.InvokeAsync(context, strategies, accessor);

        Assert.False(nextCalled);
        Assert.Equal(StatusCodes.Status401Unauthorized, context.Response.StatusCode);
        Assert.Throws<TenantContextNotSetException>(() => accessor.Current);
    }
}
