// File: BrokerDatabaseLoginSourceTests.cs
// Unit proofs of the vault-delivered SQL login source (build-connection-wizard part B, controls W29 to W32, W34), with the Broker clients, the host policy and the audit replaced by recording
// stand-ins (the REAL Broker, the real Runner composition and a real lab database are exercised end to end by RelationalWizardEndToEndTests and the Broker suite):
//   * W29: the lease secret must be exactly { username, password }: a value field, a connectionString field, an extra field, a missing field and an empty value are LOGIN_REFUSED with the
//     lease revoked at once, audit reason SecretShapeInvalid; the password never appears in a string the source returns or logs.
//   * W30: a run call takes ONE lease per call (run id, Relational, the pinned scope, the ConnectionId, TTL at most 90 s), the login carries the bound server, and disposing the login revokes
//     the lease; a Broker denial is LOGIN_REFUSED and an unreachable Broker is LOGIN_SOURCE_UNAVAILABLE with NO other source tried.
//   * W31: Test and Introspection take the run-less probe lease of the job (never a run lease).
//   * W32 (binding rule): a server that is not the approved connection's own destination gets NO lease at all (a run call decides before the lease); the audit says why.
//   * WB-F01: a JOB (test or discover) is decided by the Runner on its OWN read too, before the probe lease, for Draft and Active alike; the Broker returns the server and port it approved and the
//     login is bound to THAT value: a read that changes between the two (a deterministic X then Y fake), or a Broker that approved another server, is LOGIN_HOST_MISMATCH with the lease revoked.
//   * The delivery audit is written BEFORE the login is returned; a failed required write revokes the lease and refuses.
//   * W34 (composition): the Runner composes BrokerDatabaseLoginSource by default and the integrated source only in Development with the opt-in.

using AgentPlatform.AgentRunner.Infrastructure.DependencyInjection;
using AgentPlatform.AgentRunner.Infrastructure.ExternalServices;
using AgentPlatform.AgentRuntime.Application.Interfaces;
using AgentPlatform.AgentRuntime.Application.Models;
using AgentPlatform.AgentRuntime.Domain.Exceptions;
using AgentPlatform.AgentRuntime.Domain.ValueObjects;
using AgentPlatform.AgentRunner.Tests.TestSupport;
using AgentPlatform.CredentialHosts.Domain;
using AgentPlatform.RelationalEngine.Application.Details;
using AgentPlatform.RelationalEngine.Application.Login;
using AgentPlatform.RelationalEngine.Domain;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace AgentPlatform.AgentRunner.Tests.Infrastructure;

/// <summary>The login source over recording stand-ins.</summary>
public sealed class BrokerDatabaseLoginSourceTests
{
    private const string Marker = "Pw-MARKER-5f2a7c-never-logged";

    private sealed class FakeBroker : ICredentialBrokerClient, IProbeCredentialBrokerClient
    {
        public Dictionary<string, string>? Secret { get; set; } = new() { ["username"] = "lab_reader", ["password"] = Marker };

        /// <summary>The server the Broker says it approved (WB-F01(b)); null means it reports none.</summary>
        public string? ApprovedServer { get; set; } = "db1.example.test";

        /// <summary>The port the Broker says it approved.</summary>
        public int? ApprovedPort { get; set; } = 1433;

        public bool Deny { get; set; }

        /// <summary>The stable denial code the Broker sends with a denial (a project link code), or null.</summary>
        public string? DenyCode { get; set; }

        /// <summary>The scope name the Broker says it issued (the project link's login), or null for the requested one.</summary>
        public string? IssuedScopeName { get; set; }

        /// <summary>The project link whose login was issued, or null.</summary>
        public Guid? LinkId { get; set; }

        /// <summary>The Approved link revision, or null.</summary>
        public Guid? LinkRevisionId { get; set; }

        public bool Down { get; set; }

        public List<CredentialLeaseRequest> RunRequests { get; } = new();

        public List<Guid> ProbeRequests { get; } = new();

        public List<Guid> Revoked { get; } = new();

        public List<Guid?> TenantsSeen { get; } = new();

        public Task<CredentialLease> RequestAsync(CredentialLeaseRequest request, CancellationToken ct)
        {
            TenantsSeen.Add(ServiceCallScope.TenantId);
            RunRequests.Add(request);
            Fail();
            var issued = IssuedScopeName is null ? request.Scope : new CredentialScope(request.Scope.TargetType, IssuedScopeName);
            return Task.FromResult(new CredentialLease(Guid.NewGuid(), request.RunId, issued, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddMinutes(1), Secret is null ? null : new LeasedSecret(Secret), ApprovedServer, ApprovedPort, LinkId, LinkRevisionId));
        }

