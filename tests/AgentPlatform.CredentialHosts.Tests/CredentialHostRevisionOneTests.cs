// File: CredentialHostRevisionOneTests.cs
// Revision cycle 1 of the connection wizard, allowed-hosts side, over the real service, store and reader on the test database:
//   * WA-F03 (a case variant of a bound pair is still BOUND, the reader compares with an explicit case-insensitive collation);
//   * WA-F04 (the lazy expiry never deletes an entry that was approved after it was found, and never audits a removal that did not happen);
//   * QA-A02 (d) (gated, repeated races on an allowed-host entry: two approvers of one entry, two identical adds, and an add racing an approval on the same scope).

using AgentPlatform.CredentialHosts.Application;
using AgentPlatform.CredentialHosts.Domain;
using AgentPlatform.CredentialHosts.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using static AgentPlatform.CredentialHosts.Tests.DbFixture;

namespace AgentPlatform.CredentialHosts.Tests;

/// <summary>Case variants, lazy expiry and races of the allowed-host list.</summary>
public sealed class CredentialHostRevisionOneTests
{
    private const int Iterations = 20;

    private sealed class NoAudit : ICredentialHostAudit
    {
        public System.Collections.Concurrent.ConcurrentQueue<CredentialHostAuditEvent> Events { get; } = new();

        /// <summary>Keeps the event (thread safe) and succeeds.</summary>
        public Task RecordAsync(CredentialHostAuditEvent auditEvent, bool required, CancellationToken cancellationToken)
        {
            Events.Enqueue(auditEvent);
            return Task.CompletedTask;
        }
    }

    private sealed class AllowAll : ICredentialHostPlatformList
    {
        /// <summary>Accepts every pattern (the platform network list is not under test here).</summary>
        public bool Allows(string targetType, CredentialHostPattern pattern) => true;
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;

        /// <summary>The settable current time.</summary>
        public override DateTimeOffset GetUtcNow() => Now;
    }

    /// <summary>Runs the calls on separate tasks released together by a start gate; returns each call's exception (null when it succeeded).</summary>
    private static async Task<Exception?[]> RaceAsync(params Func<Task>[] calls)
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var parked = 0;
        var tasks = calls.Select(call => Task.Run(async () =>
        {
            Interlocked.Increment(ref parked);
            await gate.Task.ConfigureAwait(false);
            try
            {
                await call().ConfigureAwait(false);
                return null;
            }
            catch (Exception ex)
            {
                return ex;
            }
        })).ToArray();
        while (Volatile.Read(ref parked) < calls.Length)
        {
            await Task.Yield();
        }

