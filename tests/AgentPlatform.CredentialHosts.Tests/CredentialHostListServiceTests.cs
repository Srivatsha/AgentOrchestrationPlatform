// File: CredentialHostListServiceTests.cs
// The real CredentialHostListService over the real SqlCredentialHostListStore and SqlCredentialHostListReader on the test database (the [DB] part of controls W6 and W7 at
// service level; the HTTP-level tests of the same controls live in the WebApiGateway suite). Only the audit writer and the platform network list are test doubles, and the
// real ConfigurationCredentialHostPlatformList has its own tests below. Proves: a Pending entry has no effect, a different person approves, the adder cannot, a stale token is
// refused, removal is immediate and the scope stays bound, audit is written BEFORE the change and a failed audit write applies nothing, the platform list is enforced on
// add and on approve, the 50 limit and duplicates, a foreign tenant's entry is the same not-found, and expired Pending entries are removed and audited.

using AgentPlatform.CredentialHosts.Application;
using AgentPlatform.CredentialHosts.Domain;
using AgentPlatform.CredentialHosts.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using static AgentPlatform.CredentialHosts.Tests.DbFixture;

namespace AgentPlatform.CredentialHosts.Tests;

/// <summary>Service-level tests over real SQL.</summary>
public sealed class CredentialHostListServiceTests
{
    private sealed class RecordingAudit : ICredentialHostAudit
    {
        public List<(CredentialHostAuditEvent Event, bool Required, bool EntryExistedWhenWritten)> Events { get; } = new();

        public Func<Guid, Task<bool>>? EntryExists { get; set; }

        public bool Fail { get; set; }

        public async Task RecordAsync(CredentialHostAuditEvent auditEvent, bool required, CancellationToken cancellationToken)
        {
            var existed = auditEvent.EntryId is { } id && EntryExists is not null && await EntryExists(id);
            Events.Add((auditEvent, required, existed));
            if (Fail)
            {
                throw new InvalidOperationException("audit store down");
            }
        }
    }

    private sealed class AllowAllList : ICredentialHostPlatformList
    {
        public Func<CredentialHostPattern, bool> Rule { get; set; } = _ => true;

        public bool Allows(string targetType, CredentialHostPattern pattern) => Rule(pattern);
    }

    private static (CredentialHostListService Service, RecordingAudit Audit, AllowAllList Platform, SqlCredentialHostListStore Store, SqlCredentialHostListReader Reader, FakeClock Clock) Build()
    {
        var store = new SqlCredentialHostListStore(() => ConnectionString);
        var reader = new SqlCredentialHostListReader(() => ConnectionString, NullLogger<SqlCredentialHostListReader>.Instance);
        var audit = new RecordingAudit();
        var platform = new AllowAllList();
        var clock = new FakeClock();
        audit.EntryExists = async id => await ScalarAsync("SELECT COUNT(*) FROM security.CredentialScopeAllowedHosts WHERE EntryId = @E;", ("@E", id)) is int n && n > 0;
        return (new CredentialHostListService(store, platform, audit, clock, NullLogger<CredentialHostListService>.Instance), audit, platform, store, reader, clock);
    }

    private sealed class FakeClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    /// <summary>W6: an added host is Pending and changes no decision; a second person approves it; then it is Active, bound, and listed hosts are allowed while others are not.</summary>
    [Fact]
    public async Task Add_IsPending_SecondPersonApproves_ScopeBecomesBound()
    {
        var (service, audit, _, _, reader, _) = Build();
        var tenant = await NewTenantAsync();
        var scope = await NewScopeAsync();
        var adder = new CredentialHostActor(tenant, await NewUserAsync());
        var approver = new CredentialHostActor(tenant, await NewUserAsync());

        var pending = await service.AddAsync(adder, "HttpApi", scope, "API.Example.com", null, CancellationToken.None);
        Assert.Equal("Pending", pending.Status);
        Assert.Equal("api.example.com", pending.Pattern.Name);
        Assert.Equal(443, pending.Pattern.Port);
        Assert.Null(await reader.ReadAsync(tenant, "HttpApi", scope, CancellationToken.None)); // still unbound: a Pending entry has no effect

        var active = await service.ApproveAsync(approver, pending.EntryId, pending.RowVersion, CancellationToken.None);
        Assert.Equal("Active", active.Status);
        Assert.Equal(approver.UserId, active.ApprovedBy);
        var list = await reader.ReadAsync(tenant, "HttpApi", scope, CancellationToken.None);
        Assert.NotNull(list);
        Assert.Single(list!.Entries);
        Assert.Equal(pending.EntryId, list.Entries[0].EntryId);

        Assert.Equal(new[] { CredentialHostAuditAction.Added, CredentialHostAuditAction.Approved }, audit.Events.Select(e => e.Event.Action).ToArray());
        Assert.All(audit.Events, e => Assert.Equal(CredentialHostAuditOutcome.Granted, e.Event.Outcome));
    }

