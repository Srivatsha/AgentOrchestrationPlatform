// File: BrokerHostBindingTests.cs
// The destination binding of the Credential Broker (owner decision 2026-11-20, which supersedes controls W8 and W9 of the connection wizard threat model; Security Architect decisions D1 and
// D2): the Broker decides, from rows it reads itself, that a credential goes only to the destination of the connection revision it is for.
//   * Probe lease: an Active revision is leased for its own destination (the response's approvedServer/approvedPort); a Draft only after submission, for its own destination, and only when it is
//     one of the scope's bound destinations (every destination ever approved for the scope, archived connections included, SE-D01) or the scope has none; the destination comes from the
//     revision row and a request that names one is ignored; a method other than GET or HEAD is refused.
//   * Run lease: also a Browser connection (its start URL's destination) and a shared scope (each connection its own destination).
//   * Run lease: the request names a ConnectionId; the Broker loads it in the TOKEN's tenant, requires the revision's pair to equal the requested scope and decides on the revision's own
//     destination. A scope used by a connection revision (and every Relational, Mailbox or Browser scope) with no connection is HostBindingRequired; a foreign or unknown connection is
//     indistinguishable from a scope mismatch; an unreferenced scope with no connection keeps the plain behaviour.
// Everything runs over the REAL Broker host (WebApplicationFactory over Program: real authentication, the EF stores, the real CredentialHostPolicy over the real revision tables, the shared
// audit writing audit.AuditEvents) against the real test database. Only the service-level NonGetMethod test uses a fake reader, because the table's CHECK constraint makes a non-GET method
// impossible to store.

namespace AgentPlatform.CredentialBroker.Tests.Integration;

using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;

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

/// <summary>Seed helpers of the destination binding tests (raw SQL as the database owner).</summary>
public static class HostBindingData
{
    private static readonly Guid Maker = Guid.Parse("22222222-2222-2222-2222-222222222222");

    /// <summary>Makes sure a scope exists in the platform catalog (registry.AllowedCredentialScopes). There is no host to bind any more: the destination comes from the connection revision.</summary>
    /// <param name="scope">The scope (added when missing).</param>
    /// <remarks>Steps: insert under UPDLOCK/HOLDLOCK when missing, so two fixtures initialising in parallel cannot both insert the same new scope (a duplicate key failed a fixture once).</remarks>
    public static async Task EnsureCatalogScopeAsync(CredentialScope scope)
    {
        await using var connection = await BrokerTestData.OpenAsync();
        await Exec(connection, @"INSERT INTO registry.AllowedCredentialScopes (TargetType, ScopeName)
SELECT @TT, @S WHERE NOT EXISTS (SELECT 1 FROM registry.AllowedCredentialScopes WITH (UPDLOCK, HOLDLOCK) WHERE TargetType = @TT AND ScopeName = @S);",
            ("@TT", scope.TargetType), ("@S", scope.ScopeName));
    }