        await Task.Delay(50);
        gate.SetResult();
        return await Task.WhenAll(tasks);
    }

    /// <summary>The real list service over the given store with an allow-all platform list.</summary>
    private static CredentialHostListService ServiceOver(ICredentialHostListStore store, NoAudit audit, Clock? clock = null) =>
        new(store, new AllowAll(), audit, clock ?? new Clock(), NullLogger<CredentialHostListService>.Instance);

    /// <summary>WA-F03: once a scope is bound, a case variant of its target type and scope name (httpapi, upper-case scope) is read as the SAME bound scope, so an unlisted host is HostNotListed and never an unbound legacy allow.</summary>
    [Fact]
    public async Task CaseVariantOfABoundPair_IsStillBound()
    {
        var store = new SqlCredentialHostListStore(() => ConnectionString);
        var reader = new SqlCredentialHostListReader(() => ConnectionString, NullLogger<SqlCredentialHostListReader>.Instance);
        var policy = new CredentialHostPolicy(reader, NullLogger<CredentialHostPolicy>.Instance);
        var service = ServiceOver(store, new NoAudit());
        var tenant = await NewTenantAsync();
        var scope = await NewScopeAsync();
        var adder = new CredentialHostActor(tenant, await NewUserAsync());
        var approver = new CredentialHostActor(tenant, await NewUserAsync());
        var pending = await service.AddAsync(adder, "HttpApi", scope, "api.example.com", null, CancellationToken.None);
        await service.ApproveAsync(approver, pending.EntryId, pending.RowVersion, CancellationToken.None);
        CredentialHostQuery Query(string type, string name, string url) =>
            new(tenant, type, name, CredentialHostNormalizer.FromUrl(new Uri(url)).Value!, CredentialRevisionState.Active, CredentialHostPurpose.RunCall);

        var exact = await policy.EvaluateAsync(Query("HttpApi", scope, "https://evil.example.net/"), CancellationToken.None);
        var variant = await policy.EvaluateAsync(Query("httpapi", scope.ToUpperInvariant(), "https://evil.example.net/"), CancellationToken.None);
        var listedVariant = await policy.EvaluateAsync(Query("HTTPAPI", scope.ToUpperInvariant(), "https://api.example.com/"), CancellationToken.None);

        Assert.Equal(CredentialHostRefusal.HostNotListed, exact.Refusal);
        Assert.Equal(CredentialHostRefusal.HostNotListed, variant.Refusal);
        Assert.False(variant.MayDeliver);
        Assert.Equal(CredentialHostOutcome.Allow, listedVariant.Outcome);
        Assert.Equal(CredentialScopeBindingState.Bound, await policy.GetStateAsync(tenant, "httpapi", scope.ToUpperInvariant(), CancellationToken.None));
    }

    /// <summary>WA-F04: the guarded delete removes only a row that is still Pending and older than the cutoff: an Active row and a newer Pending row stay; an older Pending row goes.</summary>
    [Fact]
    public async Task DeleteExpiredPending_OnlyDeletesAStillPendingOlderRow()
    {
        var store = new SqlCredentialHostListStore(() => ConnectionString);
        var service = ServiceOver(store, new NoAudit());
        var tenant = await NewTenantAsync();
        var scope = await NewScopeAsync();
        var adder = new CredentialHostActor(tenant, await NewUserAsync());
        var approver = new CredentialHostActor(tenant, await NewUserAsync());
        var active = await service.AddAsync(adder, "HttpApi", scope, "a.example.com", null, CancellationToken.None);
        await service.ApproveAsync(approver, active.EntryId, active.RowVersion, CancellationToken.None);
        var pending = await service.AddAsync(adder, "HttpApi", scope, "b.example.com", null, CancellationToken.None);

        Assert.False(await store.DeleteExpiredPendingAsync(tenant, active.EntryId, DateTime.UtcNow.AddDays(1), CancellationToken.None));
        Assert.False(await store.DeleteExpiredPendingAsync(tenant, pending.EntryId, DateTime.UtcNow.AddDays(-1), CancellationToken.None));
        Assert.False(await store.DeleteExpiredPendingAsync(Guid.NewGuid(), pending.EntryId, DateTime.UtcNow.AddDays(1), CancellationToken.None));
        Assert.True(await store.DeleteExpiredPendingAsync(tenant, pending.EntryId, DateTime.UtcNow.AddDays(1), CancellationToken.None));

        Assert.NotNull(await store.FindEntryAsync(tenant, active.EntryId, CancellationToken.None));
        Assert.Null(await store.FindEntryAsync(tenant, pending.EntryId, CancellationToken.None));
    }

    /// <summary>A store that, right after the expiry query found its rows, lets a second person approve them (the race WA-F04 describes).</summary>
    public class ApproveAfterFindProxy : System.Reflection.DispatchProxy
    {
        /// <summary>The real store.</summary>
        public ICredentialHostListStore Inner { get; set; } = null!;

        /// <summary>Who approves.</summary>
        public Guid Approver { get; set; }

        /// <inheritdoc/>
        protected override object? Invoke(System.Reflection.MethodInfo? targetMethod, object?[]? args)
        {
            try
            {
                var result = targetMethod!.Invoke(Inner, args);
                if (targetMethod.Name == "FindExpiredPendingAsync" && result is Task<IReadOnlyList<CredentialHostEntryRecord>> task)
                {
                    return ApproveThenReturn(task, (Guid)args![0]!);
                }

                return result;
            }
            catch (System.Reflection.TargetInvocationException ex)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex.InnerException!).Throw();
                throw;
            }
        }

        /// <summary>Waits for the expiry query, approves every row it found as the configured approver, and returns the rows as found.</summary>
        private async Task<IReadOnlyList<CredentialHostEntryRecord>> ApproveThenReturn(Task<IReadOnlyList<CredentialHostEntryRecord>> task, Guid tenantId)
        {
            var found = await task.ConfigureAwait(false);
            foreach (var entry in found)
            {
                await Inner.ApproveAsync(tenantId, entry.EntryId, Approver, entry.RowVersion, _ => null, CancellationToken.None).ConfigureAwait(false);
            }

            return found;
        }
    }

    /// <summary>WA-F04: an entry approved between "found as expired" and "deleted" is NOT removed (it stays Active and bound); the trail holds the Granted EXPIRED record followed by an Error NOT_EXPIRED record, never a claim of a removal that did not happen.</summary>
    [Fact]
    public async Task LazyExpiry_NeverRemovesAnEntryApprovedInBetween()
    {
        var inner = new SqlCredentialHostListStore(() => ConnectionString);
        var tenant = await NewTenantAsync();
        var scope = await NewScopeAsync();
        var adder = new CredentialHostActor(tenant, await NewUserAsync());
        var approverId = await NewUserAsync();
        var clock = new Clock();
        var audit = new NoAudit();
        var plain = ServiceOver(inner, audit, clock);
        var pending = await plain.AddAsync(adder, "HttpApi", scope, "api.example.com", null, CancellationToken.None);
        var proxy = System.Reflection.DispatchProxy.Create<ICredentialHostListStore, ApproveAfterFindProxy>();
        ((ApproveAfterFindProxy)(object)proxy).Inner = inner;
        ((ApproveAfterFindProxy)(object)proxy).Approver = approverId;
        var service = ServiceOver(proxy, audit, clock);
        clock.Now = DateTimeOffset.UtcNow.AddDays(8);

        await service.ListAsync(adder, "HttpApi", CancellationToken.None);

        var stored = await inner.FindEntryAsync(tenant, pending.EntryId, CancellationToken.None);
        Assert.Equal("Active", stored?.Status);
        var forEntry = audit.Events.Where(e => e.EntryId == pending.EntryId && e.Action == CredentialHostAuditAction.Removed).ToList();
        Assert.Contains(forEntry, e => e.Outcome == CredentialHostAuditOutcome.Granted && e.ReasonCode == "EXPIRED");
        Assert.Contains(forEntry, e => e.Outcome == CredentialHostAuditOutcome.Error && e.ReasonCode == "NOT_EXPIRED");
    }

    /// <summary>QA-A02 (d): two different approvers approve the same Pending entry at the same moment, 20 times: exactly one succeeds, the other is refused (STALE or ENTRY_NOT_PENDING), and the scope has exactly one binding and one Active entry.</summary>
    [Fact]
    public async Task TwoApprovers_OfOneEntry_ExactlyOneWins()
    {
        var store = new SqlCredentialHostListStore(() => ConnectionString);
        for (var i = 0; i < Iterations; i++)
        {
            var service = ServiceOver(store, new NoAudit());
            var tenant = await NewTenantAsync();
            var scope = await NewScopeAsync();
            var adder = new CredentialHostActor(tenant, await NewUserAsync());
            var first = new CredentialHostActor(tenant, await NewUserAsync());
            var second = new CredentialHostActor(tenant, await NewUserAsync());
            var pending = await service.AddAsync(adder, "HttpApi", scope, "api.example.com", null, CancellationToken.None);

            var outcomes = await RaceAsync(
                () => service.ApproveAsync(first, pending.EntryId, pending.RowVersion, CancellationToken.None),
                () => service.ApproveAsync(second, pending.EntryId, pending.RowVersion, CancellationToken.None));

            Assert.Equal(1, outcomes.Count(o => o is null));
            var loser = Assert.IsType<CredentialHostException>(outcomes.Single(o => o is not null));
            Assert.Contains(loser.Code, new[] { "STALE", "ENTRY_NOT_PENDING" });
            Assert.Equal(1, (int)(await ScalarAsync("SELECT COUNT(*) FROM security.CredentialScopeHostBindings WHERE TenantId = @T AND ScopeName = @S;", ("@T", tenant), ("@S", scope)))!);
            Assert.Equal(1, (int)(await ScalarAsync("SELECT COUNT(*) FROM security.CredentialScopeAllowedHosts WHERE TenantId = @T AND ScopeName = @S AND Status = N'Active';", ("@T", tenant), ("@S", scope)))!);
        }
    }

    /// <summary>QA-A02 (d): two people add the same host and port to one scope at the same moment, 20 times: exactly one row is created and the other add is 409 HOST_EXISTS.</summary>
    [Fact]
    public async Task TwoIdenticalAdds_ExactlyOneRow()
    {
        var store = new SqlCredentialHostListStore(() => ConnectionString);
        for (var i = 0; i < Iterations; i++)
        {
            var service = ServiceOver(store, new NoAudit());
            var tenant = await NewTenantAsync();
            var scope = await NewScopeAsync();
            var one = new CredentialHostActor(tenant, await NewUserAsync());
            var two = new CredentialHostActor(tenant, await NewUserAsync());

            var outcomes = await RaceAsync(
                () => service.AddAsync(one, "HttpApi", scope, "api.example.com", null, CancellationToken.None),
                () => service.AddAsync(two, "HttpApi", scope, "api.example.com", null, CancellationToken.None));

            Assert.Equal(1, outcomes.Count(o => o is null));
            Assert.Equal("HOST_EXISTS", Assert.IsType<CredentialHostException>(outcomes.Single(o => o is not null)).Code);
            Assert.Equal(1, (int)(await ScalarAsync("SELECT COUNT(*) FROM security.CredentialScopeAllowedHosts WHERE TenantId = @T AND ScopeName = @S;", ("@T", tenant), ("@S", scope)))!);
        }
    }

    /// <summary>QA-A02 (d): an approval of entry X races an add of entry Y on the same scope, 20 times: both succeed, X is Active, Y is Pending (an add never becomes active by racing), and the scope has one binding.</summary>
    [Fact]
    public async Task AddRacingAnApproval_BothSucceed_AndTheNewEntryStaysPending()
    {
        var store = new SqlCredentialHostListStore(() => ConnectionString);
        for (var i = 0; i < Iterations; i++)
        {
            var service = ServiceOver(store, new NoAudit());
            var tenant = await NewTenantAsync();
            var scope = await NewScopeAsync();
            var adder = new CredentialHostActor(tenant, await NewUserAsync());
            var approver = new CredentialHostActor(tenant, await NewUserAsync());
            var x = await service.AddAsync(adder, "HttpApi", scope, "x.example.com", null, CancellationToken.None);
            CredentialHostEntryRecord? y = null;

            var outcomes = await RaceAsync(
                () => service.ApproveAsync(approver, x.EntryId, x.RowVersion, CancellationToken.None),
                async () => y = await service.AddAsync(approver, "HttpApi", scope, "y.example.com", null, CancellationToken.None));

            Assert.All(outcomes, o => Assert.Null(o));
            Assert.Equal("Active", (await store.FindEntryAsync(tenant, x.EntryId, CancellationToken.None))?.Status);
            Assert.Equal("Pending", (await store.FindEntryAsync(tenant, y!.EntryId, CancellationToken.None))?.Status);
            Assert.Equal(1, (int)(await ScalarAsync("SELECT COUNT(*) FROM security.CredentialScopeHostBindings WHERE TenantId = @T AND ScopeName = @S;", ("@T", tenant), ("@S", scope)))!);
        }
    }
}