        /// <summary>When set, a revoke does not complete until this task does (a slow Broker).</summary>
        public Task? RevokeGate { get; set; }

        public async Task RevokeAsync(CredentialLease lease, CancellationToken ct)
        {
            Revoked.Add(lease.LeaseId);
            if (RevokeGate is not null)
            {
                await RevokeGate.ConfigureAwait(false);
            }
        }

        public Task<ProbeCredentialLease> RequestProbeAsync(Guid connectionTestId, CancellationToken ct) => throw new NotSupportedException();

        public Task<ProbeCredentialLease> RequestRelationalProbeAsync(Guid relationalJobId, CancellationToken ct)
        {
            TenantsSeen.Add(ServiceCallScope.TenantId);
            ProbeRequests.Add(relationalJobId);
            Fail();
            return Task.FromResult(new ProbeCredentialLease(Guid.NewGuid(), relationalJobId, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddMinutes(1), Secret is null ? null : new LeasedSecret(Secret), ApprovedServer, ApprovedPort, IssuedScopeName, LinkId, LinkRevisionId));
        }

        public Task RevokeProbeAsync(Guid leaseId, CancellationToken ct)
        {
            Revoked.Add(leaseId);
            return Task.CompletedTask;
        }

        private void Fail()
        {
            if (Down)
            {
                throw new HttpRequestException("broker down");
            }

            if (Deny)
            {
                throw new CredentialCheckoutDeniedException("denied", DenyCode);
            }
        }
    }

    private sealed class FakeHosts : ICredentialHostPolicy
    {
        public CredentialHostDecision Decision { get; set; } = CredentialHostDecision.Refuse(CredentialHostRefusal.DestinationMismatch);

        public List<CredentialHostQuery> Queries { get; } = new();

        public Task<CredentialHostDecision> EvaluateAsync(CredentialHostQuery query, CancellationToken cancellationToken)
        {
            Queries.Add(query);
            return Task.FromResult(Decision);
        }
    }

    /// <summary>The Runner's own second read: a queue of answers (X then Y makes the time-of-check to time-of-use deterministic); when the queue is empty it answers the default.</summary>
    private sealed class FakeTargets : IRelationalLoginTargetReader
    {
        public Queue<RelationalLoginTarget?> Answers { get; } = new();

        public RelationalLoginTarget? Default { get; set; } = new("Active", "Relational", "db-read", "db1.example.test", 1433);

        public int Reads { get; private set; }

        public Task<RelationalLoginTarget?> FindAsync(Guid tenantId, Guid connectionId, Guid revisionId, CancellationToken cancellationToken)
        {
            Reads++;
            return Task.FromResult(Answers.Count > 0 ? Answers.Dequeue() : Default);
        }
    }

    private sealed class FakeAudit : IDatabaseLoginDeliveryAudit
    {
        public List<DatabaseLoginDelivery> Records { get; } = new();

        public bool FailRequired { get; set; }

        public Task RecordAsync(DatabaseLoginDelivery delivery, bool required, CancellationToken cancellationToken)
        {
            if (required && FailRequired)
            {
                throw new InvalidOperationException("audit down");
            }

            Records.Add(delivery);
            return Task.CompletedTask;
        }
    }

    private static readonly Guid Tenant = Guid.NewGuid();

    private static (BrokerDatabaseLoginSource Source, FakeBroker Broker, FakeHosts Hosts, FakeAudit Audit, CapturingLogger<BrokerDatabaseLoginSource> Log) Build(bool listed = true) =>
        BuildWith(out _, listed);

    private static (BrokerDatabaseLoginSource Source, FakeBroker Broker, FakeHosts Hosts, FakeAudit Audit, CapturingLogger<BrokerDatabaseLoginSource> Log) BuildWith(out FakeTargets targets, bool listed = true)
    {
        targets = new FakeTargets();
        var broker = new FakeBroker();
        var hosts = new FakeHosts { Decision = listed ? ListedDecision() : CredentialHostDecision.Refuse(CredentialHostRefusal.DestinationMismatch) };
        var audit = new FakeAudit();
        var log = new CapturingLogger<BrokerDatabaseLoginSource>();
        return (new BrokerDatabaseLoginSource(broker, broker, hosts, targets, audit, log), broker, hosts, audit, log);
    }

    private static CredentialHostDecision ListedDecision() => CredentialHostDecision.Allowed;

    private static DatabaseLoginRequest RunCall(string scope = "db-read", string server = "db1.example.test") =>
        new(Tenant, Guid.NewGuid(), Guid.NewGuid(), new DatabaseLoginPurpose.RunCall(Guid.NewGuid(), "node-1", Guid.NewGuid()), scope, server, 1433);