    /// <summary>Puts the Draft revision of a seeded test to a second person: inserts the Pending submission (a later save supersedes it by trigger).</summary>
    /// <param name="testId">A seeded test whose revision is a Draft.</param>
    public static async Task SubmitAsync(Guid testId)
    {
        await using var connection = await BrokerTestData.OpenAsync();
        await Exec(connection, @"INSERT INTO connectors.ConnectionSubmissions (TenantId, ConnectionId, RevisionId, ManifestSha256, RevisionSha256, SubmittedBy)
SELECT t.TenantId, t.ConnectionId, t.RevisionId, REPLICATE('a', 64), REPLICATE('b', 64), @U FROM connectors.ConnectionTests t WHERE t.TestId = @I;", ("@I", testId), ("@U", Maker));
    }

    /// <summary>Archives the connection of a seeded test (as the dev maker).</summary>
    /// <param name="testId">A seeded test.</param>
    public static async Task ArchiveConnectionAsync(Guid testId)
    {
        await using var connection = await BrokerTestData.OpenAsync();
        await Exec(connection, "UPDATE c SET ArchivedAt = SYSUTCDATETIME(), ArchivedBy = @U FROM connectors.Connections c JOIN connectors.ConnectionTests t ON t.ConnectionId = c.ConnectionId WHERE t.TestId = @I;", ("@I", testId), ("@U", Maker));
    }

    /// <summary>Makes the connection of a seeded test point at its Active revision (the run lease reads Connections.ActiveRevisionId).</summary>
    /// <param name="testId">A seeded test whose revision is Active.</param>
    /// <returns>The connection id.</returns>
    public static async Task<Guid> ActivateConnectionAsync(Guid testId)
    {
        // build-project-connections D4: a run lease for a connection needs an approved link of the run's project; these runs are outside a project, so the connection gets the NULL-project link
        // carrying its own Active pair (exactly what the carry-over migration would have made).
        var connectionId = await ActivateConnectionWithoutLinkAsync(testId);
        await LinkTestData.LinkActiveConnectionAsync(connectionId, null);
        return connectionId;
    }

    /// <summary>Makes the connection of a seeded test point at its Active revision and creates NO link (the link tests then seed exactly the links they need).</summary>
    /// <param name="testId">A seeded test whose revision is Active.</param>
    /// <returns>The connection id.</returns>
    public static async Task<Guid> ActivateConnectionWithoutLinkAsync(Guid testId)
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

/// <summary>
/// Hosts the Broker with a Development vault holding a probe secret for four tenants: one for Active revisions, one kept free of any approved revision for the Draft grant tests, one whose scope
/// an Active connection already uses, and a plain one. The Active tenant also has a Browser scope secret.
/// </summary>
public sealed class HostBindingFixture : IAsyncLifetime
{
    /// <summary>The scope every test uses.</summary>
    public static readonly CredentialScope Scope = ProbeTestData.Scope;

    /// <summary>The Browser scope of the browser connection tests (secret held for <see cref="Fresh"/> only).</summary>
    public static readonly CredentialScope BrowserScope = new("Browser", "bind-browser-site");

    /// <summary>
    /// The tenant of the ACTIVE-revision tests. Tests seed Active revisions on its default scope at several destinations, and every ever-activated revision binds the scope (SE-D01), so a
    /// Draft on this tenant's default scope is NOT on a fresh scope: Draft grant tests must use <see cref="DraftOnly"/> (QA-D10).
    /// </summary>
    public SeededRun Fresh { get; private set; } = default!;

    /// <summary>
    /// The tenant of the Draft GRANT tests. Its default scope must NEVER get an Active or Superseded revision (nor an earlier open submission at another destination): any of them would bind the
    /// scope (SE-D01, SE-D02) and turn a fresh-scope grant into ScopeBoundElsewhere (QA-D10).
    /// </summary>
    public SeededRun DraftOnly { get; private set; } = default!;

    /// <summary>A tenant whose scope an Active connection already binds to approved.example.test:443.</summary>
    public SeededRun Shared { get; private set; } = default!;

    /// <summary>The Active connection of <see cref="Shared"/>.</summary>
    public Guid SharedConnection { get; private set; }

    /// <summary>A tenant with no connection (a plain credential asset read).</summary>
    public SeededRun Plain { get; private set; } = default!;

    /// <summary>The host.</summary>
    public WebApplicationFactory<Program> Factory { get; private set; } = default!;

    /// <summary>A client of the host.</summary>
    public HttpClient Client { get; private set; } = default!;

    /// <inheritdoc/>
    public async Task InitializeAsync()
    {
        Fresh = await BrokerTestData.SeedRunAsync(500, "Running", Scope, BrowserScope);
        await HostBindingData.EnsureCatalogScopeAsync(BrowserScope);
        DraftOnly = await BrokerTestData.SeedRunAsync(500, "Running", Scope);
        Shared = await BrokerTestData.SeedRunAsync(500, "Running", Scope);
        Plain = await BrokerTestData.SeedRunAsync(500, "Running", Scope);
        var approved = await ProbeTestData.SeedTestAsync(Shared.TenantId, revisionStatus: "Active", baseUrl: "https://approved.example.test/v1");
        SharedConnection = await HostBindingData.ActivateConnectionAsync(approved);

        Factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            ServiceTokens.Configure(builder);
            builder.UseSetting("Secrets:Provider", "Development");
            foreach (var tenant in new[] { Fresh, DraftOnly, Shared, Plain })
            {
                builder.UseSetting($"Secrets:Development:credentials/{tenant.TenantId:D}/{Scope.TargetType}/{Scope.ScopeName}", "{\"apiKey\":\"" + ProbeTestData.SecretMarker + "\"}");
            }

            builder.UseSetting($"Secrets:Development:credentials/{Fresh.TenantId:D}/{BrowserScope.TargetType}/{BrowserScope.ScopeName}", "{\"username\":\"u\",\"password\":\"" + ProbeTestData.SecretMarker + "\"}");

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

/// <summary>Destination binding of the run-less probe lease, over the real host.</summary>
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

    /// <summary>An Active revision is leased for its own destination whatever the kind (reachability, test request, sample request); the grant is audited with revisionState Active and hostPolicy Bound.</summary>
    /// <param name="kind">The test kind.</param>
    [Theory]
    [InlineData("Reachability")]
    [InlineData("TestRequest")]
    [InlineData("SampleRequest")]
    public async Task ActiveRevision_Granted_Bound(string kind)
    {
        var testId = await ProbeTestData.SeedTestAsync(_f.Fresh.TenantId, revisionStatus: "Active", baseUrl: "https://own.example.test/v1", kind: kind, requestMethod: kind == "Reachability" ? null : "GET");

        var response = await ProbeAsync(_f.Fresh.TenantId, new { connectionTestId = testId });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(("own.example.test", 443), await ApprovedAsync(response));
        Assert.Single(await ProbeTestData.LeasesAsync(testId));
        var audit = Assert.Single(await AuditAsync(testId), a => a.EventType == "broker.probe.granted");
        Assert.Equal(("Active", "Bound"), (audit.RevisionState, audit.HostPolicy));
    }

    /// <summary>Reads approvedServer and approvedPort of a lease response.</summary>
    private static async Task<(string? Server, int? Port)> ApprovedAsync(HttpResponseMessage response)
    {
        using var body = System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var server = body.RootElement.TryGetProperty("approvedServer", out var s) && s.ValueKind == System.Text.Json.JsonValueKind.String ? s.GetString() : null;
        int? port = body.RootElement.TryGetProperty("approvedPort", out var p) && p.ValueKind == System.Text.Json.JsonValueKind.Number ? p.GetInt32() : null;
        return (server, port);
    }

    /// <summary>D1: a Draft that was not submitted is denied NotSubmitted: nothing is leased, the answer is the fixed host text and the denial is audited with the refusal code.</summary>
    [Fact]
    public async Task DraftBeforeSubmission_Denied_NotSubmitted()
    {
        var testId = await ProbeTestData.SeedTestAsync(_f.Fresh.TenantId, revisionStatus: "Draft", baseUrl: "https://draft.example.test/v1");

        var response = await ProbeAsync(_f.Fresh.TenantId, new { connectionTestId = testId });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.DoesNotContain("draft.example.test", await response.Content.ReadAsStringAsync());
        Assert.Empty(await ProbeTestData.LeasesAsync(testId));
        var audit = Assert.Single(await AuditAsync(testId), a => a.EventType == "broker.probe.denied");
        Assert.Equal(("HostNotAllowed", "Draft", "NotSubmitted"), (audit.Reason, audit.RevisionState, audit.HostPolicy));
    }

    /// <summary>D1: a submitted Draft on a scope nothing binds (no approved revision, no earlier claim) is leased for its own destination (a fresh scope can be tested before its first approval); the grant says Draft and Bound.</summary>
    [Fact]
    public async Task SubmittedDraft_FreshScope_Granted()
    {
        var testId = await ProbeTestData.SeedTestAsync(_f.DraftOnly.TenantId, revisionStatus: "Draft", baseUrl: "https://draft.example.test/v1");
        await HostBindingData.SubmitAsync(testId);

        var response = await ProbeAsync(_f.DraftOnly.TenantId, new { connectionTestId = testId });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(("draft.example.test", 443), await ApprovedAsync(response));
        var audit = Assert.Single(await AuditAsync(testId), a => a.EventType == "broker.probe.granted");
        Assert.Equal(("Draft", "Bound"), (audit.RevisionState, audit.HostPolicy));
    }

    /// <summary>D1: a submitted Draft that names another destination while an Active revision of the tenant binds the scope to approved.example.test is denied ScopeBoundElsewhere; nothing is leased (reachability without a credential is the Runner's, not a lease).</summary>
    [Fact]
    public async Task SubmittedDraft_ChangedDestination_DeniedWhileActiveBindsTheScope()
    {
        var testId = await ProbeTestData.SeedTestAsync(_f.Shared.TenantId, revisionStatus: "Draft", baseUrl: "https://changed.example.test/v1");
        await HostBindingData.SubmitAsync(testId);

        var response = await ProbeAsync(_f.Shared.TenantId, new { connectionTestId = testId });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Empty(await ProbeTestData.LeasesAsync(testId));
        var audit = Assert.Single(await AuditAsync(testId), a => a.EventType == "broker.probe.denied");
        Assert.Equal(("HostNotAllowed", "Draft", "ScopeBoundElsewhere"), (audit.Reason, audit.RevisionState, audit.HostPolicy));
    }

    /// <summary>Option 2: an UNSUBMITTED Draft at exactly the destination an Active revision of the scope is approved for is leased for its Test; the grant is audited ApprovedDestination. A case or form variant of the host still matches through the normaliser.</summary>
    [Theory]
    [InlineData("https://approved.example.test/v1")]
    [InlineData("https://Approved.Example.TEST/v1")]
    public async Task UnsubmittedDraft_AtApprovedDestination_Granted_AuditedApprovedDestination(string baseUrl)
    {
        var testId = await ProbeTestData.SeedTestAsync(_f.Shared.TenantId, revisionStatus: "Draft", baseUrl: baseUrl);

        var response = await ProbeAsync(_f.Shared.TenantId, new { connectionTestId = testId });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(("approved.example.test", 443), await ApprovedAsync(response));
        var audit = Assert.Single(await AuditAsync(testId), a => a.EventType == "broker.probe.granted");
        Assert.Equal(("Draft", "ApprovedDestination"), (audit.RevisionState, audit.HostPolicy));
        Assert.Equal("false", await SubmittedAttributeAsync(testId));
    }

    /// <summary>Option 2 audit: the same grant for a Draft that WAS submitted says submitted true (the fact is the revision's real state, not a constant).</summary>
    [Fact]
    public async Task SubmittedDraft_AtApprovedDestination_AuditsSubmittedTrue()
    {
        var testId = await ProbeTestData.SeedTestAsync(_f.Shared.TenantId, revisionStatus: "Draft", baseUrl: "https://approved.example.test/v1");
        await HostBindingData.SubmitAsync(testId);

        var response = await ProbeAsync(_f.Shared.TenantId, new { connectionTestId = testId });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var audit = Assert.Single(await AuditAsync(testId), a => a.EventType == "broker.probe.granted");
        Assert.Equal(("Draft", "ApprovedDestination"), (audit.RevisionState, audit.HostPolicy));
        Assert.Equal("true", await SubmittedAttributeAsync(testId));
    }

    /// <summary>Reads the submitted attribute of the probe grant of one connection test (JSON text true or false), or null when absent.</summary>
    private static async Task<string?> SubmittedAttributeAsync(Guid testId)
    {
        await using var connection = await BrokerTestData.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT JSON_VALUE(Attributes, '$.submitted') FROM audit.AuditEvents WHERE EventType = 'broker.probe.granted' AND JSON_VALUE(Attributes, '$.connectionTestId') = @I;";
        command.Parameters.AddWithValue("@I", testId.ToString("D"));
        var value = await command.ExecuteScalarAsync();
        return value is null or DBNull ? null : (string)value;
    }

    /// <summary>Option 2 is exact: an unsubmitted Draft at another port or another server of an ever-approved scope is still refused NotSubmitted, and once submitted it is refused ScopeBoundElsewhere (the earliest-claim rule does not apply to an approved scope).</summary>
    [Theory]
    [InlineData("https://approved.example.test:8443/v1")]
    [InlineData("https://other.example.test/v1")]
    public async Task UnsubmittedDraft_AtAnotherDestination_StillRefused(string baseUrl)
    {
        var testId = await ProbeTestData.SeedTestAsync(_f.Shared.TenantId, revisionStatus: "Draft", baseUrl: baseUrl);

        var response = await ProbeAsync(_f.Shared.TenantId, new { connectionTestId = testId });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Empty(await ProbeTestData.LeasesAsync(testId));
        var audit = Assert.Single(await AuditAsync(testId), a => a.EventType == "broker.probe.denied");
        Assert.Equal(("HostNotAllowed", "Draft", "NotSubmitted"), (audit.Reason, audit.RevisionState, audit.HostPolicy));
    }

    /// <summary>The destination is the revision row's: a request body that names another host is ignored (the grant is for the row's own destination, and a mismatching body cannot widen it).</summary>
    [Fact]
    public async Task DestinationFromRevisionRow_RequestIgnored()
    {
        var ownRow = await ProbeTestData.SeedTestAsync(_f.Fresh.TenantId, revisionStatus: "Active", baseUrl: "https://own.example.test/v1");
        var draftRow = await ProbeTestData.SeedTestAsync(_f.Fresh.TenantId, revisionStatus: "Draft", baseUrl: "https://draft.example.test/v1");

        var granted = await ProbeAsync(_f.Fresh.TenantId, new { connectionTestId = ownRow, host = "evil.example.org", baseUrl = "https://evil.example.org/", url = "https://evil.example.org/" });
        var denied = await ProbeAsync(_f.Fresh.TenantId, new { connectionTestId = draftRow, host = "own.example.test", baseUrl = "https://own.example.test/", url = "https://own.example.test/" });

        Assert.Equal(HttpStatusCode.OK, granted.StatusCode);
        var approved = await ApprovedAsync(granted);
        Assert.Equal(("own.example.test", 443), approved);
        Assert.NotEqual("evil.example.org", approved.Server);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
    }

    /// <summary>SE-D01 twin: archiving the Active connection does not free its scope. A submitted Draft of another connection on the same scope at another host is denied ScopeBoundElsewhere: 403, nothing leased.</summary>
    [Fact]
    public async Task ArchivedActiveConnection_SubmittedDraftElsewhere_DeniedScopeBoundElsewhere()
    {
        var tenant = await BrokerTestData.SeedRunAsync(500, "Running", HostBindingFixture.Scope);
        var approved = await ProbeTestData.SeedTestAsync(tenant.TenantId, revisionStatus: "Active", baseUrl: "https://erp.corp.example.test/v1");
        await HostBindingData.ActivateConnectionAsync(approved);
        await HostBindingData.ArchiveConnectionAsync(approved);
        var testId = await ProbeTestData.SeedTestAsync(tenant.TenantId, revisionStatus: "Draft", baseUrl: "https://attacker.example.test/v1");
        await HostBindingData.SubmitAsync(testId);

        var response = await ProbeAsync(tenant.TenantId, new { connectionTestId = testId });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Empty(await ProbeTestData.LeasesAsync(testId));
        var audit = Assert.Single(await AuditAsync(testId), a => a.EventType == "broker.probe.denied");
        Assert.Equal(("HostNotAllowed", "Draft", "ScopeBoundElsewhere"), (audit.Reason, audit.RevisionState, audit.HostPolicy));
    }

    /// <summary>SE-D09 scenario A twin: on an APPROVED scope (Active at erp), two makers' submitted Drafts at evil are both denied ScopeBoundElsewhere (the first claim never makes the second deliverable): 403, nothing leased.</summary>
    [Fact]
    public async Task ApprovedScope_TwoSubmittedDraftsAtEvil_BothDeniedScopeBoundElsewhere()
    {
        var tenant = await BrokerTestData.SeedRunAsync(500, "Running", HostBindingFixture.Scope);
        var approved = await ProbeTestData.SeedTestAsync(tenant.TenantId, revisionStatus: "Active", baseUrl: "https://erp.corp.example.test/v1");
        await HostBindingData.ActivateConnectionAsync(approved);
        var first = await ProbeTestData.SeedTestAsync(tenant.TenantId, revisionStatus: "Draft", baseUrl: "https://evil.example.test/v1");
        await HostBindingData.SubmitAsync(first);
        var second = await ProbeTestData.SeedTestAsync(tenant.TenantId, revisionStatus: "Draft", baseUrl: "https://evil.example.test/v1");
        await HostBindingData.SubmitAsync(second);

        foreach (var testId in new[] { first, second })
        {
            var response = await ProbeAsync(tenant.TenantId, new { connectionTestId = testId });

            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            Assert.Empty(await ProbeTestData.LeasesAsync(testId));
            var audit = Assert.Single(await AuditAsync(testId), a => a.EventType == "broker.probe.denied");
            Assert.Equal(("HostNotAllowed", "Draft", "ScopeBoundElsewhere"), (audit.Reason, audit.RevisionState, audit.HostPolicy));
        }
    }

    /// <summary>A probe lease for a method other than GET or HEAD, or an unknown kind, is refused (the table's CHECK makes it unstorable, so the service is tested with a fake reader): HostNotAllowed, nothing issued.</summary>
    /// <param name="method">The method.</param>
    /// <param name="kind">The kind.</param>
    [Theory]
    [InlineData("POST", "TestRequest")]
    [InlineData("DELETE", "Reachability")]
    [InlineData(null, "TestRequest")]
    [InlineData("GET", "Bogus")]
    public async Task NonGetMethod_Denied(string? method, string kind)
    {
        var tenant = new TenantId(Guid.NewGuid());
        var testId = Guid.NewGuid();
        var reader = new FixedReader(new ProbeTestSnapshot(testId, tenant.Value, "Running", "Active", "HttpApi", "probe-key", kind, method, "https://example.test/v1", Guid.NewGuid()));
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

/// <summary>Destination binding of the run lease (POST /credentials), over the real host.</summary>
public sealed class BrokerRunLeaseHostBindingTests : IClassFixture<HostBindingFixture>
{
    private readonly HostBindingFixture _f;

    /// <summary>Creates the class.</summary>
    /// <param name="fixture">The shared host and seed.</param>
    public BrokerRunLeaseHostBindingTests(HostBindingFixture fixture) => _f = fixture;

    private async Task<HttpResponseMessage> LeaseAsync(SeededRun run, Guid? connectionId, string scopeName = "probe-key", string targetType = "HttpApi")
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/credentials")
        {
            Content = JsonContent.Create(new { runId = run.RunId, targetType, scopeName, connectionId }),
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

    /// <summary>The connection's Active revision is leased for its own destination: the grant is audited with the connection and hostPolicy Bound.</summary>
    [Fact]
    public async Task ActiveConnection_Granted_AndAudited()
    {
        var run = await BrokerTestData.SeedAnotherRunAsync(_f.Shared, "Running");

        var response = await LeaseAsync(_f.Shared with { RunId = run }, _f.SharedConnection);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var audit = Assert.Single(await AuditAsync(run), a => a.EventType == "broker.lease.granted");
        Assert.Equal(("Bound", _f.SharedConnection.ToString("D")), (audit.HostPolicy, audit.ConnectionId));
    }

    /// <summary>D2: a scope that a connection revision of the tenant references cannot be leased without naming the connection: HostBindingRequired, nothing issued.</summary>
    [Fact]
    public async Task ReferencedScope_WithoutConnection_Denied()
    {
        var run = await BrokerTestData.SeedAnotherRunAsync(_f.Shared, "Running");

        var response = await LeaseAsync(_f.Shared with { RunId = run }, null);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(0, await BrokerTestData.CountLeasesAsync(run));
        Assert.Contains(await AuditAsync(run), a => a is { EventType: "broker.lease.denied", Reason: "HostBindingRequired", HostPolicy: "ConnectionRequired" });
    }

    /// <summary>D2: a Mailbox or Browser scope (like a Relational one) is never leased without a connection, even when no revision references it.</summary>
    /// <param name="targetType">Mailbox or Browser.</param>
    [Theory]
    [InlineData("Mailbox")]
    [InlineData("Browser")]
    public async Task MailboxAndBrowserScopes_WithoutConnection_Denied(string targetType)
    {
        var scope = new CredentialScope(targetType, "bind-test-" + targetType.ToLowerInvariant());
        var seeded = await BrokerTestData.SeedRunAsync(500, "Running", scope);

        var response = await LeaseAsync(seeded, null, scope.ScopeName, targetType);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(0, await BrokerTestData.CountLeasesAsync(seeded.RunId));
        Assert.Contains(await AuditAsync(seeded.RunId), a => a is { EventType: "broker.lease.denied", Reason: "HostBindingRequired" });
    }

    /// <summary>The connection's Active revision carries another credential scope than the one requested: ConnectionScopeMismatch, nothing issued.</summary>
    [Fact]
    public async Task RevisionScopeMismatch_Denied()
    {
        var run = await BrokerTestData.SeedAnotherRunAsync(_f.Fresh, "Running");
        var connection = await ActiveConnectionAsync(_f.Fresh.TenantId, "https://example.test/v1", new CredentialScope("HttpApi", "some-other-scope"));

        var response = await LeaseAsync(_f.Fresh with { RunId = run }, connection);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(0, await BrokerTestData.CountLeasesAsync(run));
        Assert.Contains(await AuditAsync(run), a => a is { EventType: "broker.lease.denied", Reason: "ConnectionScopeMismatch" });
    }

    /// <summary>A connection of ANOTHER tenant is denied exactly like a connection that does not exist (and like a scope mismatch): no oracle for foreign connection ids.</summary>
    [Fact]
    public async Task ForeignTenantConnection_DeniedAsNotFound()
    {
        var runA = await BrokerTestData.SeedAnotherRunAsync(_f.Fresh, "Running");
        var runB = await BrokerTestData.SeedAnotherRunAsync(_f.Fresh, "Running");

        var foreign = await LeaseAsync(_f.Fresh with { RunId = runA }, _f.SharedConnection);
        var unknown = await LeaseAsync(_f.Fresh with { RunId = runB }, Guid.NewGuid());

        Assert.Equal(HttpStatusCode.Forbidden, foreign.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, unknown.StatusCode);
        Assert.Equal(await unknown.Content.ReadAsStringAsync(), await foreign.Content.ReadAsStringAsync());
        Assert.Contains(await AuditAsync(runA), a => a is { EventType: "broker.lease.denied", Reason: "ConnectionScopeMismatch" });
    }

    /// <summary>Reads approvedServer and approvedPort of a lease response.</summary>
    private static async Task<(string? Server, int? Port)> ApprovedAsync(HttpResponseMessage response)
    {
        using var body = System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var server = body.RootElement.TryGetProperty("approvedServer", out var s) && s.ValueKind == System.Text.Json.JsonValueKind.String ? s.GetString() : null;
        int? port = body.RootElement.TryGetProperty("approvedPort", out var p) && p.ValueKind == System.Text.Json.JsonValueKind.Number ? p.GetInt32() : null;
        return (server, port);
    }

    /// <summary>QA-D05: a Browser connection's Active revision is leased for the destination of its start URL (https://portal.example.test/login is portal.example.test:443), audited Bound.</summary>
    [Fact]
    public async Task BrowserConnection_Granted_ForItsStartUrlDestination()
    {
        var run = await BrokerTestData.SeedAnotherRunAsync(_f.Fresh, "Running");
        var connection = await ActiveConnectionAsync(_f.Fresh.TenantId, "https://portal.example.test/login", HostBindingFixture.BrowserScope);

        var response = await LeaseAsync(_f.Fresh with { RunId = run }, connection, HostBindingFixture.BrowserScope.ScopeName, HostBindingFixture.BrowserScope.TargetType);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(("portal.example.test", 443), await ApprovedAsync(response));
        var audit = Assert.Single(await AuditAsync(run), a => a.EventType == "broker.lease.granted");
        Assert.Equal(("Bound", connection.ToString("D")), (audit.HostPolicy, audit.ConnectionId));
    }

    /// <summary>QA-D05 twin: the browser connection's revision carries another Browser scope than the one requested: ConnectionScopeMismatch, nothing issued.</summary>
    [Fact]
    public async Task BrowserConnection_ScopeMismatch_Denied()
    {
        var run = await BrokerTestData.SeedAnotherRunAsync(_f.Fresh, "Running");
        var connection = await ActiveConnectionAsync(_f.Fresh.TenantId, "https://portal.example.test/login", new CredentialScope("Browser", "some-other-portal"));

        var response = await LeaseAsync(_f.Fresh with { RunId = run }, connection, HostBindingFixture.BrowserScope.ScopeName, HostBindingFixture.BrowserScope.TargetType);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(0, await BrokerTestData.CountLeasesAsync(run));
        Assert.Contains(await AuditAsync(run), a => a is { EventType: "broker.lease.denied", Reason: "ConnectionScopeMismatch" });
    }

    /// <summary>QA-D06: two Active connections share one scope at different destinations; each lease is approved for its own connection's destination only.</summary>
    [Fact]
    public async Task SharedScope_TwoConnections_EachLeasedItsOwnDestination()
    {
        var runA = await BrokerTestData.SeedAnotherRunAsync(_f.Fresh, "Running");
        var runB = await BrokerTestData.SeedAnotherRunAsync(_f.Fresh, "Running");
        var connectionA = await ActiveConnectionAsync(_f.Fresh.TenantId, "https://shared-a.example.test/v1");
        var connectionB = await ActiveConnectionAsync(_f.Fresh.TenantId, "https://shared-b.example.test:8443/v1");

        var a = await LeaseAsync(_f.Fresh with { RunId = runA }, connectionA);
        var b = await LeaseAsync(_f.Fresh with { RunId = runB }, connectionB);

        Assert.Equal(HttpStatusCode.OK, a.StatusCode);
        Assert.Equal(HttpStatusCode.OK, b.StatusCode);
        Assert.Equal(("shared-a.example.test", 443), await ApprovedAsync(a));
        Assert.Equal(("shared-b.example.test", 8443), await ApprovedAsync(b));
        Assert.Contains(await AuditAsync(runA), x => x is { EventType: "broker.lease.granted", HostPolicy: "Bound" } && x.ConnectionId == connectionA.ToString("D"));
        Assert.Contains(await AuditAsync(runB), x => x is { EventType: "broker.lease.granted", HostPolicy: "Bound" } && x.ConnectionId == connectionB.ToString("D"));
    }

    /// <summary>A scope no connection revision references, with no connection in the request (a plain credential asset read), is leased as before, audited as Unbound.</summary>
    [Fact]
    public async Task UnreferencedScope_NoConnection_Allowed()
    {
        var response = await LeaseAsync(_f.Plain, null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var audit = Assert.Single(await AuditAsync(_f.Plain.RunId), a => a.EventType == "broker.lease.granted");
        Assert.Equal("Unbound", audit.HostPolicy);
    }
}
