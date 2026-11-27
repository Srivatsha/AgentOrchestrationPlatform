// File: MailboxCredentialSourceTests.cs
// Unit proofs of the Runner's mailbox credential source (build-email-intake; threat model controls EI-C02, EI-C06, EI-C13, EI-C14), with the Broker client, the host
// policy and the audit replaced by recording stand-ins (the real Broker route is proved by BrokerIntakeLeaseTests; the real cycle by the EmailIntake [IMAP] tests):
//   * EI-C02: the lease secret must be exactly { username, password } (IMAP) or { tenantId, clientId, clientSecret } (Graph); an extra, missing or empty field, a "value"
//     field or a connection string is SECRET_SHAPE_INVALID with the lease revoked at once;
//   * EI-C06: a server the scope does not list gets NO lease (the Runner decides before asking);
//   * EI-C14: the delivery audit is written before the credential is returned; a failed required write revokes the lease and returns nothing;
//   * EI-C13: disposing the returned lease revokes it, once; the Broker call runs in the tenant's ServiceCallScope;
//   * build-project-connections D4, SE-P12: a lease that issued the PROJECT LINK's login (a scope name other than the connection's own) is accepted, and its delivery audit records the ISSUED scope name,
//     the link and its revision; a Broker denial carrying PROJECT_NOT_LINKED (or LINK_LOGIN_INVALID, OPERATION_NOT_ALLOWED) is refused as PROJECT_NOT_LINKED so the cycle pauses the intake.

using AgentPlatform.AgentRunner.Infrastructure.ExternalServices;
using AgentPlatform.AgentRuntime.Application.Interfaces;
using AgentPlatform.AgentRuntime.Application.Models;
using AgentPlatform.AgentRuntime.Domain.Exceptions;
using AgentPlatform.CredentialHosts.Domain;
using AgentPlatform.EmailIntake.Application;
using AgentPlatform.EmailIntake.Domain;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace AgentPlatform.AgentRunner.Tests.Infrastructure;

/// <summary>EI-C02, EI-C06, EI-C13, EI-C14.</summary>
public sealed class MailboxCredentialSourceTests
{
    private const string Marker = "Mbx-MARKER-81c2-never-logged";

    private static readonly Guid Tenant = Guid.NewGuid();

    /// <summary>EI-C02: wrong shapes are refused and revoked.</summary>
    /// <param name="shape">A shape name.</param>
    [Theory]
    [InlineData("extra")]
    [InlineData("missing")]
    [InlineData("empty")]
    [InlineData("value")]
    [InlineData("connectionString")]
    public async Task SecretShape_Refusals(string shape)
    {
        var broker = new FakeBroker
        {
            Secret = shape switch
            {
                "extra" => new() { ["username"] = "ap", ["password"] = Marker, ["host"] = "x" },
                "missing" => new() { ["username"] = "ap" },
                "empty" => new() { ["username"] = "ap", ["password"] = string.Empty },
                "value" => new() { ["value"] = Marker },
                _ => new() { ["connectionString"] = "imaps://ap:" + Marker + "@imap.example.test" },
            },
        };
        var audit = new Audit();
        var result = await Source(broker, new FakeHosts(), audit).AcquireAsync(Request(), CancellationToken.None);
        Assert.Null(result.Lease);
        Assert.Equal(MailboxErrorCodes.SecretShapeInvalid, result.RefusalCode);
        Assert.Single(broker.Revoked);
        Assert.Contains(audit.Records, r => r.ReasonCode == "SecretShapeInvalid");
        Assert.DoesNotContain(audit.Records.SelectMany(r => r.Attributes.Values).OfType<string>(), v => v.Contains(Marker, StringComparison.Ordinal));
    }

