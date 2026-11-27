// File: QueryTestPurposeServiceTests.cs
// Service-level tests (fakes for the job reader, backend, store, host policy and audit trail; no database) of the QueryTest mapping and cap in ProbeCredentialBrokerService
// (build-project-connections part b, slice B2a; SE-B01(2), SE-B02, SE-B03(2)): the job kind selects the host-decision purpose through a switch with no default allow, a QueryTest job is
// accepted on an Active revision only, an unknown kind is the single ProbeNotAvailable denial, and query test leases have their own cap that the probe cap and the quota do not see.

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

/// <summary>Unit tests of the relational job kind mapping and the query test cap.</summary>
public sealed class QueryTestPurposeServiceTests
{
    /// <summary>Test double or helper: fake job reader.</summary>
    private sealed class FakeJobReader : IProbeRelationalJobReader
    {
        /// <summary>Gets the jobs.</summary>
        public Dictionary<Guid, ProbeRelationalJobSnapshot> Jobs { get; } = new();

        /// <inheritdoc/>
        public Task<ProbeRelationalJobSnapshot?> FindAsync(Guid jobId) => Task.FromResult(Jobs.TryGetValue(jobId, out var job) ? job : null);
    }

    /// <summary>Test double or helper: rig.</summary>
    private sealed record Rig(ProbeCredentialBrokerService Service, FakeJobReader Jobs, FakeHostPolicy Policy, FakeLeaseStore Store, FakeBrokerAuditTrail Trail, TenantId Tenant);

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
        var service = new ProbeCredentialBrokerService(new EmptyTestReader(), policy, new FakeSecretBackend(), store, quota, trail, options ?? new CredentialBrokerPolicyOptions(), TimeProvider.System, NullLogger<ProbeCredentialBrokerService>.Instance, jobs);
        return new Rig(service, jobs, policy, store, trail, tenant);
    }

    /// <summary>Test helper: add job.</summary>
    private static Guid AddJob(Rig rig, string kind, string revisionStatus = "Active")
    {
        var id = Guid.NewGuid();
        rig.Jobs.Jobs[id] = new ProbeRelationalJobSnapshot(id, rig.Tenant.Value, "Running", kind, revisionStatus, "Relational", "db-read", "db1.example.test", 1433, Guid.NewGuid());
        if (kind == "QueryTest")
        {
            rig.Store.QueryTestJobIds.Add(id);
        }

        return id;
    }

    /// <summary>Test double or helper: empty test reader.</summary>
    private sealed class EmptyTestReader : IProbeTestReader
    {
        /// <inheritdoc/>
        public Task<ProbeTestSnapshot?> FindAsync(Guid testId) => Task.FromResult<ProbeTestSnapshot?>(null);
    }

    /// <summary>Test helper: request.</summary>
    private static ProbeRequest Request(Rig rig, Guid jobId) => new(null, new BrokerCaller("agent-runner", rig.Tenant), jobId);

    /// <summary>SE-B02: the job kind maps to the host-decision purpose: Test to ConnectionTest, Introspection to Introspection, QueryTest (Active) to QueryTest, and the QueryTest grant audit entry carries purpose QueryTest.</summary>
    [Theory]
    [InlineData("Test", CredentialHostPurpose.ConnectionTest)]
    [InlineData("Introspection", CredentialHostPurpose.Introspection)]
    [InlineData("QueryTest", CredentialHostPurpose.QueryTest)]
    public async Task JobKind_MapsToPurpose(string kind, CredentialHostPurpose expected)
    {
        var rig = Build();
        var job = AddJob(rig, kind);

        await rig.Service.RequestProbeAsync(Request(rig, job));

        Assert.Equal(expected, Assert.Single(rig.Policy.Queries).Purpose);
        var granted = Assert.Single(rig.Trail.Entries, e => e.Entry.Kind == BrokerAuditKind.ProbeGranted).Entry;
        Assert.Equal(kind == "QueryTest" ? "QueryTest" : null, granted.Purpose);
    }

    /// <summary>SE-B01(2): a QueryTest job on a Draft revision is the single ProbeNotAvailable denial; the host policy is never asked, nothing is leased, and the denial is audited.</summary>
    [Fact]
    public async Task QueryTestJob_OnDraft_DeniedProbeNotAvailable_PolicyNeverAsked()
    {
        var rig = Build();
        var job = AddJob(rig, "QueryTest", "Draft");

        var denied = await Assert.ThrowsAsync<CredentialDeniedException>(() => rig.Service.RequestProbeAsync(Request(rig, job)));

        Assert.Equal(CredentialDenyReason.ProbeNotAvailable, denied.Reason);
        Assert.Empty(rig.Policy.Queries);
        Assert.Empty(rig.Store.Records);
        Assert.Contains(rig.Trail.Entries, e => e.Entry.Kind == BrokerAuditKind.ProbeDenied && e.Entry.ReasonCode == "ProbeNotAvailable");
    }

    /// <summary>SE-B02: an unknown job kind (no default allow) is the single ProbeNotAvailable denial, whatever the revision state.</summary>
    [Theory]
    [InlineData("Mystery", "Active")]
    [InlineData("", "Active")]
    [InlineData("querytest", "Active")]
    public async Task UnknownJobKind_DeniedProbeNotAvailable(string kind, string revisionStatus)
    {
        var rig = Build();
        var job = AddJob(rig, kind, revisionStatus);

        var denied = await Assert.ThrowsAsync<CredentialDeniedException>(() => rig.Service.RequestProbeAsync(Request(rig, job)));

        Assert.Equal(CredentialDenyReason.ProbeNotAvailable, denied.Reason);
        Assert.Empty(rig.Policy.Queries);
        Assert.Empty(rig.Store.Records);
    }

    /// <summary>SE-B03(2): the query test cap is its own: with cap 2 the third QueryTest lease is QueryTestCapExceeded (audited with purpose QueryTest), while the probe cap (1) and a quota of 1 do not see the query test leases, so a Test probe is still granted.</summary>
    [Fact]
    public async Task QueryTestCap_IsSeparate_FromProbeCapAndQuota()
    {
        var rig = Build(new CredentialBrokerPolicyOptions { QueryTestMaxPerTenantPerHour = 2, ProbeMaxPerTenantPerHour = 1 }, probeQuota: 1);
        await rig.Service.RequestProbeAsync(Request(rig, AddJob(rig, "QueryTest")));
        await rig.Service.RequestProbeAsync(Request(rig, AddJob(rig, "QueryTest")));

        var denied = await Assert.ThrowsAsync<CredentialDeniedException>(() => rig.Service.RequestProbeAsync(Request(rig, AddJob(rig, "QueryTest"))));
        await rig.Service.RequestProbeAsync(Request(rig, AddJob(rig, "Test")));

        Assert.Equal(CredentialDenyReason.QueryTestCapExceeded, denied.Reason);
        var deniedEntry = Assert.Single(rig.Trail.Entries, e => e.Entry.Kind == BrokerAuditKind.ProbeDenied).Entry;
        Assert.Equal(("QueryTestCapExceeded", "QueryTest"), (deniedEntry.ReasonCode, deniedEntry.Purpose));
        Assert.Equal(3, rig.Store.Records.Count);
    }
}