    /// <summary>W6: the adder cannot approve their own entry (MAKER_CHECKER, audited Denied); a stale or missing If-Match is refused; a malformed one is a validation error.</summary>
    [Fact]
    public async Task Adder_CannotApprove_AndIfMatchRules()
    {
        var (service, audit, _, _, _, _) = Build();
        var tenant = await NewTenantAsync();
        var scope = await NewScopeAsync();
        var adder = new CredentialHostActor(tenant, await NewUserAsync());
        var other = new CredentialHostActor(tenant, await NewUserAsync());
        var pending = await service.AddAsync(adder, "HttpApi", scope, "api.example.com", null, CancellationToken.None);

        var self = await Assert.ThrowsAsync<CredentialHostException>(() => service.ApproveAsync(adder, pending.EntryId, pending.RowVersion, CancellationToken.None));
        Assert.Equal(CredentialHostErrorKind.MakerChecker, self.Kind);
        Assert.Equal("MAKER_CHECKER", self.Code);
        Assert.Contains(audit.Events, e => e.Event.Outcome == CredentialHostAuditOutcome.Denied && e.Event.ReasonCode == "MAKER_CHECKER" && e.Event.Action == CredentialHostAuditAction.Approved);

        var missing = await Assert.ThrowsAsync<CredentialHostException>(() => service.ApproveAsync(other, pending.EntryId, null, CancellationToken.None));
        Assert.Equal(CredentialHostErrorKind.PreconditionRequired, missing.Kind);
        var malformed = await Assert.ThrowsAsync<CredentialHostException>(() => service.ApproveAsync(other, pending.EntryId, "not-hex", CancellationToken.None));
        Assert.Equal(CredentialHostErrorKind.Validation, malformed.Kind);
        var stale = await Assert.ThrowsAsync<CredentialHostException>(() => service.ApproveAsync(other, pending.EntryId, "0000000000000000", CancellationToken.None));
        Assert.Equal(CredentialHostErrorKind.Conflict, stale.Kind);
        Assert.Equal("STALE", stale.Code);
        Assert.Contains(audit.Events, e => e.Event.ReasonCode == "STALE");
    }

    /// <summary>W6: removal is immediate by one person, the binding stays, and the bound scope with no entries refuses every host.</summary>
    [Fact]
    public async Task Remove_IsImmediate_ScopeStaysBound()
    {
        var (service, _, _, _, reader, _) = Build();
        var tenant = await NewTenantAsync();
        var scope = await NewScopeAsync();
        var adder = new CredentialHostActor(tenant, await NewUserAsync());
        var approver = new CredentialHostActor(tenant, await NewUserAsync());
        var pending = await service.AddAsync(adder, "HttpApi", scope, "api.example.com", null, CancellationToken.None);
        var active = await service.ApproveAsync(approver, pending.EntryId, pending.RowVersion, CancellationToken.None);

        await service.RemoveAsync(adder, active.EntryId, active.RowVersion, CancellationToken.None);

        var list = await reader.ReadAsync(tenant, "HttpApi", scope, CancellationToken.None);
        Assert.NotNull(list); // still bound
        Assert.Empty(list!.Entries);
        var policy = new CredentialHostPolicy(reader, NullLogger<CredentialHostPolicy>.Instance);
        var decision = await policy.EvaluateAsync(new CredentialHostQuery(tenant, "HttpApi", scope, CredentialHostNormalizer.FromUrl(new Uri("https://api.example.com/")).Value!, CredentialRevisionState.Active, CredentialHostPurpose.RunCall), CancellationToken.None);
        Assert.Equal(CredentialHostRefusal.HostNotListed, decision.Refusal);
    }

