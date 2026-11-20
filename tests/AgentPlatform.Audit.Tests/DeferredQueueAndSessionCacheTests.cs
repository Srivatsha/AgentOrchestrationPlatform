// File: DeferredQueueAndSessionCacheTests.cs
// Unit tests of build-platform-audit's bounded memory (QA-11, PA-F05), with small injected capacities and no database:
//   * AuditDeferredQueue drops the OLDEST item of a full lane and counts it, and the two lanes are independent: an anonymous flood that overflows the
//     anonymous lane drops nothing from the authenticated lane (the first-seen row's lane);
//   * events are routed by AuditDeferredLanes.IsAnonymous (anonymous caller without a tenant; a proven tenant goes to the authenticated lane);
//   * AuditSessionCache marks a token id once, and clears itself when its capacity is reached.

using System.Collections.Concurrent;
using AgentPlatform.Audit.Application;
using AgentPlatform.Audit.AspNetCore;
using AgentPlatform.Audit.Domain;
using AgentPlatform.Audit.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace AgentPlatform.Audit.Tests;

/// <summary>The deferred queue's lanes and the session cache; see this file's header.</summary>
public sealed class DeferredQueueAndSessionCacheTests
{
    /// <summary>A coalescer that records what it receives and can be held closed (so the queue fills up behind it).</summary>
    private sealed class GatedCoalescer : IAuditCoalescingWriter
    {
        private readonly TaskCompletionSource _gate = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public GatedCoalescer(bool open) => Open = open;

        public bool Open { get; private set; }

        public ConcurrentQueue<string> Keys { get; } = new();

        public void Release()
        {
            Open = true;
            _gate.TrySetResult();
        }

        public async Task AppendCoalescedAsync(AuditEvent auditEvent, string key, CancellationToken cancellationToken = default)
        {
            if (!Open)
            {
                await _gate.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            }

            Keys.Enqueue(key);
        }

        public Task FlushAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private static AuditEvent Anonymous(string type = "access.authentication.failed") =>
        new() { Category = "access", EventType = type, Outcome = AuditOutcome.Denied, Caller = new AuditCallerContext { PrincipalType = AuditPrincipalType.Anonymous } };

    private static AuditEvent Authenticated() =>
        new() { Category = "access", EventType = "access.session.first-seen", Outcome = AuditOutcome.Granted, Caller = new AuditCallerContext { PrincipalType = AuditPrincipalType.User, TenantId = Guid.NewGuid(), UserId = Guid.NewGuid() } };

    private static async Task WaitAsync(Func<bool> done)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!done() && DateTime.UtcNow < deadline)
        {
            await Task.Delay(20);
        }
    }

    /// <summary>A full anonymous lane drops its oldest items (counted); the authenticated lane loses nothing.</summary>
    [Fact]
    public async Task FullAnonymousLane_DropsOldest_AndTheAuthenticatedLaneLosesNothing()
    {
        var anonymous = new GatedCoalescer(open: false);
        var authenticated = new GatedCoalescer(open: true);
        var queue = new AuditDeferredQueue(anonymous, authenticated, new AuditOptions { BufferCapacity = 3, AuthenticatedBufferCapacity = 3 }, NullLogger<AuditDeferredQueue>.Instance);
        using var stop = new CancellationTokenSource();
        await queue.StartAsync(stop.Token);
        try
        {
            queue.Enqueue(Anonymous(), "a-0");
            await WaitAsync(() => !queue.IsIdle); // the reader took a-0 and is blocked inside the coalescer
            await Task.Delay(100);
            for (var i = 1; i <= 10; i++)
            {
                queue.Enqueue(Anonymous(), "a-" + i);
            }

            queue.Enqueue(Authenticated(), "session|1");
            await WaitAsync(() => authenticated.Keys.Count == 1);

            // Capacity 3 behind the blocked a-0: a-1..a-10 leave a-8, a-9, a-10; seven were dropped, oldest first.
            Assert.Equal(7, queue.AnonymousDropped);
            Assert.Equal(0, queue.AuthenticatedDropped);
            Assert.Equal(new[] { "session|1" }, authenticated.Keys.ToArray());

            anonymous.Release();
            await WaitAsync(() => queue.IsIdle);
            Assert.Equal(new[] { "a-0", "a-8", "a-9", "a-10" }, anonymous.Keys.ToArray());
            Assert.Equal(7, queue.Dropped);
        }
        finally
        {
            anonymous.Release();
            await queue.StopAsync(CancellationToken.None);
        }
    }

    /// <summary>Lane choice: an anonymous caller without a tenant is anonymous; a user, a service, or an anonymous caller with a proven tenant is not.</summary>
    [Fact]
    public void LaneChoice_FollowsTheCallerAndTheProvenTenant()
    {
        Assert.True(AuditDeferredLanes.IsAnonymous(Anonymous()));
        Assert.True(AuditDeferredLanes.IsAnonymous(new AuditEvent { Category = "x", EventType = "y", Outcome = AuditOutcome.Denied }));
        Assert.False(AuditDeferredLanes.IsAnonymous(Authenticated()));
        Assert.False(AuditDeferredLanes.IsAnonymous(Anonymous() with { TenantId = Guid.NewGuid() }));
        Assert.False(AuditDeferredLanes.IsAnonymous(new AuditEvent { Category = "x", EventType = "y", Outcome = AuditOutcome.Denied, Caller = new AuditCallerContext { PrincipalType = AuditPrincipalType.Service, ClientId = "agent-runner" } }));
    }

    /// <summary>The session cache marks a token id once, and clears itself at its capacity (the next id starts a fresh set).</summary>
    [Fact]
    public void SessionCache_MarksOnce_AndClearsAtCapacity()
    {
        var cache = new AuditSessionCache(capacity: 3);
        Assert.True(cache.TryMarkFirst("j1"));
        Assert.False(cache.TryMarkFirst("j1"));
        Assert.True(cache.TryMarkFirst("j2"));
        Assert.True(cache.TryMarkFirst("j3"));
        Assert.Equal(3, cache.Count);

        // Full: the next call clears the set first, so j4 is new and j1 is first-seen again afterwards.
        Assert.True(cache.TryMarkFirst("j4"));
        Assert.Equal(1, cache.Count);
        Assert.True(cache.TryMarkFirst("j1"));
        Assert.False(cache.TryMarkFirst("j4"));
    }
}
