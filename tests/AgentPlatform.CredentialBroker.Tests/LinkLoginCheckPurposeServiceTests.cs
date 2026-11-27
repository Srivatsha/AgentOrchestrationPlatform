// File: LinkLoginCheckPurposeServiceTests.cs
// Service-level tests (fakes for the job reader, backend, store, host policy and audit trail; no database) of the LinkLoginCheck job kind in ProbeCredentialBrokerService
// (build-project-connections-b, slice L2): the kind maps to purpose LinkLoginCheck through a switch with no default allow, the job is authorized explicitly from the rows the Broker read (Active pointer,
// link of THIS connection in the same tenant, Pending or Approved link revision, link not removed, a pair of the connection's target type), every other case is the single ProbeNotAvailable denial
// with no lease, the credential issued is the LINK REVISION's pair (the host policy is asked about the connection's own pair), and the own cap (default 100, configuration can only lower it) is counted
// neither in the probe cap nor in the run quota nor in the query test cap.

namespace AgentPlatform.CredentialBroker.Tests;

using AgentPlatform.CredentialBroker.Application.Interfaces;
using AgentPlatform.CredentialBroker.Application.Models;
using AgentPlatform.CredentialBroker.Application.Options;
using AgentPlatform.CredentialBroker.Application.Services;
using AgentPlatform.CredentialBroker.Domain.Enums;
using AgentPlatform.CredentialBroker.Domain.Exceptions;
using AgentPlatform.CredentialBroker.Domain.ValueObjects;
using AgentPlatform.CredentialBroker.Tests.Fakes;
using AgentPlatform.CredentialHosts.Domain;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

/// <summary>Unit tests of the LinkLoginCheck job kind mapping, authorization and cap.</summary>
public sealed class LinkLoginCheckPurposeServiceTests
{
    /// <summary>Test double or helper: fake job reader.</summary>
    private sealed class FakeJobReader : IProbeRelationalJobReader
    {
        /// <summary>Gets the jobs.</summary>
        public Dictionary<Guid, ProbeRelationalJobSnapshot> Jobs { get; } = new();

        /// <inheritdoc/>
        public Task<ProbeRelationalJobSnapshot?> FindAsync(Guid jobId) => Task.FromResult(Jobs.TryGetValue(jobId, out var job) ? job : null);
    }

    /// <summary>Test double or helper: empty test reader.</summary>
    private sealed class EmptyTestReader : IProbeTestReader
    {
        /// <inheritdoc/>
        public Task<ProbeTestSnapshot?> FindAsync(Guid testId) => Task.FromResult<ProbeTestSnapshot?>(null);
    }

    /// <summary>Test double or helper: rig.</summary>
    private sealed record Rig(ProbeCredentialBrokerService Service, FakeJobReader Jobs, FakeHostPolicy Policy, FakeLeaseStore Store, FakeBrokerAuditTrail Trail, FakeSecretBackend Backend, TenantId Tenant);

    /// <summary>Test helper: build.</summary>
    private static Rig Build(CredentialBrokerPolicyOptions? options = null, int probeQuota = 100)
    {
        var tenant = new TenantId(Guid.NewGuid());
        var jobs = new FakeJobReader();
        var policy = new FakeHostPolicy();
        var store = new FakeLeaseStore();
        var quota = new FakeTenantCredentialQuotaReader();
        quota.SetStatus(tenant, new TenantCredentialQuotaStatus(probeQuota, 0));
        var trail = new FakeBrokerAuditTrail();
        var backend = new FakeSecretBackend();
        var service = new ProbeCredentialBrokerService(new EmptyTestReader(), policy, backend, store, quota, trail, options ?? new CredentialBrokerPolicyOptions(), TimeProvider.System, NullLogger<ProbeCredentialBrokerService>.Instance, jobs);
        return new Rig(service, jobs, policy, store, trail, backend, tenant);
    }

    /// <summary>Test helper: add a link login check job; the defaults are an eligible one, each parameter breaks one rule.</summary>
    private static Guid AddJob(
        Rig rig, string kind = "LinkLoginCheck", string revisionStatus = "Active", bool activePointer = true, bool archived = false, string linkStatus = "Pending", bool removed = false,
        bool otherConnection = false, bool otherTenant = false, string? linkTarget = "Relational", string? linkScope = "link-login", bool withFacts = true)
    {
        var id = Guid.NewGuid();
        var connection = Guid.NewGuid();
        var facts = withFacts
            ? new LinkLoginCheckFacts(connection, activePointer, archived, Guid.NewGuid(), otherTenant ? Guid.NewGuid() : rig.Tenant.Value, otherConnection ? Guid.NewGuid() : connection, linkStatus, removed, linkTarget, linkScope, Guid.NewGuid())
            : null;
        rig.Jobs.Jobs[id] = new ProbeRelationalJobSnapshot(id, rig.Tenant.Value, "Running", kind, revisionStatus, "Relational", "db-read", "db1.example.test", 1433, Guid.NewGuid(), facts);
        if (kind == "LinkLoginCheck")
        {
            rig.Store.LinkLoginCheckJobIds.Add(id);
        }

        return id;
    }