    /// <summary>EI-C02: the Graph shape is exactly tenantId, clientId and clientSecret.</summary>
    [Fact]
    public async Task GraphShape_Exact()
    {
        var broker = new FakeBroker { Secret = new() { ["tenantId"] = "t", ["clientId"] = "c", ["clientSecret"] = Marker }, ApprovedServer = "graph.microsoft.com", ApprovedPort = 443 };
        var result = await Source(broker, new FakeHosts(), new Audit()).AcquireAsync(Request(MailboxProtocols.Graph), CancellationToken.None);
        Assert.NotNull(result.Lease);
        broker.Secret = new() { ["username"] = "ap", ["password"] = Marker };
        Assert.Equal(MailboxErrorCodes.SecretShapeInvalid, (await Source(broker, new FakeHosts(), new Audit()).AcquireAsync(Request(MailboxProtocols.Graph), CancellationToken.None)).RefusalCode);
    }

    /// <summary>EI-C06 (binding rule): a server that is not the approved connection's destination: no lease is requested at all, and the refusal is audited (DestinationMismatch).</summary>
    [Fact]
    public async Task MailboxHostBindingTests_NotTheApprovedDestination_NoLeaseNoConnect()
    {
        var broker = new FakeBroker();
        var hosts = new FakeHosts { Decision = CredentialHostDecision.Refuse(CredentialHostRefusal.DestinationMismatch) };
        var audit = new Audit();
        var result = await Source(broker, hosts, audit).AcquireAsync(Request(), CancellationToken.None);
        Assert.Null(result.Lease);
        Assert.Empty(broker.ProbeRequests);
        var query = Assert.Single(hosts.Queries);
        Assert.Equal(CredentialHostPurpose.MailboxIntake, query.Purpose);
        Assert.Equal("Mailbox", query.TargetType);
        Assert.Contains(audit.Records, r => r.EventType == IntakeAuditEvents.CredentialDelivered && r.ReasonCode == "DestinationMismatch");
    }

    /// <summary>EI-C14: a failed required delivery audit returns nothing and revokes the lease.</summary>
    [Fact]
    public async Task AuditWriteFails_NothingSentAndRevoked()
    {
        var broker = new FakeBroker();
        var result = await Source(broker, new FakeHosts(), new Audit { FailRequired = true }).AcquireAsync(Request(), CancellationToken.None);
        Assert.Null(result.Lease);
        Assert.Equal("AUDIT_FAILED", result.RefusalCode);
        Assert.Single(broker.Revoked);
    }

    /// <summary>EI-C13, EI-C14: delivered with the audit first; disposing revokes once; the Broker saw the tenant scope; a denial is LEASE_UNAVAILABLE.</summary>
    [Fact]
    public async Task Delivered_AuditedFirst_RevokedOnDispose()
    {
        var broker = new FakeBroker();
        var audit = new Audit();
        var request = Request();
        var result = await Source(broker, new FakeHosts(), audit).AcquireAsync(request, CancellationToken.None);
        Assert.NotNull(result.Lease);
        Assert.Contains(audit.Records, r => r.EventType == IntakeAuditEvents.CredentialDelivered && r.Outcome == IntakeAuditEvents.Granted);
        Assert.Equal(Marker, result.Lease!.Credential.Get("password"));
        Assert.Equal(request.CycleId, Assert.Single(broker.ProbeRequests));
        Assert.Equal(Tenant, Assert.Single(broker.TenantsSeen));
        await result.Lease.DisposeAsync();
        await result.Lease.DisposeAsync();
        Assert.Single(broker.Revoked);
        Assert.Null(result.Lease.Credential.Get("password"));
        broker.Deny = true;
        Assert.Equal("LEASE_UNAVAILABLE", (await Source(broker, new FakeHosts(), audit).AcquireAsync(Request(), CancellationToken.None)).RefusalCode);
    }