    /// <summary>W6: a foreign tenant's entry is the same not-found for approve and remove, and the foreign tenant's list does not show it.</summary>
    [Fact]
    public async Task ForeignTenantEntry_IsNotFound()
    {
        var (service, _, _, _, _, _) = Build();
        var tenant = await NewTenantAsync();
        var foreign = await NewTenantAsync();
        var scope = await NewScopeAsync();
        var adder = new CredentialHostActor(tenant, await NewUserAsync());
        var pending = await service.AddAsync(adder, "HttpApi", scope, "api.example.com", null, CancellationToken.None);
        var intruder = new CredentialHostActor(foreign, await NewUserAsync());

        var approve = await Assert.ThrowsAsync<CredentialHostException>(() => service.ApproveAsync(intruder, pending.EntryId, pending.RowVersion, CancellationToken.None));
        var remove = await Assert.ThrowsAsync<CredentialHostException>(() => service.RemoveAsync(intruder, pending.EntryId, pending.RowVersion, CancellationToken.None));
        Assert.Equal(CredentialHostErrorKind.NotFound, approve.Kind);
        Assert.Equal(CredentialHostErrorKind.NotFound, remove.Kind);
        Assert.Equal(approve.Message, remove.Message);

        var foreignView = (await service.ListAsync(intruder, "HttpApi", CancellationToken.None)).Single(s => s.ScopeName == scope);
        Assert.Empty(foreignView.Entries);
    }

    /// <summary>W6: an entry outside the platform network list is refused on add and again on approve (the list may have shrunk meanwhile); an unknown scope is a not-found.</summary>
    [Fact]
    public async Task PlatformList_IsEnforcedOnAddAndApprove_UnknownScopeIsNotFound()
    {
        var (service, audit, platform, _, _, _) = Build();
        var tenant = await NewTenantAsync();
        var scope = await NewScopeAsync();
        var adder = new CredentialHostActor(tenant, await NewUserAsync());
        var approver = new CredentialHostActor(tenant, await NewUserAsync());

        platform.Rule = p => p.Name == "ok.example.com";
        var refused = await Assert.ThrowsAsync<CredentialHostException>(() => service.AddAsync(adder, "HttpApi", scope, "evil.example.net", null, CancellationToken.None));
        Assert.Equal("HOST_NOT_ON_PLATFORM_LIST", refused.Code);
        Assert.Contains(audit.Events, e => e.Event.Outcome == CredentialHostAuditOutcome.Denied && e.Event.ReasonCode == "HOST_NOT_ON_PLATFORM_LIST");

        var pending = await service.AddAsync(adder, "HttpApi", scope, "ok.example.com", null, CancellationToken.None);
        platform.Rule = _ => false;
        var approve = await Assert.ThrowsAsync<CredentialHostException>(() => service.ApproveAsync(approver, pending.EntryId, pending.RowVersion, CancellationToken.None));
        Assert.Equal("HOST_NOT_ON_PLATFORM_LIST", approve.Code);

        platform.Rule = _ => true;
        var unknown = await Assert.ThrowsAsync<CredentialHostException>(() => service.AddAsync(adder, "HttpApi", "no-such-scope", "ok.example.com", null, CancellationToken.None));
        Assert.Equal(CredentialHostErrorKind.NotFound, unknown.Kind);
        var invalid = await Assert.ThrowsAsync<CredentialHostException>(() => service.AddAsync(adder, "HttpApi", scope, "127.1", null, CancellationToken.None));
        Assert.Equal("HOST_INVALID", invalid.Code);
    }