    private static DatabaseLoginRequest Job(DatabaseLoginPurpose purpose, string server = "db1.example.test") => new(Tenant, Guid.NewGuid(), Guid.NewGuid(), purpose, null, server, 1433);

    /// <summary>
    /// build-project-connections D4, SE-P12: the run call carries the pinned operation key; a lease that issued the PROJECT LINK's login (another scope name than the requested one) is accepted (only the
    /// destination and the shape are compared) and the delivery audit records the ISSUED scope name, the link and its revision.
    /// </summary>
    [Fact]
    public async Task RunCall_LeaseOfTheLinksLogin_IsAccepted_AndAuditedWithTheIssuedPairAndTheLink()
    {
        var (source, broker, _, audit, _) = Build();
        var link = Guid.NewGuid();
        var revision = Guid.NewGuid();
        broker.IssuedScopeName = "project-login";
        broker.LinkId = link;
        broker.LinkRevisionId = revision;
        var request = RunCall() with { Purpose = new DatabaseLoginPurpose.RunCall(Guid.NewGuid(), "node-1", Guid.NewGuid(), "approved_query_7") };

        var result = await source.ResolveAsync(request, default);

        Assert.True(result.IsOk);
        Assert.Equal("approved_query_7", Assert.Single(broker.RunRequests).OperationKey);
        var record = Assert.Single(audit.Records, r => r.Delivered);
        Assert.Equal("project-login", record.ScopeName);
        Assert.Equal(link, record.LinkId);
        Assert.Equal(revision, record.LinkRevisionId);
        result.Login!.Dispose();
    }

    /// <summary>D4: a Broker denial carrying a project link code keeps that code as the refusal (the Runner turns it into the plain link refusal); an ordinary denial is still LOGIN_REFUSED.</summary>
    /// <param name="code">The Broker's denial code.</param>
    [Theory]
    [InlineData("PROJECT_NOT_LINKED")]
    [InlineData("OPERATION_NOT_ALLOWED")]
    [InlineData("LINK_LOGIN_INVALID")]
    [InlineData("LOGIN_NOT_IN_VAULT")] // build-project-connections R3-B5: every policy check passed and the vault says the login is not there yet
    public async Task RunCall_BrokerLinkDenial_KeepsItsCode(string code)
    {
        var (source, broker, _, audit, _) = Build();
        broker.Deny = true;
        broker.DenyCode = code;

        var result = await source.ResolveAsync(RunCall(), default);

        Assert.Equal(code, result.RefusalCode);
        Assert.Contains(audit.Records, r => !r.Delivered && r.ReasonCode == code);

        broker.DenyCode = null;
        Assert.Equal(RelationalErrorCodes.LoginRefused, (await source.ResolveAsync(RunCall(), default)).RefusalCode);
    }

    /// <summary>W29: the secret must be exactly username and password; every other shape is refused, the lease is revoked at once and the audit reason is SecretShapeInvalid.</summary>
    [Theory]
    [InlineData("value")]
    [InlineData("connectionString")]
    [InlineData("extra")]
    [InlineData("missing")]
    [InlineData("empty")]
    public async Task SecretShape_OtherThanUsernamePassword_Refused(string shape)
    {
        var (source, broker, _, audit, log) = Build();
        broker.Secret = shape switch
        {
            "value" => new() { ["value"] = Marker },
            "connectionString" => new() { ["connectionString"] = "Server=x;User ID=u;Password=" + Marker },
            "extra" => new() { ["username"] = "u", ["password"] = Marker, ["token"] = "t" },
            "missing" => new() { ["username"] = "u" },
            _ => new() { ["username"] = "u", ["password"] = string.Empty },
        };

        var result = await source.ResolveAsync(RunCall(), default);

        // The outcome code is the distinct LOGIN_NOT_SQL_PASSWORD; the audit reason stays SecretShapeInvalid.
        Assert.Equal(RelationalErrorCodes.LoginNotSqlPassword, result.RefusalCode);
        Assert.Single(broker.Revoked);
        var record = Assert.Single(audit.Records);
        Assert.False(record.Delivered);
        Assert.Equal("SecretShapeInvalid", record.ReasonCode);
        Assert.DoesNotContain(Marker, record + string.Join('\n', log.Entries.Select(e => e.Message)), StringComparison.Ordinal);
    }

