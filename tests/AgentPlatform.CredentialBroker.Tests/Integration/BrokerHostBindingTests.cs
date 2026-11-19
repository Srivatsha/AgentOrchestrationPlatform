// File: BrokerHostBindingTests.cs
// Controls W8 and W9 of the connection wizard threat model (docs/architecture/threat-models/connection-wizard.md 5.2): the Credential Broker decides, from rows it reads
// itself, whether a credential may be sent to the host of the connection revision it is for.
//   * W8 (probe lease): a Draft is leased a credential only on a BOUND scope's listed host; an Active revision on an unbound scope keeps today's behaviour, audited as
//     NoListLegacyAllow; an Active revision on an unlisted host of a bound scope is denied; the host comes from the revision row and a request that names one is ignored;
//     a method other than GET or HEAD is refused.
//   * W9 (run lease): the request names a ConnectionId; the Broker loads it in the TOKEN's tenant, requires the revision's pair to equal the requested scope and decides on the
//     revision's host. A bound scope with no connection is HostBindingRequired; a foreign or unknown connection is indistinguishable from a scope mismatch; an unbound scope
//     with no connection keeps the legacy behaviour.
// Everything runs over the REAL Broker host (WebApplicationFactory over Program: real authentication, the EF stores, the real CredentialHostPolicy over the real list tables of
// migration 0053, the shared audit writing audit.AuditEvents) against the real test database. Only the service-level NonGetMethod test uses a fake reader, because the table's
// CHECK constraint makes a non-GET method impossible to store.

namespace AgentPlatform.CredentialBroker.Tests.Integration;

using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

using AgentPlatform.CredentialBroker.Application.Interfaces;
using AgentPlatform.CredentialBroker.Application.Models;
using AgentPlatform.CredentialBroker.Application.Options;
using AgentPlatform.CredentialBroker.Application.Services;
using AgentPlatform.CredentialBroker.Domain.Enums;
using AgentPlatform.CredentialBroker.Domain.Exceptions;
using AgentPlatform.CredentialBroker.Domain.ValueObjects;
using AgentPlatform.CredentialBroker.Tests.Fakes;
using AgentPlatform.CredentialBroker.Tests.TestSupport;

using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging.Abstractions;

using Xunit;

/// <summary>Seeds allowed-host lists straight into the tables of migration 0053 (as the database owner, bypassing the app-role grants).</summary>
public static class HostBindingData
{
    private static readonly Guid Adder = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Approver = Guid.Parse("22222222-2222-2222-2222-222222222301");

    /// <summary>Binds a scope of a tenant and lists one host: the entry is added Pending and approved by a different user, which creates the binding (trigger).</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="scope">The scope (added to the platform catalog when missing).</param>
    /// <param name="host">The normalised host pattern.</param>
    /// <param name="port">The port.</param>
    public static async Task BindAsync(Guid tenantId, CredentialScope scope, string host, int port = 443)
    {
        await using var connection = await BrokerTestData.OpenAsync();
        await Exec(connection, "IF NOT EXISTS (SELECT 1 FROM registry.AllowedCredentialScopes WHERE TargetType = @TT AND ScopeName = @S) INSERT INTO registry.AllowedCredentialScopes (TargetType, ScopeName) VALUES (@TT, @S);", ("@TT", scope.TargetType), ("@S", scope.ScopeName));
        var entry = Guid.NewGuid();
        await Exec(connection, "INSERT INTO security.CredentialScopeAllowedHosts (EntryId, TenantId, TargetType, ScopeName, HostPattern, Port, IsWildcard, Status, AddedBy) VALUES (@E, @T, @TT, @S, @H, @P, 0, N'Pending', @A);",
            ("@E", entry), ("@T", tenantId), ("@TT", scope.TargetType), ("@S", scope.ScopeName), ("@H", host), ("@P", port), ("@A", Adder));
        await Exec(connection, "UPDATE security.CredentialScopeAllowedHosts SET Status = N'Active', ApprovedBy = @B, ApprovedAt = SYSUTCDATETIME() WHERE EntryId = @E;", ("@E", entry), ("@B", Approver));
    }

