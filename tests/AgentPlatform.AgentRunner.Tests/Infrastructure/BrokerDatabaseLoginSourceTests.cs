// File: BrokerDatabaseLoginSourceTests.cs
// Unit proofs of the vault-delivered SQL login source (build-connection-wizard part B, controls W29 to W32, W34), with the Broker clients, the host policy and the audit replaced by recording
// stand-ins (the REAL Broker, the real Runner composition and a real lab database are exercised end to end by RelationalWizardEndToEndTests and the Broker suite):
//   * W29: the lease secret must be exactly { username, password }: a value field, a connectionString field, an extra field, a missing field and an empty value are LOGIN_REFUSED with the
//     lease revoked at once, audit reason SecretShapeInvalid; the password never appears in a string the source returns or logs.
//   * W30: a run call takes ONE lease per call (run id, Relational, the pinned scope, the ConnectionId, TTL at most 90 s), the login carries the bound server, and disposing the login revokes
//     the lease; a Broker denial is LOGIN_REFUSED and an unreachable Broker is LOGIN_SOURCE_UNAVAILABLE with NO other source tried.
//   * W31: Test and Introspection take the run-less probe lease of the job (never a run lease).
//   * W32: a server that is not on the scope's allowed-hosts list gets NO lease at all (a run call decides before the lease); the audit says why.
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

        public bool Deny { get; set; }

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
            return Task.FromResult(new CredentialLease(Guid.NewGuid(), request.RunId, request.Scope, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddMinutes(1), Secret is null ? null : new LeasedSecret(Secret)));
        }

        public Task RevokeAsync(CredentialLease lease, CancellationToken ct)
        {
            Revoked.Add(lease.LeaseId);
            return Task.CompletedTask;
        }

        public Task<ProbeCredentialLease> RequestProbeAsync(Guid connectionTestId, CancellationToken ct) => throw new NotSupportedException();

        public Task<ProbeCredentialLease> RequestRelationalProbeAsync(Guid relationalJobId, CancellationToken ct)
        {
            TenantsSeen.Add(ServiceCallScope.TenantId);
            ProbeRequests.Add(relationalJobId);
            Fail();
            return Task.FromResult(new ProbeCredentialLease(Guid.NewGuid(), relationalJobId, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddMinutes(1), Secret is null ? null : new LeasedSecret(Secret)));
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
                throw new CredentialCheckoutDeniedException("denied");
            }
        }
    }

    private sealed class FakeHosts : ICredentialHostPolicy
    {
        public CredentialHostDecision Decision { get; set; } = CredentialHostDecision.Refuse(CredentialHostRefusal.HostNotListed);

        public List<CredentialHostQuery> Queries { get; } = new();

        public Task<CredentialHostDecision> EvaluateAsync(CredentialHostQuery query, CancellationToken cancellationToken)
        {
            Queries.Add(query);
            return Task.FromResult(Decision);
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

    private static (BrokerDatabaseLoginSource Source, FakeBroker Broker, FakeHosts Hosts, FakeAudit Audit, CapturingLogger<BrokerDatabaseLoginSource> Log) Build(bool listed = true)
    {
        var broker = new FakeBroker();
        var hosts = new FakeHosts { Decision = listed ? ListedDecision() : CredentialHostDecision.Refuse(CredentialHostRefusal.HostNotListed) };
        var audit = new FakeAudit();
        var log = new CapturingLogger<BrokerDatabaseLoginSource>();
        return (new BrokerDatabaseLoginSource(broker, broker, hosts, audit, log), broker, hosts, audit, log);
    }

    private static CredentialHostDecision ListedDecision() => CredentialHostDecision.Allowed(Guid.NewGuid());

    private static DatabaseLoginRequest RunCall(string scope = "db-read", string server = "db1.example.test") =>
        new(Tenant, Guid.NewGuid(), Guid.NewGuid(), new DatabaseLoginPurpose.RunCall(Guid.NewGuid(), "node-1", Guid.NewGuid()), scope, server, 1433);

    private static DatabaseLoginRequest Job(DatabaseLoginPurpose purpose) => new(Tenant, Guid.NewGuid(), Guid.NewGuid(), purpose, null, "db1.example.test", 1433);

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

        Assert.Equal(RelationalErrorCodes.LoginRefused, result.RefusalCode);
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
        Assert.Equal(first.Login.CredentialVersion.Length, 16);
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

    /// <summary>W32: a server that is not on the scope's allowed-hosts list gets NO lease (the decision is made before the lease) and the audit says HostNotListed; a request with no server is refused too.</summary>
    [Fact]
    public async Task ServerNotListed_NoLease()
    {
        var (source, broker, hosts, audit, _) = Build(listed: false);

        var refused = await source.ResolveAsync(RunCall(server: "elsewhere.example.test"), default);
        var noServer = await source.ResolveAsync(new DatabaseLoginRequest(Tenant, Guid.NewGuid(), Guid.NewGuid(), new DatabaseLoginPurpose.RunCall(Guid.NewGuid(), "n", Guid.NewGuid()), "db-read"), default);

        Assert.Equal(RelationalErrorCodes.LoginRefused, refused.RefusalCode);
        Assert.Equal(RelationalErrorCodes.LoginRefused, noServer.RefusalCode);
        Assert.Empty(broker.RunRequests);
        Assert.Equal("HostNotListed", audit.Records[0].ReasonCode);
        Assert.Equal(CredentialHostPurpose.RunCall, Assert.Single(hosts.Queries).Purpose);
        Assert.Equal("Relational", hosts.Queries[0].TargetType);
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