    /// <summary>W30: a run call takes one lease for the run, Relational, the pinned scope and the connection with a TTL of at most 90 s; the login is bound to the server; the delivery is audited BEFORE the login returns; disposing the login revokes the lease; a second call takes a second lease.</summary>
    [Fact]
    public async Task RunCall_LeasePerCall_RevokedOnDispose()
    {
        var (source, broker, _, audit, log) = Build();
        var request = RunCall();

        var first = await source.ResolveAsync(request, default);
        var firstRecords = audit.Records.Count;
        Assert.True(first.IsOk);
        Assert.Empty(broker.Revoked);
        var lease = Assert.Single(broker.RunRequests);
        Assert.Equal(("Relational", "db-read"), (lease.Scope.TargetType, lease.Scope.ScopeName));
        Assert.Equal(request.ConnectionId, lease.ConnectionId);
        Assert.True(lease.RequestedTtl <= TimeSpan.FromSeconds(90));
        Assert.Equal(Tenant, broker.TenantsSeen.Single());
        Assert.Equal(DatabaseServerKey.For("db1.example.test", 1433), first.Login!.BoundServer);
        Assert.Equal(1, firstRecords);
        Assert.True(audit.Records[0].Delivered);
        Assert.Equal("RunCall", audit.Records[0].Purpose);

        first.Login.Dispose();
        var second = await source.ResolveAsync(request, default);
        second.Login!.Dispose();

        Assert.Equal(2, broker.RunRequests.Count);
        Assert.Equal(2, broker.Revoked.Count);
        Assert.Equal(16, first.Login.CredentialVersion.Length);
        Assert.DoesNotContain(Marker, string.Join('\n', log.Entries.Select(e => e.Message)), StringComparison.Ordinal);
        Assert.DoesNotContain(Marker, first.ToString(), StringComparison.Ordinal);
    }

    /// <summary>W30: a Broker denial (a foreign tenant's scope or connection is the Broker's single not-found) is LOGIN_REFUSED, and an unreachable Broker is LOGIN_SOURCE_UNAVAILABLE; in neither case is another source tried or a login returned, and each is audited.</summary>
    [Fact]
    public async Task CrossTenantSameScopeName_Refused_AndBrokerDown_NoFallback()
    {
        var (source, broker, _, audit, _) = Build();
        broker.Deny = true;
        var denied = await source.ResolveAsync(RunCall(), default);

        broker.Deny = false;
        broker.Down = true;
        var down = await source.ResolveAsync(RunCall(), default);

        Assert.Equal(RelationalErrorCodes.LoginRefused, denied.RefusalCode);
        Assert.Equal(RelationalErrorCodes.LoginSourceUnavailable, down.RefusalCode);
        Assert.Null(denied.Login);
        Assert.Null(down.Login);
        Assert.Equal(new[] { "LeaseDenied", "LeaseFailed" }, audit.Records.Select(r => r.ReasonCode).ToArray());
    }

    /// <summary>W30: with the Broker down the login source stays down: the same call fails the same way again (no fallback to the integrated source or any cache).</summary>
    [Fact]
    public async Task BrokerDown_LoginSourceUnavailable_NoFallback()
    {
        var (source, broker, _, _, _) = Build();
        broker.Down = true;

        var one = await source.ResolveAsync(RunCall(), default);
        var two = await source.ResolveAsync(RunCall(), default);

        Assert.Equal(RelationalErrorCodes.LoginSourceUnavailable, one.RefusalCode);
        Assert.Equal(RelationalErrorCodes.LoginSourceUnavailable, two.RefusalCode);
        Assert.Equal(2, broker.RunRequests.Count);
    }

    /// <summary>W31: a Test job and an Introspection job take the run-less probe lease of the JOB (no run lease), tagged with their purpose, and revoke it on dispose.</summary>
    [Fact]
    public async Task TestAndIntrospection_UseTheRunLessProbeLease()
    {
        var (source, broker, _, audit, _) = Build();
        var test = new DatabaseLoginPurpose.ConnectionTest(Guid.NewGuid());
        var discover = new DatabaseLoginPurpose.Introspection(Guid.NewGuid());

        var a = await source.ResolveAsync(Job(test), default);
        var b = await source.ResolveAsync(Job(discover), default);
        a.Login!.Dispose();
        b.Login!.Dispose();

        Assert.Empty(broker.RunRequests);
        Assert.Equal(new[] { test.TestId, discover.JobId }, broker.ProbeRequests);
        Assert.Equal(2, broker.Revoked.Count);
        Assert.Equal(new[] { "ConnectionTest", "Introspection" }, audit.Records.Select(r => r.Purpose).ToArray());
        Assert.Equal(new Guid?[] { test.TestId, discover.JobId }, audit.Records.Select(r => r.RelationalJobId).ToArray());
    }