    /// <summary>Makes the connection of a seeded test point at its Active revision (the run lease reads Connections.ActiveRevisionId).</summary>
    /// <param name="testId">A seeded test whose revision is Active.</param>
    /// <returns>The connection id.</returns>
    public static async Task<Guid> ActivateConnectionAsync(Guid testId)
    {
        await using var connection = await BrokerTestData.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = @"UPDATE c SET ActiveRevisionId = t.RevisionId FROM connectors.Connections c JOIN connectors.ConnectionTests t ON t.ConnectionId = c.ConnectionId WHERE t.TestId = @I;
SELECT ConnectionId FROM connectors.ConnectionTests WHERE TestId = @I;";
        command.Parameters.AddWithValue("@I", testId);
        return (Guid)(await command.ExecuteScalarAsync())!;
    }

    /// <summary>Runs a statement with parameters on an open connection.</summary>
    private static async Task Exec(SqlConnection connection, string sql, params (string Name, object Value)[] parameters)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        await command.ExecuteNonQueryAsync();
    }
}

/// <summary>Hosts the Broker with a Development vault holding a probe secret for three tenants: one bound to example.test, one bound to another host, one with no list.</summary>
public sealed class HostBindingFixture : IAsyncLifetime
{
    /// <summary>The scope every test uses.</summary>
    public static readonly CredentialScope Scope = ProbeTestData.Scope;

    /// <summary>A tenant whose scope is bound with example.test:443 listed.</summary>
    public SeededRun Listed { get; private set; } = default!;

    /// <summary>A tenant whose scope is bound, but only to other.example.net:443.</summary>
    public SeededRun Unlisted { get; private set; } = default!;

    /// <summary>A tenant whose scope has no list at all.</summary>
    public SeededRun Unbound { get; private set; } = default!;

    /// <summary>The host.</summary>
    public WebApplicationFactory<Program> Factory { get; private set; } = default!;

    /// <summary>A client of the host.</summary>
    public HttpClient Client { get; private set; } = default!;

    /// <inheritdoc/>
    public async Task InitializeAsync()
    {
        Listed = await BrokerTestData.SeedRunAsync(500, "Running", Scope);
        Unlisted = await BrokerTestData.SeedRunAsync(500, "Running", Scope);
        Unbound = await BrokerTestData.SeedRunAsync(500, "Running", Scope);
        await HostBindingData.BindAsync(Listed.TenantId, Scope, "example.test");
        await HostBindingData.BindAsync(Unlisted.TenantId, Scope, "other.example.net");

        Factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            ServiceTokens.Configure(builder);
            builder.UseSetting("Secrets:Provider", "Development");
            foreach (var tenant in new[] { Listed, Unlisted, Unbound })
            {
                builder.UseSetting($"Secrets:Development:credentials/{tenant.TenantId:D}/{Scope.TargetType}/{Scope.ScopeName}", "{\"apiKey\":\"" + ProbeTestData.SecretMarker + "\"}");
            }

            builder.UseSetting("CredentialBrokerPolicy:ReaperInterval", "00:00:00");
        });
        Client = Factory.CreateClient();
    }

    /// <inheritdoc/>
    public Task DisposeAsync()
    {
        Client.Dispose();
        Factory.Dispose();
        return Task.CompletedTask;
    }
}

/// <summary>W8: host binding of the run-less probe lease, over the real host.</summary>
public sealed class BrokerProbeHostBindingTests : IClassFixture<HostBindingFixture>
{
    private readonly HostBindingFixture _f;

    /// <summary>Creates the class.</summary>
    /// <param name="fixture">The shared host and seed.</param>
    public BrokerProbeHostBindingTests(HostBindingFixture fixture) => _f = fixture;

    /// <summary>Mints a Runner service token for a tenant.</summary>
    private static string Token(Guid tenant) => ServiceTokens.Mint(new TokenSpec(tenant) { ClientId = "agent-runner" });

    /// <summary>Calls POST /credentials/probe as the Runner of a tenant.</summary>
    private async Task<HttpResponseMessage> ProbeAsync(Guid tenant, object body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/credentials/probe") { Content = JsonContent.Create(body) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token(tenant));
        return await _f.Client.SendAsync(request);
    }

