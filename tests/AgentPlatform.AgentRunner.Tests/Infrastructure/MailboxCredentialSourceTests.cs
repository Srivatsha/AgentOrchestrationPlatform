// File: MailboxCredentialSourceTests.cs
// Unit proofs of the Runner's mailbox credential source (build-email-intake; threat model controls EI-C02, EI-C06, EI-C13, EI-C14), with the Broker client, the host
// policy and the audit replaced by recording stand-ins (the real Broker route is proved by BrokerIntakeLeaseTests; the real cycle by the EmailIntake [IMAP] tests):
//   * EI-C02: the lease secret must be exactly { username, password } (IMAP) or { tenantId, clientId, clientSecret } (Graph); an extra, missing or empty field, a "value"
//     field or a connection string is SECRET_SHAPE_INVALID with the lease revoked at once;
//   * EI-C06: a server the scope does not list gets NO lease (the Runner decides before asking);
//   * EI-C14: the delivery audit is written before the credential is returned; a failed required write revokes the lease and returns nothing;
//   * EI-C13: disposing the returned lease revokes it, once; the Broker call runs in the tenant's ServiceCallScope.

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
        var broker = new FakeBroker { Secret = new() { ["tenantId"] = "t", ["clientId"] = "c", ["clientSecret"] = Marker } };
        var result = await Source(broker, new FakeHosts(), new Audit()).AcquireAsync(Request(MailboxProtocols.Graph), CancellationToken.None);
        Assert.NotNull(result.Lease);
        broker.Secret = new() { ["username"] = "ap", ["password"] = Marker };
        Assert.Equal(MailboxErrorCodes.SecretShapeInvalid, (await Source(broker, new FakeHosts(), new Audit()).AcquireAsync(Request(MailboxProtocols.Graph), CancellationToken.None)).RefusalCode);
    }

    /// <summary>EI-C06: an unlisted server: no lease is requested at all, and the refusal is audited.</summary>
    [Fact]
    public async Task MailboxHostBindingTests_UnlistedServer_NoLeaseNoConnect()
    {
        var broker = new FakeBroker();
        var hosts = new FakeHosts { Decision = CredentialHostDecision.Refuse(CredentialHostRefusal.HostNotListed) };
        var audit = new Audit();
        var result = await Source(broker, hosts, audit).AcquireAsync(Request(), CancellationToken.None);
        Assert.Null(result.Lease);
        Assert.Empty(broker.ProbeRequests);
        var query = Assert.Single(hosts.Queries);
        Assert.Equal(CredentialHostPurpose.MailboxIntake, query.Purpose);
        Assert.Equal("Mailbox", query.TargetType);
        Assert.Contains(audit.Records, r => r.EventType == IntakeAuditEvents.CredentialDelivered && r.ReasonCode == "HostNotListed");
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

    private static MailboxCredentialSource Source(FakeBroker broker, FakeHosts hosts, Audit audit) => new(broker, hosts, audit, NullLogger<MailboxCredentialSource>.Instance);

    private static IntakeCredentialRequest Request(string protocol = MailboxProtocols.Imap) => new(
        Tenant, Guid.NewGuid(), Guid.NewGuid(),
        new MailboxConnectionView(Guid.NewGuid(), Guid.NewGuid(), "Mailbox", "mailbox-intake",
            protocol == MailboxProtocols.Imap ? new MailboxTarget(protocol, "imap.example.test", 993, MailboxSecurityModes.ImplicitTls, null) : new MailboxTarget(protocol, null, 443, null, "ap@example.test")));

    private sealed class FakeBroker : ICredentialBrokerClient, IProbeCredentialBrokerClient
    {
        public Dictionary<string, string>? Secret { get; set; } = new() { ["username"] = "ap@example.test", ["password"] = Marker };

        public bool Deny { get; set; }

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
                throw new CredentialCheckoutDeniedException("denied");
            }

            return Task.FromResult(new ProbeCredentialLease(Guid.NewGuid(), ownerId, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddMinutes(5), Secret is null ? null : new LeasedSecret(new Dictionary<string, string>(Secret))));
        }

        public Task RevokeProbeAsync(Guid leaseId, CancellationToken ct)
        {
            Revoked.Add(leaseId);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeHosts : ICredentialHostPolicy
    {
        public CredentialHostDecision Decision { get; set; } = CredentialHostDecision.Allowed(Guid.NewGuid());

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