    /// <summary>Test helper: a plain Test job (counts in the probe cap).</summary>
    private static Guid AddTestJob(Rig rig)
    {
        var id = Guid.NewGuid();
        rig.Jobs.Jobs[id] = new ProbeRelationalJobSnapshot(id, rig.Tenant.Value, "Running", "Test", "Active", "Relational", "db-read", "db1.example.test", 1433, Guid.NewGuid());
        return id;
    }

    /// <summary>Test helper: request.</summary>
    private static ProbeRequest Request(Rig rig, Guid jobId) => new(null, new BrokerCaller("agent-runner", rig.Tenant), jobId);

    /// <summary>The mapping: a LinkLoginCheck job on an Active revision asks the host policy with purpose LinkLoginCheck about the connection's OWN pair (not the link's), and the grant row says purpose LinkLoginCheck.</summary>
    [Fact]
    public async Task LinkLoginCheck_MapsToPurpose_AndHostPolicyIsAskedAboutConnectionsOwnPair()
    {
        var rig = Build();
        var job = AddJob(rig);

        await rig.Service.RequestProbeAsync(Request(rig, job));

        var query = Assert.Single(rig.Policy.Queries);
        Assert.Equal(CredentialHostPurpose.LinkLoginCheck, query.Purpose);
        Assert.Equal(("Relational", "db-read"), (query.TargetType, query.ScopeName));
        Assert.Equal(CredentialRevisionState.Active, query.RevisionState);
        Assert.False(CredentialHostRules.IsProbePurpose(CredentialHostPurpose.LinkLoginCheck));
        var granted = Assert.Single(rig.Trail.Entries, e => e.Entry.Kind == BrokerAuditKind.ProbeGranted).Entry;
        Assert.Equal("LinkLoginCheck", granted.Purpose);
        Assert.NotNull(granted.LinkId);
        Assert.NotNull(granted.LinkRevisionId);
    }

    /// <summary>The credential issued is the LINK REVISION's pair, for both a Pending and an Approved link revision; the backend never saw the connection's pair.</summary>
    [Theory]
    [InlineData("Pending")]
    [InlineData("Approved")]
    public async Task LinkLoginCheck_IssuesTheLinkRevisionsPair(string linkStatus)
    {
        var rig = Build();
        var job = AddJob(rig, linkStatus: linkStatus, linkScope: "link-login");

        var lease = await rig.Service.RequestProbeAsync(Request(rig, job));

        var issued = Assert.Single(rig.Backend.Issued);
        Assert.Equal(("Relational", "link-login"), (issued.Scope.TargetType, issued.Scope.ScopeName));
        Assert.Equal(("db1.example.test", 1433), (lease.ApprovedHost, lease.ApprovedPort));
        var record = Assert.Single(rig.Store.Records);
        Assert.Equal(("Relational", "link-login"), (record.Scope.TargetType, record.Scope.ScopeName));
    }

    /// <summary>Every refusal is the single ProbeNotAvailable denial: no host policy question, no backend call, no lease record, an audited denial.</summary>
    [Theory]
    [InlineData("Draft", true, false, "Pending", false, false, false, "Relational", "link-login", true)]      // connection revision is a Draft
    [InlineData("Active", false, false, "Pending", false, false, false, "Relational", "link-login", true)]     // not the Active pointer (a Superseded revision that still says Active is impossible; the pointer is the authority)
    [InlineData("Active", true, true, "Pending", false, false, false, "Relational", "link-login", true)]      // connection archived
    [InlineData("Active", true, false, "Rejected", false, false, false, "Relational", "link-login", true)]
    [InlineData("Active", true, false, "Withdrawn", false, false, false, "Relational", "link-login", true)]
    [InlineData("Active", true, false, "Superseded", false, false, false, "Relational", "link-login", true)]
    [InlineData("Active", true, false, "Pending", true, false, false, "Relational", "link-login", true)]       // link removed
    [InlineData("Active", true, false, "Pending", false, true, false, "Relational", "link-login", true)]       // link of another connection
    [InlineData("Active", true, false, "Pending", false, false, true, "Relational", "link-login", true)]       // link revision of another tenant
    [InlineData("Active", true, false, "Pending", false, false, false, null, null, true)]                      // link revision without a pair
    [InlineData("Active", true, false, "Pending", false, false, false, "Browser", "link-login", true)]         // pair of another target type
    [InlineData("Active", true, false, "Pending", false, false, false, "Relational", "-bad-", true)]           // malformed scope name
    [InlineData("Active", true, false, "Pending", false, false, false, "Relational", "link-login", false)]     // job carries no link facts at all
    public async Task LinkLoginCheck_EachRefusal_IsProbeNotAvailable_NoLease(
        string revisionStatus, bool activePointer, bool archived, string linkStatus, bool removed, bool otherConnection, bool otherTenant, string? target, string? scope, bool withFacts)
    {
        var rig = Build();
        var job = AddJob(rig, revisionStatus: revisionStatus, activePointer: activePointer, archived: archived, linkStatus: linkStatus, removed: removed, otherConnection: otherConnection, otherTenant: otherTenant, linkTarget: target, linkScope: scope, withFacts: withFacts);

        var denied = await Assert.ThrowsAsync<CredentialDeniedException>(() => rig.Service.RequestProbeAsync(Request(rig, job)));

        Assert.Equal(CredentialDenyReason.ProbeNotAvailable, denied.Reason);
        Assert.Empty(rig.Policy.Queries);
        Assert.Equal(0, rig.Backend.IssueCallCount);
        Assert.Empty(rig.Store.Records);
        Assert.Contains(rig.Trail.Entries, e => e.Entry.Kind == BrokerAuditKind.ProbeDenied && e.Entry.ReasonCode == "ProbeNotAvailable");
    }