    /// <summary>D4: a Broker denial carrying a project link code is refused as PROJECT_NOT_LINKED (audited with its own reason); an ordinary denial stays LEASE_UNAVAILABLE.</summary>
    /// <param name="code">The Broker's denial code.</param>
    [Theory]
    [InlineData("PROJECT_NOT_LINKED")]
    [InlineData("LINK_LOGIN_INVALID")]
    [InlineData("OPERATION_NOT_ALLOWED")]
    public async Task BrokerLinkDenial_IsRefusedAsProjectNotLinked(string code)
    {
        var broker = new FakeBroker { Deny = true, DenyCode = code };
        var audit = new Audit();

        var result = await Source(broker, new FakeHosts(), audit).AcquireAsync(Request(), CancellationToken.None);

        Assert.Null(result.Lease);
        Assert.Equal(IntakeReasonCodes.ProjectNotLinked, result.RefusalCode);
        Assert.Contains(audit.Records, r => r.EventType == IntakeAuditEvents.CredentialDelivered && r.Outcome == IntakeAuditEvents.Error && r.ReasonCode == code);
    }

    /// <summary>build-project-connections R3-B5: a Broker denial LOGIN_NOT_IN_VAULT is refused as the intake reason LOGIN_NOT_IN_VAULT (the cycle pauses the intake), audited with its own reason, and no lease exists.</summary>
    [Fact]
    public async Task BrokerLoginNotInVaultDenial_IsRefusedAsLoginNotInVault()
    {
        var broker = new FakeBroker { Deny = true, DenyCode = "LOGIN_NOT_IN_VAULT" };
        var audit = new Audit();

        var result = await Source(broker, new FakeHosts(), audit).AcquireAsync(Request(), CancellationToken.None);

        Assert.Null(result.Lease);
        Assert.Equal(IntakeReasonCodes.LoginNotInVault, result.RefusalCode);
        Assert.Contains(audit.Records, r => r.EventType == IntakeAuditEvents.CredentialDelivered && r.Outcome == IntakeAuditEvents.Error && r.ReasonCode == "LOGIN_NOT_IN_VAULT");
    }

    /// <summary>D4, SE-P12: a lease that issued the link's login (another scope name than the connection's own) is accepted (only the destination and the shape are compared) and the delivery audit records the issued scope and the link.</summary>
    [Fact]
    public async Task LeaseOfTheLinksLogin_IsAccepted_AndTheAuditNamesTheIssuedPairAndTheLink()
    {
        var link = Guid.NewGuid();
        var revision = Guid.NewGuid();
        var broker = new FakeBroker { IssuedScopeName = "project-login", LinkId = link, LinkRevisionId = revision };
        var audit = new Audit();

        var result = await Source(broker, new FakeHosts(), audit).AcquireAsync(Request(), CancellationToken.None);

        Assert.NotNull(result.Lease);
        var granted = Assert.Single(audit.Records, r => r.Outcome == IntakeAuditEvents.Granted);
        Assert.Equal("project-login", granted.Attributes["scopeName"]);
        Assert.Equal(link, granted.Attributes["linkId"]);
        Assert.Equal(revision, granted.Attributes["linkRevisionId"]);
        Assert.DoesNotContain(audit.Records.SelectMany(r => r.Attributes.Values).OfType<string>(), v => v.Contains(Marker, StringComparison.Ordinal));
    }