    /// <summary>Reads the audit records of one connection test (event type, reason, revision state and host policy).</summary>
    private static async Task<List<(string EventType, string? Reason, string? RevisionState, string? HostPolicy)>> AuditAsync(Guid testId)
    {
        await using var connection = await BrokerTestData.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT EventType, ReasonCode, JSON_VALUE(Attributes, '$.revisionState'), JSON_VALUE(Attributes, '$.hostPolicy') FROM audit.AuditEvents WHERE JSON_VALUE(Attributes, '$.connectionTestId') = @I ORDER BY Sequence;";
        command.Parameters.AddWithValue("@I", testId.ToString("D"));
        var rows = new List<(string, string?, string?, string?)>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            rows.Add((reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2), reader.IsDBNull(3) ? null : reader.GetString(3)));
        }

        return rows;
    }

    /// <summary>A Draft whose host is on the bound scope's list is leased the credential (a second person approved that host); the grant is audited with revisionState Draft and hostPolicy Listed.</summary>
    [Fact]
    public async Task DraftOnListedHost_Granted()
    {
        var testId = await ProbeTestData.SeedTestAsync(_f.Listed.TenantId, revisionStatus: "Draft", baseUrl: "https://example.test/v1");

        var response = await ProbeAsync(_f.Listed.TenantId, new { connectionTestId = testId });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Single(await ProbeTestData.LeasesAsync(testId));
        var audit = Assert.Single(await AuditAsync(testId), a => a.EventType == "broker.probe.granted");
        Assert.Equal(("Draft", "Listed"), (audit.RevisionState, audit.HostPolicy));
    }

    /// <summary>A Draft whose host is NOT on the bound scope's list is denied: nothing is leased, the answer is the fixed host text, and the denial is audited with the refusal code.</summary>
    [Fact]
    public async Task DraftOnUnlistedHost_Denied()
    {
        var testId = await ProbeTestData.SeedTestAsync(_f.Unlisted.TenantId, revisionStatus: "Draft", baseUrl: "https://example.test/v1");

        var response = await ProbeAsync(_f.Unlisted.TenantId, new { connectionTestId = testId });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.DoesNotContain("example.test", await response.Content.ReadAsStringAsync());
        Assert.Empty(await ProbeTestData.LeasesAsync(testId));
        var audit = Assert.Single(await AuditAsync(testId), a => a.EventType == "broker.probe.denied");
        Assert.Equal(("HostNotAllowed", "Draft", "HostNotListed"), (audit.Reason, audit.RevisionState, audit.HostPolicy));
    }

    /// <summary>A Draft on a scope that has no list is denied (a Draft never gets a credential for an unbound scope): CC-F02's intent kept.</summary>
    [Fact]
    public async Task DraftOnUnboundScope_Denied()
    {
        var testId = await ProbeTestData.SeedTestAsync(_f.Unbound.TenantId, revisionStatus: "Draft");

        var response = await ProbeAsync(_f.Unbound.TenantId, new { connectionTestId = testId });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Empty(await ProbeTestData.LeasesAsync(testId));
        var audit = Assert.Single(await AuditAsync(testId), a => a.EventType == "broker.probe.denied");
        Assert.Equal(("HostNotAllowed", "NoListDraft"), (audit.Reason, audit.HostPolicy));
    }

    /// <summary>An Active revision on an unbound scope keeps today's behaviour and the grant says so: hostPolicy NoListLegacyAllow.</summary>
    [Fact]
    public async Task ActiveOnUnboundScope_GrantedLegacy_Audited()
    {
        var testId = await ProbeTestData.SeedTestAsync(_f.Unbound.TenantId, revisionStatus: "Active");

        var response = await ProbeAsync(_f.Unbound.TenantId, new { connectionTestId = testId });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var audit = Assert.Single(await AuditAsync(testId), a => a.EventType == "broker.probe.granted");
        Assert.Equal(("Active", "NoListLegacyAllow"), (audit.RevisionState, audit.HostPolicy));
    }

    /// <summary>
    /// WA-F02: an Active revision on an unbound scope gets NO credential for a TEST REQUEST or a SAMPLE REQUEST (new capabilities: a GET of a path with the live credential): the probe is denied
    /// HostNotAllowed with hostPolicy NoListNotPermitted and nothing is leased, so the Runner sends the test unauthenticated (NoAllowedHosts). Only the Reachability probe keeps the legacy no-list
    /// behaviour (the test above).
    /// </summary>
    /// <param name="kind">TestRequest or SampleRequest.</param>
    [Theory]
    [InlineData("TestRequest")]
    [InlineData("SampleRequest")]
    public async Task ActiveOnUnboundScope_TestAndSampleRequest_Denied(string kind)
    {
        var testId = await ProbeTestData.SeedTestAsync(_f.Unbound.TenantId, revisionStatus: "Active", kind: kind, requestMethod: "GET");

        var response = await ProbeAsync(_f.Unbound.TenantId, new { connectionTestId = testId });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Empty(await ProbeTestData.LeasesAsync(testId));
        var audit = Assert.Single(await AuditAsync(testId), a => a.EventType == "broker.probe.denied");
        Assert.Equal(("HostNotAllowed", "Active", "NoListNotPermitted"), (audit.Reason, audit.RevisionState, audit.HostPolicy));
    }

    /// <summary>WA-F02: once the scope is BOUND and the host listed, an Active test request is granted the credential like any other kind (the list decides).</summary>
    /// <param name="kind">TestRequest or SampleRequest.</param>
    [Theory]
    [InlineData("TestRequest")]
    [InlineData("SampleRequest")]
    public async Task ActiveOnListedHost_TestAndSampleRequest_Granted(string kind)
    {
        var testId = await ProbeTestData.SeedTestAsync(_f.Listed.TenantId, revisionStatus: "Active", baseUrl: "https://example.test/v1", kind: kind, requestMethod: "GET");

        var response = await ProbeAsync(_f.Listed.TenantId, new { connectionTestId = testId });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var audit = Assert.Single(await AuditAsync(testId), a => a.EventType == "broker.probe.granted");
        Assert.Equal(("Active", "Listed"), (audit.RevisionState, audit.HostPolicy));
    }

    /// <summary>An Active revision whose host is not on the BOUND scope's list is denied too: a list, once set, binds Active revisions as well.</summary>
    [Fact]
    public async Task ActiveOnUnlistedHostOfBoundScope_Denied()
    {
        var testId = await ProbeTestData.SeedTestAsync(_f.Unlisted.TenantId, revisionStatus: "Active", baseUrl: "https://example.test/v1");

        var response = await ProbeAsync(_f.Unlisted.TenantId, new { connectionTestId = testId });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Empty(await ProbeTestData.LeasesAsync(testId));
        Assert.Contains(await AuditAsync(testId), a => a is { EventType: "broker.probe.denied", Reason: "HostNotAllowed", HostPolicy: "HostNotListed" });
    }

    /// <summary>The host is the revision row's: a request body that names a listed host for an unlisted row is ignored (denied), and one that names an unlisted host for a listed row is ignored (granted).</summary>
    [Fact]
    public async Task HostFromRevisionRow_RequestIgnored()
    {
        var unlistedRow = await ProbeTestData.SeedTestAsync(_f.Unlisted.TenantId, revisionStatus: "Draft", baseUrl: "https://example.test/v1");
        var listedRow = await ProbeTestData.SeedTestAsync(_f.Listed.TenantId, revisionStatus: "Draft", baseUrl: "https://example.test/v1");

        var denied = await ProbeAsync(_f.Unlisted.TenantId, new { connectionTestId = unlistedRow, host = "other.example.net", baseUrl = "https://other.example.net/", url = "https://other.example.net/" });
        var granted = await ProbeAsync(_f.Listed.TenantId, new { connectionTestId = listedRow, host = "evil.example.org", baseUrl = "https://evil.example.org/", url = "https://evil.example.org/" });

        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.Equal(HttpStatusCode.OK, granted.StatusCode);
    }

    /// <summary>A probe lease for a method other than GET or HEAD, or an unknown kind, is refused (the table's CHECK makes it unstorable, so the service is tested with a fake reader): HostNotAllowed, nothing issued.</summary>
    [Theory]
    [InlineData("POST", "TestRequest")]
    [InlineData("DELETE", "Reachability")]
    [InlineData(null, "TestRequest")]
    [InlineData("GET", "Bogus")]
    public async Task NonGetMethod_Denied(string? method, string kind)
    {
        var tenant = new TenantId(Guid.NewGuid());
        var testId = Guid.NewGuid();
        var reader = new FixedReader(new ProbeTestSnapshot(testId, tenant.Value, "Running", "Active", "HttpApi", "probe-key", kind, method, "https://example.test/v1"));
        var backend = new FakeSecretBackend();
        var service = new ProbeCredentialBrokerService(
            reader, new FakeHostPolicy(), backend, new FakeLeaseStore(), new FakeTenantCredentialQuotaReader(), new FakeBrokerAuditTrail(), new CredentialBrokerPolicyOptions(), TimeProvider.System, NullLogger<ProbeCredentialBrokerService>.Instance);

        var denied = await Assert.ThrowsAsync<CredentialDeniedException>(() => service.RequestProbeAsync(new ProbeRequest(testId, new BrokerCaller("agent-runner", tenant))));

        Assert.Equal(CredentialDenyReason.HostNotAllowed, denied.Reason);
        Assert.Equal(0, backend.IssueCallCount);
    }

    private sealed class FixedReader : IProbeTestReader
    {
        private readonly ProbeTestSnapshot _snapshot;

        public FixedReader(ProbeTestSnapshot snapshot) => _snapshot = snapshot;

        /// <summary>Returns the fixed snapshot whatever the id.</summary>
        public Task<ProbeTestSnapshot?> FindAsync(Guid testId) => Task.FromResult<ProbeTestSnapshot?>(_snapshot);
    }
}