    /// <summary>The job kind switch has no default allow: a differently spelled kind is the same denial.</summary>
    [Theory]
    [InlineData("linklogincheck")]
    [InlineData("LinkLoginCheck ")]
    public async Task UnknownSpelling_DeniedProbeNotAvailable(string kind)
    {
        var rig = Build();
        var job = AddJob(rig, kind: kind);

        var denied = await Assert.ThrowsAsync<CredentialDeniedException>(() => rig.Service.RequestProbeAsync(Request(rig, job)));

        Assert.Equal(CredentialDenyReason.ProbeNotAvailable, denied.Reason);
        Assert.Empty(rig.Store.Records);
    }

    /// <summary>The own cap: with cap 2 the third lease is LinkLoginCheckCapExceeded (audited with purpose LinkLoginCheck), while a probe cap of 1, a quota of 1 and the query test cap do not see the link checks (a Test probe is still granted).</summary>
    [Fact]
    public async Task LinkLoginCheckCap_IsSeparate_FromProbeCapQuotaAndQueryTestCap()
    {
        var rig = Build(new CredentialBrokerPolicyOptions { LinkLoginCheckMaxPerTenantPerHour = 2, ProbeMaxPerTenantPerHour = 1, QueryTestMaxPerTenantPerHour = 1 }, probeQuota: 1);
        await rig.Service.RequestProbeAsync(Request(rig, AddJob(rig)));
        await rig.Service.RequestProbeAsync(Request(rig, AddJob(rig)));

        var denied = await Assert.ThrowsAsync<CredentialDeniedException>(() => rig.Service.RequestProbeAsync(Request(rig, AddJob(rig))));
        await rig.Service.RequestProbeAsync(Request(rig, AddTestJob(rig)));

        Assert.Equal(CredentialDenyReason.LinkLoginCheckCapExceeded, denied.Reason);
        var deniedEntry = Assert.Single(rig.Trail.Entries, e => e.Entry.Kind == BrokerAuditKind.ProbeDenied).Entry;
        Assert.Equal(("LinkLoginCheckCapExceeded", "LinkLoginCheck"), (deniedEntry.ReasonCode, deniedEntry.Purpose));
        Assert.Equal(3, rig.Store.Records.Count);
        Assert.Equal(2, rig.Backend.Issued.Count(l => l.Scope.ScopeName == "link-login"));
    }

    /// <summary>The default cap is 100 and configuration can only lower it (a larger value is clamped to 100, a negative one to 0).</summary>
    [Fact]
    public void LinkLoginCheckCap_DefaultIs100_ConfigurationCanOnlyLowerIt()
    {
        Assert.Equal(100, new CredentialBrokerPolicyOptions().EffectiveLinkLoginCheckCap());
        Assert.Equal(100, new CredentialBrokerPolicyOptions { LinkLoginCheckMaxPerTenantPerHour = 5000 }.EffectiveLinkLoginCheckCap());
        Assert.Equal(7, new CredentialBrokerPolicyOptions { LinkLoginCheckMaxPerTenantPerHour = 7 }.EffectiveLinkLoginCheckCap());
        Assert.Equal(0, new CredentialBrokerPolicyOptions { LinkLoginCheckMaxPerTenantPerHour = -3 }.EffectiveLinkLoginCheckCap());
    }

    /// <summary>A vault that has no entry for the link's pair is the LoginNotInVault denial (audited), not a generic failure.</summary>
    [Fact]
    public async Task LinkLogin_NotInVault_IsLoginNotInVaultDenial()
    {
        var rig = Build();
        rig.Backend.IssueFailure = new LoginNotInVaultException();

        var denied = await Assert.ThrowsAsync<CredentialDeniedException>(() => rig.Service.RequestProbeAsync(Request(rig, AddJob(rig))));

        Assert.Equal(CredentialDenyReason.LoginNotInVault, denied.Reason);
        Assert.Empty(rig.Store.Records);
    }
}