    /// <summary>EI-R01: the Broker approved another server (or port) than the one to be dialled, for a cycle and for a mailbox job: the lease is revoked at once, the
    /// refusal is audited ApprovedServerMismatch, HOST_MISMATCH is returned and no credential leaves (so nothing connects).</summary>
    /// <param name="isJob">True for a mailbox Test/Discover job.</param>
    /// <param name="approvedServer">The server the Broker approved.</param>
    /// <param name="approvedPort">The port the Broker approved.</param>
    [Theory]
    [InlineData(false, "attacker.example.test", 993)]
    [InlineData(false, "imap.example.test", 143)]
    [InlineData(true, "attacker.example.test", 993)]
    [InlineData(true, null, null)]
    public async Task ApprovedServerMismatch_RevokedNoCredential(bool isJob, string? approvedServer, int? approvedPort)
    {
        var broker = new FakeBroker { ApprovedServer = approvedServer, ApprovedPort = approvedPort };
        var audit = new Audit();
        var request = isJob ? Request() with { IntakeId = Guid.Empty, CycleId = Guid.Empty, MailboxJobId = Guid.NewGuid() } : Request();
        var result = await Source(broker, new FakeHosts(), audit).AcquireAsync(request, CancellationToken.None);
        Assert.Null(result.Lease);
        Assert.Equal(IntakeCredentialRefusals.HostMismatch, result.RefusalCode);
        Assert.Equal(broker.Issued, broker.Revoked);
        Assert.Contains(audit.Records, r => r.EventType == IntakeAuditEvents.CredentialDelivered && r.Outcome == IntakeAuditEvents.Error && r.ReasonCode == "ApprovedServerMismatch");
        Assert.DoesNotContain(audit.Records, r => r.Outcome == IntakeAuditEvents.Granted);
    }

    /// <summary>EI-R01 edit race (Runner side): the job's view (its details snapshot, read at claim) names one server; whatever the Draft says later, the Broker's
    /// approved destination for the job must equal that snapshot or nothing is delivered. Here the snapshot and the approval agree: delivered, approved host audited.</summary>
    [Fact]
    public async Task MailboxJob_ApprovedEqualsSnapshot_Delivered()
    {
        var broker = new FakeBroker();
        var audit = new Audit();
        var result = await Source(broker, new FakeHosts(), audit).AcquireAsync(Request() with { IntakeId = Guid.Empty, CycleId = Guid.Empty, MailboxJobId = Guid.NewGuid() }, CancellationToken.None);
        Assert.NotNull(result.Lease);
        Assert.Contains(audit.Records, r => r.Outcome == IntakeAuditEvents.Granted && (string?)r.Attributes["host"] == "imap.example.test:993");
        await result.Lease!.DisposeAsync();
        Assert.Single(broker.Revoked);
    }