    /// <summary>SE-B02: a QueryTest job takes the run-less probe lease of the JOB, the host decision is asked with purpose QueryTest (never Introspection), and the delivery record says QueryTest.</summary>
    [Fact]
    public async Task QueryTest_UsesTheProbeLease_WithItsOwnPurpose()
    {
        var (source, broker, hosts, audit, _) = Build();
        var queryTest = new DatabaseLoginPurpose.QueryTest(Guid.NewGuid());

        var result = await source.ResolveAsync(Job(queryTest), default);
        result.Login!.Dispose();

        Assert.Empty(broker.RunRequests);
        Assert.Equal(new[] { queryTest.JobId }, broker.ProbeRequests);
        Assert.Equal(CredentialHostPurpose.QueryTest, Assert.Single(hosts.Queries).Purpose);
        Assert.Equal("QueryTest", Assert.Single(audit.Records).Purpose);
        Assert.Equal(queryTest.JobId, Assert.Single(audit.Records).RelationalJobId);
    }

    /// <summary>
    /// build-project-connections-b L2: a LinkLoginCheck job takes the run-less probe lease of the JOB; the Runner's own host decision is asked with purpose LinkLoginCheck about the CONNECTION's own pair and
    /// Active destination (never the link's pair); the Broker issues the LINK revision's pair, and the delivery record says LinkLoginCheck with the ISSUED scope name, the link and the link revision.
    /// </summary>
    [Fact]
    public async Task LinkLoginCheck_UsesTheProbeLease_DecidesOnTheConnectionsPair_AndAuditsTheLinkPair()
    {
        var (source, broker, hosts, audit, _) = Build();
        var link = Guid.NewGuid();
        var linkRevision = Guid.NewGuid();
        broker.IssuedScopeName = "link-login";
        broker.LinkId = link;
        broker.LinkRevisionId = linkRevision;
        var check = new DatabaseLoginPurpose.LinkLoginCheck(Guid.NewGuid());

        var result = await source.ResolveAsync(Job(check), default);
        result.Login!.Dispose();

        Assert.True(result.IsOk);
        Assert.Empty(broker.RunRequests);
        Assert.Equal(new[] { check.JobId }, broker.ProbeRequests);
        var query = Assert.Single(hosts.Queries);
        Assert.Equal((CredentialHostPurpose.LinkLoginCheck, "db-read", CredentialRevisionState.Active), (query.Purpose, query.ScopeName, query.RevisionState));
        var record = Assert.Single(audit.Records, r => r.Delivered);
        Assert.Equal(("LinkLoginCheck", "link-login", link, linkRevision, check.JobId), (record.Purpose, record.ScopeName, record.LinkId, record.LinkRevisionId, record.RelationalJobId));
    }

    /// <summary>A LinkLoginCheck is only ever for the connection's ACTIVE revision: a Draft target is refused by the Runner itself and no lease is requested.</summary>
    [Fact]
    public async Task LinkLoginCheck_OnADraftRevision_IsRefused_NoLease()
    {
        var (source, broker, hosts, audit, _) = BuildWith(out var targets);
        targets.Default = new RelationalLoginTarget("Draft", "Relational", "db-read", "db1.example.test", 1433);

        var result = await source.ResolveAsync(Job(new DatabaseLoginPurpose.LinkLoginCheck(Guid.NewGuid())), default);

        Assert.False(result.IsOk);
        Assert.Equal("LOGIN_REFUSED", result.RefusalCode);
        Assert.Empty(broker.ProbeRequests);
        Assert.Empty(hosts.Queries);
        Assert.Contains(audit.Records, r => !r.Delivered && r.ReasonCode == "TargetNotAvailable" && r.Purpose == "LinkLoginCheck");
    }

    /// <summary>Option 2 audit (owner, 2026-11-25): a Draft Test delivered by the ApprovedDestination rule writes a delivery record with hostPolicy ApprovedDestination, revisionState Draft and submitted false; an Active Bound delivery carries revisionState Active and no submitted fact.</summary>
    [Fact]
    public async Task ApprovedDestinationDraftDelivery_AuditsPolicyDraftStateAndNotSubmitted()
    {
        var (source, _, hosts, audit, _) = BuildWith(out var targets);
        targets.Default = new RelationalLoginTarget("Draft", "Relational", "db-read", "db1.example.test", 1433);
        hosts.Decision = CredentialHostDecision.ApprovedDestinationFor(submitted: false);

        var result = await source.ResolveAsync(Job(new DatabaseLoginPurpose.ConnectionTest(Guid.NewGuid())), default);
        result.Login!.Dispose();

        var record = Assert.Single(audit.Records);
        Assert.True(record.Delivered);
        Assert.Equal("ApprovedDestination", record.HostPolicy);
        Assert.Equal("Draft", record.RevisionState);
        Assert.False(record.Submitted);

        hosts.Decision = CredentialHostDecision.Allowed;
        targets.Default = new RelationalLoginTarget("Active", "Relational", "db-read", "db1.example.test", 1433);
        var bound = await source.ResolveAsync(Job(new DatabaseLoginPurpose.ConnectionTest(Guid.NewGuid())), default);
        bound.Login!.Dispose();
        var second = audit.Records[1];
        Assert.Equal("Bound", second.HostPolicy);
        Assert.Equal("Active", second.RevisionState);
        Assert.Null(second.Submitted);
    }