    /// <summary>W7: the Granted audit record is written BEFORE the change and is required; if it cannot be written nothing is applied.</summary>
    [Fact]
    public async Task AuditComesFirst_AndAFailedAuditWriteAppliesNothing()
    {
        var (service, audit, _, _, _, _) = Build();
        var tenant = await NewTenantAsync();
        var scope = await NewScopeAsync();
        var adder = new CredentialHostActor(tenant, await NewUserAsync());

        var pending = await service.AddAsync(adder, "HttpApi", scope, "api.example.com", null, CancellationToken.None);
        var granted = audit.Events.Single(e => e.Event.Outcome == CredentialHostAuditOutcome.Granted);
        Assert.True(granted.Required);
        Assert.False(granted.EntryExistedWhenWritten); // the record was written before the row existed

        audit.Fail = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.AddAsync(adder, "HttpApi", scope, "second.example.com", null, CancellationToken.None));
        var count = (int)(await ScalarAsync("SELECT COUNT(*) FROM security.CredentialScopeAllowedHosts WHERE TenantId = @T AND ScopeName = @S;", ("@T", tenant), ("@S", scope)))!;
        Assert.Equal(1, count);

        var approver = new CredentialHostActor(tenant, await NewUserAsync());
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ApproveAsync(approver, pending.EntryId, pending.RowVersion, CancellationToken.None));
        Assert.Equal("Pending", (string)(await ScalarAsync("SELECT Status FROM security.CredentialScopeAllowedHosts WHERE EntryId = @E;", ("@E", pending.EntryId)))!);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.RemoveAsync(approver, pending.EntryId, pending.RowVersion, CancellationToken.None));
        Assert.Equal(1, (int)(await ScalarAsync("SELECT COUNT(*) FROM security.CredentialScopeAllowedHosts WHERE EntryId = @E;", ("@E", pending.EntryId)))!);
    }

    /// <summary>The same host and port twice is HOST_EXISTS; the 51st entry of a scope is HOST_LIMIT_REACHED.</summary>
    [Fact]
    public async Task DuplicateAndLimit()
    {
        var (service, _, _, _, _, _) = Build();
        var tenant = await NewTenantAsync();
        var scope = await NewScopeAsync();
        var adder = new CredentialHostActor(tenant, await NewUserAsync());
        await service.AddAsync(adder, "HttpApi", scope, "api.example.com", null, CancellationToken.None);
        var duplicate = await Assert.ThrowsAsync<CredentialHostException>(() => service.AddAsync(adder, "HttpApi", scope, "API.example.com:443", null, CancellationToken.None));
        Assert.Equal("HOST_EXISTS", duplicate.Code);
        // the same host on another port is a different entry
        await service.AddAsync(adder, "HttpApi", scope, "api.example.com:8443", null, CancellationToken.None);

        for (var i = 0; i < 48; i++)
        {
            await service.AddAsync(adder, "HttpApi", scope, $"h{i}.example.com", null, CancellationToken.None);
        }

        var over = await Assert.ThrowsAsync<CredentialHostException>(() => service.AddAsync(adder, "HttpApi", scope, "one-too-many.example.com", null, CancellationToken.None));
        Assert.Equal("HOST_LIMIT_REACHED", over.Code);
    }

    /// <summary>The list shows catalog scopes with the tenant's binding state, sorts unbound scopes that Active connections use first, and carries the warning text for an unbound scope.</summary>
    [Fact]
    public async Task List_ShowsBindingStateAndWarning()
    {
        var (service, _, _, _, _, _) = Build();
        var tenant = await NewTenantAsync();
        var bound = await NewScopeAsync();
        var unbound = await NewScopeAsync();
        var adder = new CredentialHostActor(tenant, await NewUserAsync());
        var approver = new CredentialHostActor(tenant, await NewUserAsync());
        var pending = await service.AddAsync(adder, "HttpApi", bound, "api.example.com", null, CancellationToken.None);
        await service.ApproveAsync(approver, pending.EntryId, pending.RowVersion, CancellationToken.None);

        var views = await service.ListAsync(adder, "HttpApi", CancellationToken.None);

        var boundView = views.Single(v => v.ScopeName == bound);
        var unboundView = views.Single(v => v.ScopeName == unbound);
        Assert.True(boundView.IsBound);
        Assert.Null(boundView.Warning);
        Assert.False(unboundView.IsBound);
        Assert.Contains("No allowed hosts are set for credential " + unbound, unboundView.Warning);
        Assert.Contains("Draft tests run without it", unboundView.Warning);
        Assert.True(views.ToList().IndexOf(unboundView) < views.ToList().IndexOf(boundView)); // unbound sorts before bound
    }

    /// <summary>Pending entries older than seven days are removed on read and audited as removed with reason EXPIRED (audit first).</summary>
    [Fact]
    public async Task ExpiredPending_IsRemovedAndAudited()
    {
        var (service, audit, _, _, _, clock) = Build();
        var tenant = await NewTenantAsync();
        var scope = await NewScopeAsync();
        var adder = new CredentialHostActor(tenant, await NewUserAsync());
        var pending = await service.AddAsync(adder, "HttpApi", scope, "api.example.com", null, CancellationToken.None);
        audit.Events.Clear();

        clock.Now = DateTimeOffset.UtcNow.AddDays(8);
        await service.ListAsync(adder, "HttpApi", CancellationToken.None);

        Assert.Equal(0, (int)(await ScalarAsync("SELECT COUNT(*) FROM security.CredentialScopeAllowedHosts WHERE EntryId = @E;", ("@E", pending.EntryId)))!);
        var removed = audit.Events.Single(e => e.Event.Action == CredentialHostAuditAction.Removed);
        Assert.Equal("EXPIRED", removed.Event.ReasonCode);
        Assert.True(removed.EntryExistedWhenWritten);
    }

    /// <summary>The real platform list: HttpApi entries need AgentToolkit:AllowedHosts (and a leading-dot entry for a wildcard) and an allowed port; Relational entries need RelationalEngine:AllowedServers (name or CIDR) and never a platform endpoint.</summary>
    [Fact]
    public void ConfigurationPlatformList_FollowsTheNetworkConfiguration()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["AgentToolkit:AllowedHosts:0"] = "api.example.com",
            ["AgentToolkit:AllowedHosts:1"] = ".corp.example.net",
            ["Connectors:AllowedPorts:0"] = "443",
            ["Connectors:AllowedPorts:1"] = "8443",
            ["RelationalEngine:AllowedServers:0"] = "sql1.corp.example.net",
            ["RelationalEngine:AllowedServers:1"] = "10.20.0.0/16",
            ["RelationalEngine:PlatformEndpoints:0"] = "sql1.corp.example.net:14330",
        }).Build();
        var list = new ConfigurationCredentialHostPlatformList(config);
        CredentialHostPattern Http(string text, int? port = null) => CredentialHostNormalizer.FromEntry(text, port, "HttpApi").Value!;
        CredentialHostPattern Rel(string text, int? port = null) => CredentialHostNormalizer.FromEntry(text, port, "Relational").Value!;

        Assert.True(list.Allows("HttpApi", Http("api.example.com")));
        Assert.True(list.Allows("HttpApi", Http("api.example.com:8443")));
        Assert.False(list.Allows("HttpApi", Http("api.example.com:9999")));
        Assert.True(list.Allows("HttpApi", Http("x.corp.example.net")));
        Assert.True(list.Allows("HttpApi", Http("*.corp.example.net")));
        Assert.False(list.Allows("HttpApi", Http("*.example.com")));
        Assert.False(list.Allows("HttpApi", Http("evil.example.org")));
        Assert.True(list.Allows("Relational", Rel("sql1.corp.example.net")));
        Assert.True(list.Allows("Relational", Rel("10.20.5.6")));
        Assert.False(list.Allows("Relational", Rel("10.21.5.6")));
        Assert.False(list.Allows("Relational", Rel("sql1.corp.example.net", 14330))); // port not allowed (and a platform endpoint)
        Assert.False(list.Allows("Mainframe", Http("api.example.com")));
    }
}