/// <summary>W9: host binding of the run lease (POST /credentials), over the real host.</summary>
public sealed class BrokerRunLeaseHostBindingTests : IClassFixture<HostBindingFixture>
{
    private readonly HostBindingFixture _f;

    /// <summary>Creates the class.</summary>
    /// <param name="fixture">The shared host and seed.</param>
    public BrokerRunLeaseHostBindingTests(HostBindingFixture fixture) => _f = fixture;

    private async Task<HttpResponseMessage> LeaseAsync(SeededRun run, Guid? connectionId, string scopeName = "probe-key")
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/credentials")
        {
            Content = JsonContent.Create(new { runId = run.RunId, targetType = "HttpApi", scopeName, connectionId }),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ServiceTokens.Mint(new TokenSpec(run.TenantId) { ClientId = "agent-runner" }));
        return await _f.Client.SendAsync(request);
    }

    private static async Task<Guid> ActiveConnectionAsync(Guid tenant, string baseUrl, CredentialScope? scope = null)
    {
        var testId = await ProbeTestData.SeedTestAsync(tenant, revisionStatus: "Active", baseUrl: baseUrl, scope: scope);
        return await HostBindingData.ActivateConnectionAsync(testId);
    }

    /// <summary>Reads the audit records of one run (event type, reason, host policy and connection id).</summary>
    private static async Task<List<(string EventType, string? Reason, string? HostPolicy, string? ConnectionId)>> AuditAsync(Guid runId)
    {
        await using var connection = await BrokerTestData.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT EventType, ReasonCode, JSON_VALUE(Attributes, '$.hostPolicy'), JSON_VALUE(Attributes, '$.connectionId') FROM audit.AuditEvents WHERE RunId = @R AND EventType LIKE 'broker.lease.%' ORDER BY Sequence;";
        command.Parameters.AddWithValue("@R", runId);
        var rows = new List<(string, string?, string?, string?)>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            rows.Add((reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2), reader.IsDBNull(3) ? null : reader.GetString(3)));
        }

        return rows;
    }

    /// <summary>The connection's Active revision is on the bound scope's list: the lease is granted and the grant is audited with the connection and hostPolicy Listed.</summary>
    [Fact]
    public async Task ActiveHostListed_Granted_AndAudited()
    {
        var connection = await ActiveConnectionAsync(_f.Listed.TenantId, "https://example.test/v1");

        var response = await LeaseAsync(_f.Listed, connection);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var audit = Assert.Single(await AuditAsync(_f.Listed.RunId), a => a.EventType == "broker.lease.granted");
        Assert.Equal(("Listed", connection.ToString("D")), (audit.HostPolicy, audit.ConnectionId));
    }

    /// <summary>A scope that has a list cannot be leased without naming the connection: HostBindingRequired, nothing issued.</summary>
    [Fact]
    public async Task BoundScope_WithoutConnection_Denied()
    {
        var run = await BrokerTestData.SeedAnotherRunAsync(_f.Listed, "Running");
        var seeded = _f.Listed with { RunId = run };

        var response = await LeaseAsync(seeded, null);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(0, await BrokerTestData.CountLeasesAsync(run));
        Assert.Contains(await AuditAsync(run), a => a is { EventType: "broker.lease.denied", Reason: "HostBindingRequired" });
    }

    /// <summary>The connection's Active revision carries another credential scope than the one requested: ConnectionScopeMismatch, nothing issued.</summary>
    [Fact]
    public async Task RevisionScopeMismatch_Denied()
    {
        var run = await BrokerTestData.SeedAnotherRunAsync(_f.Listed, "Running");
        var connection = await ActiveConnectionAsync(_f.Listed.TenantId, "https://example.test/v1", new CredentialScope("HttpApi", "some-other-scope"));

        var response = await LeaseAsync(_f.Listed with { RunId = run }, connection);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(0, await BrokerTestData.CountLeasesAsync(run));
        Assert.Contains(await AuditAsync(run), a => a is { EventType: "broker.lease.denied", Reason: "ConnectionScopeMismatch" });
    }

    /// <summary>The connection's Active revision points at a host that is not on the bound scope's list: HostNotAllowed, nothing issued, and the fixed text never names the host.</summary>
    [Fact]
    public async Task ActiveHostNotListed_Denied()
    {
        var run = await BrokerTestData.SeedAnotherRunAsync(_f.Unlisted, "Running");
        var connection = await ActiveConnectionAsync(_f.Unlisted.TenantId, "https://example.test/v1");

        var response = await LeaseAsync(_f.Unlisted with { RunId = run }, connection);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.DoesNotContain("example.test", await response.Content.ReadAsStringAsync());
        Assert.Equal(0, await BrokerTestData.CountLeasesAsync(run));
        Assert.Contains(await AuditAsync(run), a => a is { EventType: "broker.lease.denied", Reason: "HostNotAllowed", HostPolicy: "HostNotListed" });
    }

    /// <summary>A connection of ANOTHER tenant is denied exactly like a connection that does not exist (and like a scope mismatch): no oracle for foreign connection ids.</summary>
    [Fact]
    public async Task ForeignTenantConnection_DeniedAsNotFound()
    {
        var foreignConnection = await ActiveConnectionAsync(_f.Unlisted.TenantId, "https://example.test/v1");
        var runA = await BrokerTestData.SeedAnotherRunAsync(_f.Listed, "Running");
        var runB = await BrokerTestData.SeedAnotherRunAsync(_f.Listed, "Running");

        var foreign = await LeaseAsync(_f.Listed with { RunId = runA }, foreignConnection);
        var unknown = await LeaseAsync(_f.Listed with { RunId = runB }, Guid.NewGuid());

        Assert.Equal(HttpStatusCode.Forbidden, foreign.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, unknown.StatusCode);
        Assert.Equal(await unknown.Content.ReadAsStringAsync(), await foreign.Content.ReadAsStringAsync());
        Assert.Contains(await AuditAsync(runA), a => a is { EventType: "broker.lease.denied", Reason: "ConnectionScopeMismatch" });
    }

    /// <summary>A scope with no list and no connection in the request (the legacy toolkit.http path) is leased as before, audited as NoListLegacyAllow.</summary>
    [Fact]
    public async Task UnboundScope_NoConnection_LegacyAllowed()
    {
        var response = await LeaseAsync(_f.Unbound, null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var audit = Assert.Single(await AuditAsync(_f.Unbound.RunId), a => a.EventType == "broker.lease.granted");
        Assert.Equal("NoListLegacyAllow", audit.HostPolicy);
    }
}