    /// <summary>W32 (binding rule): a server that is not the approved connection's destination gets NO lease (the decision is made before the lease) and the audit says DestinationMismatch; a request with no server is refused too.</summary>
    [Fact]
    public async Task ServerNotTheApprovedDestination_NoLease()
    {
        var (source, broker, hosts, audit, _) = Build(listed: false);

        var refused = await source.ResolveAsync(RunCall(server: "elsewhere.example.test"), default);
        var noServer = await source.ResolveAsync(new DatabaseLoginRequest(Tenant, Guid.NewGuid(), Guid.NewGuid(), new DatabaseLoginPurpose.RunCall(Guid.NewGuid(), "n", Guid.NewGuid()), "db-read"), default);

        Assert.Equal(RelationalErrorCodes.LoginRefused, refused.RefusalCode);
        Assert.Equal(RelationalErrorCodes.LoginRefused, noServer.RefusalCode);
        Assert.Empty(broker.RunRequests);
        Assert.Equal("DestinationMismatch", audit.Records[0].ReasonCode);
        Assert.Equal(CredentialHostPurpose.RunCall, Assert.Single(hosts.Queries).Purpose);
        Assert.Equal("Relational", hosts.Queries[0].TargetType);
    }

    /// <summary>WB-F01(a): a job (test or discover, Draft or Active) whose server the binding rule refuses gets NO probe lease: the Runner decides on its own read first, the audit says DestinationMismatch, and the decision is asked for the job's own scope, state and purpose.</summary>
    /// <param name="introspection">True for a discover job, false for a test job.</param>
    /// <param name="state">The revision state of the Runner's own read.</param>
    [Theory]
    [InlineData(false, "Draft")]
    [InlineData(false, "Active")]
    [InlineData(true, "Draft")]
    [InlineData(true, "Active")]
    public async Task JobLease_DestinationRefused_NoLease(bool introspection, string state)
    {
        var (source, broker, hosts, audit, _) = BuildWith(out var targets, listed: false);
        targets.Default = new RelationalLoginTarget(state, "Relational", "db-read", "db1.example.test", 1433);
        DatabaseLoginPurpose purpose = introspection ? new DatabaseLoginPurpose.Introspection(Guid.NewGuid()) : new DatabaseLoginPurpose.ConnectionTest(Guid.NewGuid());

        var result = await source.ResolveAsync(Job(purpose), default);

        Assert.Equal(RelationalErrorCodes.LoginRefused, result.RefusalCode);
        Assert.Null(result.Login);
        Assert.Empty(broker.ProbeRequests);
        Assert.Empty(broker.RunRequests);
        var record = Assert.Single(audit.Records);
        Assert.Equal("DestinationMismatch", record.ReasonCode);
        Assert.False(record.Delivered);
        var query = Assert.Single(hosts.Queries);
        Assert.Equal(introspection ? CredentialHostPurpose.Introspection : CredentialHostPurpose.ConnectionTest, query.Purpose);
        Assert.Equal(state == "Draft" ? CredentialRevisionState.Draft : CredentialRevisionState.Active, query.RevisionState);
        Assert.Equal("db-read", query.ScopeName);
        Assert.Equal("Relational", query.TargetType);
    }

    /// <summary>WB-F01(a): a job whose revision the Runner cannot read (foreign, missing, wrong target type, no scope, a Superseded status) gets no lease and no host decision.</summary>
    /// <param name="shape">Which unreadable shape the fake answers.</param>
    [Theory]
    [InlineData("none")]
    [InlineData("http")]
    [InlineData("noscope")]
    [InlineData("superseded")]
    public async Task JobLease_TargetNotReadable_NoLease(string shape)
    {
        var (source, broker, hosts, audit, _) = BuildWith(out var targets);
        targets.Default = shape switch
        {
            "none" => null,
            "http" => new RelationalLoginTarget("Active", "HttpApi", "db-read", "db1.example.test", 1433),
            "noscope" => new RelationalLoginTarget("Active", "Relational", null, "db1.example.test", 1433),
            _ => new RelationalLoginTarget("Superseded", "Relational", "db-read", "db1.example.test", 1433),
        };

        var result = await source.ResolveAsync(Job(new DatabaseLoginPurpose.ConnectionTest(Guid.NewGuid())), default);

        Assert.Equal(RelationalErrorCodes.LoginRefused, result.RefusalCode);
        Assert.Empty(broker.ProbeRequests);
        Assert.Empty(hosts.Queries);
        Assert.Equal("TargetNotAvailable", Assert.Single(audit.Records).ReasonCode);
    }