    /// <summary>EI-R08: cancelled after the lease was issued (during the delivery audit): the cancellation surfaces, the material is cleared and the lease revoked anyway.</summary>
    [Fact]
    public async Task CancelledAfterLease_RevokedAnyway()
    {
        using var cancel = new CancellationTokenSource();
        var broker = new FakeBroker { CancelAfterLease = cancel };
        var audit = new CancellingAudit();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new MailboxCredentialSource(broker, new FakeHosts(), audit, NullLogger<MailboxCredentialSource>.Instance).AcquireAsync(Request(), cancel.Token));
        Assert.Single(broker.Issued);
        Assert.Equal(broker.Issued, broker.Revoked);
    }

    private static MailboxCredentialSource Source(FakeBroker broker, FakeHosts hosts, Audit audit) => new(broker, hosts, audit, NullLogger<MailboxCredentialSource>.Instance);

    private static IntakeCredentialRequest Request(string protocol = MailboxProtocols.Imap) => new(
        Tenant, Guid.NewGuid(), Guid.NewGuid(),
        new MailboxConnectionView(Guid.NewGuid(), Guid.NewGuid(), "Mailbox", "mailbox-intake",
            protocol == MailboxProtocols.Imap ? new MailboxTarget(protocol, "imap.example.test", 993, MailboxSecurityModes.ImplicitTls, null) : new MailboxTarget(protocol, null, 443, null, "ap@example.test")));

    /// <summary>An audit whose writes honour the token (a cancelled token throws), as the real writer does.</summary>
    private sealed class CancellingAudit : IIntakeAudit
    {
        public Task WriteAsync(IntakeAuditRecord record, bool required, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        }

        public Task WriteCoalescedAsync(IntakeAuditRecord record, string key, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class FakeBroker : ICredentialBrokerClient, IProbeCredentialBrokerClient
    {
        public Dictionary<string, string>? Secret { get; set; } = new() { ["username"] = "ap@example.test", ["password"] = Marker };

        public bool Deny { get; set; }

        /// <summary>The stable denial code the Broker sends with a denial (a project link code), or null.</summary>
        public string? DenyCode { get; set; }

        /// <summary>The scope name the Broker says it issued (the project link's login), or null.</summary>
        public string? IssuedScopeName { get; set; }

        /// <summary>The project link whose login was issued, or null.</summary>
        public Guid? LinkId { get; set; }

        /// <summary>The Approved link revision, or null.</summary>
        public Guid? LinkRevisionId { get; set; }

        public List<Guid> ProbeRequests { get; } = new();

        public List<Guid> Revoked { get; } = new();

        public List<Guid?> TenantsSeen { get; } = new();

        public Task<CredentialLease> RequestAsync(CredentialLeaseRequest request, CancellationToken ct) => throw new NotSupportedException();

        public Task RevokeAsync(CredentialLease lease, CancellationToken ct) => throw new NotSupportedException();

        public Task<ProbeCredentialLease> RequestProbeAsync(Guid connectionTestId, CancellationToken ct) => throw new NotSupportedException();

        public Task<ProbeCredentialLease> RequestRelationalProbeAsync(Guid relationalJobId, CancellationToken ct) => throw new NotSupportedException();

        public Task<ProbeCredentialLease> RequestIntakeProbeAsync(Guid ownerId, bool isMailboxJob, CancellationToken ct)
        {
            TenantsSeen.Add(ServiceCallScope.TenantId);
            ProbeRequests.Add(ownerId);
            if (Deny)
            {
                throw new CredentialCheckoutDeniedException("denied", DenyCode);
            }

            if (CancelAfterLease is { } cancel)
            {
                cancel.Cancel();
            }

            var leaseId = Guid.NewGuid();
            Issued.Add(leaseId);
            return Task.FromResult(new ProbeCredentialLease(leaseId, ownerId, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddMinutes(5), Secret is null ? null : new LeasedSecret(new Dictionary<string, string>(Secret)), ApprovedServer, ApprovedPort, IssuedScopeName, LinkId, LinkRevisionId));
        }

        /// <summary>The server the Broker says it approved (EI-R01; the default matches the IMAP request's server).</summary>
        public string? ApprovedServer { get; set; } = "imap.example.test";

        /// <summary>The port the Broker says it approved.</summary>
        public int? ApprovedPort { get; set; } = 993;

        /// <summary>Leases issued.</summary>
        public List<Guid> Issued { get; } = new();

        /// <summary>When set, cancelled right after the lease is issued (EI-R08).</summary>
        public CancellationTokenSource? CancelAfterLease { get; set; }

        public Task RevokeProbeAsync(Guid leaseId, CancellationToken ct)
        {
            Revoked.Add(leaseId);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeHosts : ICredentialHostPolicy
    {
        public CredentialHostDecision Decision { get; set; } = CredentialHostDecision.Allowed;

        public List<CredentialHostQuery> Queries { get; } = new();

        public Task<CredentialHostDecision> EvaluateAsync(CredentialHostQuery query, CancellationToken cancellationToken)
        {
            Queries.Add(query);
            return Task.FromResult(Decision);
        }
    }

    private sealed class Audit : IIntakeAudit
    {
        public List<IntakeAuditRecord> Records { get; } = new();

        public bool FailRequired { get; set; }

        public Task WriteAsync(IntakeAuditRecord record, bool required, CancellationToken cancellationToken)
        {
            if (required && FailRequired)
            {
                throw new InvalidOperationException("audit down");
            }

            Records.Add(record);
            return Task.CompletedTask;
        }

        public Task WriteCoalescedAsync(IntakeAuditRecord record, string key, CancellationToken cancellationToken)
        {
            Records.Add(record);
            return Task.CompletedTask;
        }
    }
}