    /// <summary>
    /// WB-F01(a)+(b), the deterministic time-of-check to time-of-use: the caller read server X and will dial X; the Runner's own read says Y (listed) because an author swapped the details in between.
    /// No lease is requested and nothing is dialled (LOGIN_HOST_MISMATCH). In the other half the Runner's read agrees with the caller (X) but the Broker, deciding on its own later read, approved Y:
    /// the lease was taken, so it is revoked and no login is handed out; the password never reaches a log or the audit.
    /// </summary>
    [Fact]
    public async Task JobLease_BoundToTheServerTheBrokerDecided()
    {
        // Half 1: the Runner's own read is Y while the caller will dial X.
        var (source, broker, _, audit, log) = BuildWith(out var targets);
        targets.Answers.Enqueue(new RelationalLoginTarget("Draft", "Relational", "db-read", "y.example.test", 1433));
        var changed = await source.ResolveAsync(Job(new DatabaseLoginPurpose.ConnectionTest(Guid.NewGuid()), "x.example.test"), default);
        Assert.Equal(RelationalErrorCodes.LoginHostMismatch, changed.RefusalCode);
        Assert.Null(changed.Login);
        Assert.Empty(broker.ProbeRequests);
        Assert.Equal("ServerChanged", Assert.Single(audit.Records).ReasonCode);

        // Half 2: the Runner's own read is X (listed), the Broker approved Y.
        broker.ApprovedServer = "y.example.test";
        targets.Answers.Enqueue(new RelationalLoginTarget("Draft", "Relational", "db-read", "x.example.test", 1433));
        var approvedOther = await source.ResolveAsync(Job(new DatabaseLoginPurpose.Introspection(Guid.NewGuid()), "x.example.test"), default);
        Assert.Equal(RelationalErrorCodes.LoginHostMismatch, approvedOther.RefusalCode);
        Assert.Null(approvedOther.Login);
        Assert.Single(broker.ProbeRequests);
        Assert.Single(broker.Revoked);
        Assert.Equal("ApprovedServerMismatch", audit.Records[^1].ReasonCode);
        Assert.False(audit.Records[^1].Delivered);
        Assert.DoesNotContain(Marker, string.Join('\n', log.Entries.Select(e => e.Message)) + audit.Records[^1], StringComparison.Ordinal);

        // A Broker that reports no approved server (an older Broker) is refused the same way: fail closed.
        targets.Default = new RelationalLoginTarget("Draft", "Relational", "db-read", "x.example.test", 1433);
        broker.ApprovedServer = null;
        var none = await source.ResolveAsync(Job(new DatabaseLoginPurpose.ConnectionTest(Guid.NewGuid()), "x.example.test"), default);
        Assert.Equal(RelationalErrorCodes.LoginHostMismatch, none.RefusalCode);
        Assert.Equal("ApprovedServerMismatch", audit.Records[^1].ReasonCode);

        // When everything agrees the login is bound to the BROKER's value.
        broker.ApprovedServer = "x.example.test";
        var ok = await source.ResolveAsync(Job(new DatabaseLoginPurpose.ConnectionTest(Guid.NewGuid()), "x.example.test"), default);
        Assert.True(ok.IsOk);
        Assert.Equal(DatabaseServerKey.For("x.example.test", 1433), ok.Login!.BoundServer);
        ok.Login.Dispose();
    }

    /// <summary>WB-F01(b) for a run call: when the Broker's approved server differs from the one the Runner will dial, the lease is revoked and no login is handed out.</summary>
    [Fact]
    public async Task RunCall_BrokerApprovedOtherServer_RevokedAndRefused()
    {
        var (source, broker, _, audit, _) = Build();
        broker.ApprovedServer = "other.example.test";

        var result = await source.ResolveAsync(RunCall(), default);

        Assert.Equal(RelationalErrorCodes.LoginHostMismatch, result.RefusalCode);
        Assert.Null(result.Login);
        Assert.Single(broker.RunRequests);
        Assert.Single(broker.Revoked);
        Assert.Equal("ApprovedServerMismatch", Assert.Single(audit.Records).ReasonCode);
    }

    /// <summary>WB-F02 (binding rule): a Draft that was not submitted for approval (the policy refuses with NotSubmitted) gets no lease for any purpose, test, discover or run call.</summary>
    /// <param name="purposeName">RunCall, ConnectionTest or Introspection.</param>
    [Theory]
    [InlineData("RunCall")]
    [InlineData("ConnectionTest")]
    [InlineData("Introspection")]
    public async Task NotSubmitted_EveryPurpose_NoLease(string purposeName)
    {
        var (source, broker, hosts, audit, _) = Build(listed: false);
        hosts.Decision = CredentialHostDecision.Refuse(CredentialHostRefusal.NotSubmitted);
        var request = purposeName switch
        {
            "RunCall" => RunCall(),
            "ConnectionTest" => Job(new DatabaseLoginPurpose.ConnectionTest(Guid.NewGuid())),
            _ => Job(new DatabaseLoginPurpose.Introspection(Guid.NewGuid())),
        };

        var result = await source.ResolveAsync(request, default);

        Assert.Equal(RelationalErrorCodes.LoginRefused, result.RefusalCode);
        Assert.Empty(broker.RunRequests);
        Assert.Empty(broker.ProbeRequests);
        Assert.Equal("NotSubmitted", Assert.Single(audit.Records).ReasonCode);
    }

    /// <summary>WB-F05: disposing a login never blocks the caller for the Broker's 20 s revoke: with a Broker that never answers Dispose returns within a few seconds and the revoke carries on in the background.</summary>
    [Fact]
    public async Task Dispose_WithASlowBroker_ReturnsWithinTheShortBound()
    {
        var (source, broker, _, _, _) = Build();
        var gate = new TaskCompletionSource();
        broker.RevokeGate = gate.Task;
        var result = await source.ResolveAsync(RunCall(), default);

        var started = System.Diagnostics.Stopwatch.StartNew();
        result.Login!.Dispose();
        started.Stop();
        gate.SetResult();

        Assert.True(started.Elapsed < TimeSpan.FromSeconds(10), "Dispose waited " + started.Elapsed);
    }

    /// <summary>The delivery audit is REQUIRED: when it cannot be written the lease is revoked and the login is refused (a login never leaves without a record).</summary>
    [Fact]
    public async Task AuditWriteFailure_RevokesAndRefuses()
    {
        var (source, broker, _, audit, _) = Build();
        audit.FailRequired = true;

        var result = await source.ResolveAsync(RunCall(), default);

        Assert.Equal(RelationalErrorCodes.LoginRefused, result.RefusalCode);
        Assert.Single(broker.Revoked);
    }

    /// <summary>W34: the Runner composes the Broker source by default and in Production, refuses the integrated source outside Development even with the opt-in, and uses it only in Development WITH the opt-in.</summary>
    [Theory]
    [InlineData("Development", false, "BrokerDatabaseLoginSource")]
    [InlineData("Production", false, "BrokerDatabaseLoginSource")]
    [InlineData("Staging", true, "BrokerDatabaseLoginSource")]
    [InlineData("development", true, "BrokerDatabaseLoginSource")]
    [InlineData("Development", true, "IntegratedSecurityLoginSource")]
    public void RelationalArchitectureTests_RunnerComposesBrokerSource_ByDefault_IntegratedOnlyInDevelopmentWithOptIn(string environment, bool optIn, string expected)
    {
        var configuration = AgentInvokeTestSupport.BuildConfiguration("http://localhost:1");
        var withOptIn = new ConfigurationBuilder().AddConfiguration(configuration)
            .AddInMemoryCollection(new Dictionary<string, string?> { ["RelationalEngine:AllowIntegratedSecurity"] = optIn ? "true" : "false" }).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(withOptIn);
        services.AddAgentRunnerInfrastructureCore(withOptIn, environment);
        services.AddSingleton<Microsoft.Extensions.Hosting.IHostEnvironment>(new TestHostEnvironment(environment));
        using var provider = services.BuildServiceProvider();

        var source = provider.GetRequiredService<IDatabaseLoginSource>();

        Assert.Equal(expected, source.GetType().Name);
    }

    private sealed class TestHostEnvironment : Microsoft.Extensions.Hosting.IHostEnvironment
    {
        public TestHostEnvironment(string name) => EnvironmentName = name;

        public string EnvironmentName { get; set; }

        public string ApplicationName { get; set; } = "test";

        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = new Microsoft.Extensions.FileProviders.NullFileProvider();
    }
}
