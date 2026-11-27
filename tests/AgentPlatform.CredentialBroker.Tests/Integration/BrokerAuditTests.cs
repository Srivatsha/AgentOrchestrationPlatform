// File: BrokerAuditTests.cs
// The Credential Broker host (WebApplicationFactory over the real Program: real authentication and authorization, real EF lease store, real shared audit
// component writing audit.AuditEvents on the test database) exercised over HTTP to prove the platform-audit claims of build-connector-credentials part 1b:
//   * a GRANT writes broker.lease.granted with every column populated as expected (caller, called side, token claims, TTLs, vault provider NAME, lease id),
//     and the row hashes;
//   * every CredentialDenyReason (RunNotFound included, which the legacy table cannot hold) writes broker.lease.denied with its reason; a backend failure
//     writes broker.lease.failed; revoke writes granted / already-revoked / denied (unknown and foreign) rows; the reaper writes broker.lease.reaped as the
//     system principal;
//   * every authentication failure writes broker.auth.failed with the right reason code (TokenMissing, TokenInvalid, TokenExpired, WrongAudience,
//     UserToken, PermissionMissing, AccountInactive, AccountUnknown), and an unauthenticated flood from one source is one row plus one summary row;
//   * X-Forwarded-For from an untrusted peer is ignored; from a configured trusted proxy it is recorded; the signed host claim is stored as REPORTED and
//     changes nothing about the decision;
//   * the event write is part of the decision: when the audit write of a grant fails no lease is issued and the backend lease and record are closed; when
//     a denial's (or an authentication failure's) audit write fails the denial is still returned;
//   * nothing secret lands in any audit column or attribute, in the structured audit log, or in the vault path of any row, even with secret-shaped values
//     in the vault.

namespace AgentPlatform.CredentialBroker.Tests.Integration;

using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

using AgentPlatform.Audit.Application;
using AgentPlatform.Audit.Domain;
using AgentPlatform.CredentialBroker.Application.Interfaces;
using AgentPlatform.CredentialBroker.Domain.ValueObjects;
using AgentPlatform.CredentialBroker.Tests.TestSupport;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

using Xunit;

/// <summary>Sets the connection's remote and local endpoints from test headers (TestServer has none), so address handling is exercised end to end.</summary>
internal sealed class TestPeerStartupFilter : IStartupFilter
{
    /// <inheritdoc/>
    public Action<Microsoft.AspNetCore.Builder.IApplicationBuilder> Configure(Action<Microsoft.AspNetCore.Builder.IApplicationBuilder> next) => app =>
    {
        app.Use(async (context, nextMiddleware) =>
        {
            if (context.Request.Headers.TryGetValue("X-Test-Peer", out var peer) && IPAddress.TryParse(peer.ToString(), out var address))
            {
                context.Connection.RemoteIpAddress = address;
                context.Connection.LocalIpAddress = IPAddress.Parse("127.0.0.1");
                context.Connection.LocalPort = 8443;
            }

            await nextMiddleware().ConfigureAwait(false);
        });
        next(app);
    };
}

/// <summary>Wraps the real audit writer so a test can make selected writes fail, as an audit store that is down.</summary>
internal sealed class SwitchableAuditWriter : IAuditWriter
{
    private readonly IAuditWriter _inner;

    /// <summary>Creates the wrapper.</summary>
    /// <param name="inner">The real writer.</param>
    public SwitchableAuditWriter(IAuditWriter inner) => _inner = inner;

    /// <summary>Gets or sets whether a broker.lease.granted write fails.</summary>
    public volatile bool FailGrants;

    /// <summary>Gets or sets whether every write fails.</summary>
    public volatile bool FailAll;

    /// <summary>Gets or sets whether a broker.probe.granted write fails.</summary>
    public volatile bool FailProbeGrants;

    /// <inheritdoc/>
    public Task AppendAsync(AuditEvent auditEvent, CancellationToken cancellationToken = default)
    {
        if (FailAll || (FailGrants && auditEvent.EventType == "broker.lease.granted") || (FailProbeGrants && auditEvent.EventType == "broker.probe.granted"))
        {
            throw new AuditWriteException(AuditWriteFailure.StoreFailure, "simulated audit store failure");
        }

        return _inner.AppendAsync(auditEvent, cancellationToken);
    }
}

/// <summary>Captures every structured log record of the AgentPlatform.Audit logger.</summary>
internal sealed class AuditLogCapture : ILoggerProvider
{
    private readonly System.Collections.Concurrent.ConcurrentQueue<string> _lines = new();

    /// <summary>Gets everything the audit logger emitted, as text (message and every property).</summary>
    public string AllText() => string.Join("\n", _lines.ToArray());

    /// <summary>Gets how many audit records were logged.</summary>
    public int Count => _lines.Count;

    /// <inheritdoc/>
    public ILogger CreateLogger(string categoryName) => categoryName == AuditRecordLogger.LoggerName ? new Capture(_lines) : Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;

    /// <inheritdoc/>
    public void Dispose()
    {
    }

    private sealed class Capture : ILogger
    {
        private readonly System.Collections.Concurrent.ConcurrentQueue<string> _lines;

        public Capture(System.Collections.Concurrent.ConcurrentQueue<string> lines) => _lines = lines;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            var props = state is IReadOnlyList<KeyValuePair<string, object?>> list ? string.Join(";", list.Select(p => $"{p.Key}={p.Value}")) : string.Empty;
            _lines.Enqueue(formatter(state, exception) + "|" + props);
        }
    }
}

/// <summary>Seeds tenants, runs and accounts, and hosts the Broker with secret-shaped vault values and the audit hooks attached.</summary>
public sealed class BrokerAuditFixture : IAsyncLifetime
{
    /// <summary>The scope every seeded run declares.</summary>
    public static readonly CredentialScope Scope = new("http-api", "payments-read");

    /// <summary>Marker substrings of the secret-shaped vault values; none may appear in any audit column, attribute or log.</summary>
    public static readonly string[] SecretMarkers = { "eyJhbGciOiJSUzI1NiJ9", "hunter2-Passw0rd", "BEGIN PRIVATE KEY", "ZXhhbXBsZS1zZWNyZXQtbWF0ZXJpYWw" };

    private const string VaultValueA = "{\"apiKey\":\"eyJhbGciOiJSUzI1NiJ9.eyJzZWNyZXQiOiJzdXBlciJ9.c2lnbmF0dXJl\",\"password\":\"hunter2-Passw0rd!\",\"pem\":\"-----BEGIN PRIVATE KEY-----ZXhhbXBsZS1zZWNyZXQtbWF0ZXJpYWw=-----END PRIVATE KEY-----\"}";

    /// <summary>When the fixture started (rows older than this belong to other tests).</summary>
    public DateTime StartedUtc { get; } = DateTime.UtcNow.AddSeconds(-2);

    /// <summary>Tenant A, a Running run and the declared scope; its vault value is secret-shaped.</summary>
    public SeededRun TenantA { get; private set; } = default!;

    /// <summary>Tenant B (same scope name, plain secret).</summary>
    public SeededRun TenantB { get; private set; } = default!;

    /// <summary>Tenant C: the vault holds no secret for it (a backend failure).</summary>
    public SeededRun TenantC { get; private set; } = default!;

    /// <summary>A tenant whose hourly quota is zero.</summary>
    public SeededRun QuotaZero { get; private set; } = default!;

    /// <summary>A Completed run of tenant A's workflow.</summary>
    public Guid CompletedRunId { get; private set; }

    /// <summary>An active account holding both permissions.</summary>
    public string BothClient { get; private set; } = string.Empty;

    /// <summary>An active account holding no permission.</summary>
    public string NoPermissionClient { get; private set; } = string.Empty;

    /// <summary>An inactive account holding both permissions.</summary>
    public string InactiveClient { get; private set; } = string.Empty;

    /// <summary>The audit log capture.</summary>
    internal AuditLogCapture AuditLog { get; } = new();

    /// <summary>The switchable audit writer.</summary>
    internal SwitchableAuditWriter Writer { get; private set; } = default!;

    /// <summary>The running host.</summary>
    public WebApplicationFactory<Program> Factory { get; private set; } = default!;

    /// <summary>A client for the host.</summary>
    public HttpClient Client { get; private set; } = default!;

    /// <inheritdoc/>
    public async Task InitializeAsync()
    {
        TenantA = await BrokerTestData.SeedRunAsync(500, "Running", Scope);
        TenantB = await BrokerTestData.SeedRunAsync(500, "Running", Scope);
        TenantC = await BrokerTestData.SeedRunAsync(500, "Running", Scope);
        QuotaZero = await BrokerTestData.SeedRunAsync(0, "Running", Scope);
        CompletedRunId = await BrokerTestData.SeedAnotherRunAsync(TenantA, "Completed");
        BothClient = await BrokerTestData.SeedServiceAccountAsync("audit-both", true, "svc.credentials.lease", "svc.credentials.revoke");
        NoPermissionClient = await BrokerTestData.SeedServiceAccountAsync("audit-no-permission", true);
        InactiveClient = await BrokerTestData.SeedServiceAccountAsync("audit-inactive", false, "svc.credentials.lease", "svc.credentials.revoke");

        var capture = AuditLog;
        Factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            ServiceTokens.Configure(builder);
            builder.UseSetting("Secrets:Provider", "Development");
            builder.UseSetting($"Secrets:Development:credentials/{TenantA.TenantId:D}/{Scope.TargetType}/{Scope.ScopeName}", VaultValueA);
            builder.UseSetting($"Secrets:Development:credentials/{TenantB.TenantId:D}/{Scope.TargetType}/{Scope.ScopeName}", "plain-b-value");
            builder.UseSetting($"Secrets:Development:credentials/{QuotaZero.TenantId:D}/{Scope.TargetType}/{Scope.ScopeName}", "plain-q-value");
            builder.UseSetting("CredentialBrokerPolicy:DefaultTtl", "00:05:00");
            builder.UseSetting("CredentialBrokerPolicy:MaxTtl", "00:10:00");
            builder.UseSetting("CredentialBrokerPolicy:ReaperInterval", "00:00:00");
            builder.UseSetting("Audit:TrustedProxies:0", "10.1.0.0/16");
            builder.UseSetting("Audit:CoalesceWindowSeconds", "1");
            builder.ConfigureServices(services =>
            {
                services.AddSingleton<IStartupFilter, TestPeerStartupFilter>();
                services.AddLogging(logging => logging.SetMinimumLevel(LogLevel.Trace).AddProvider(capture));

                // Replace the audit writer with the switchable wrapper around the real one (every consumer resolves IAuditWriter).
                services.Replace(ServiceDescriptor.Singleton<IAuditWriter>(sp =>
                    new SwitchableAuditWriter(ActivatorUtilities.CreateInstance<AuditWriter>(sp))));
            });
        });
        Client = Factory.CreateClient();
        Writer = (SwitchableAuditWriter)Factory.Services.GetRequiredService<IAuditWriter>();
    }

    /// <inheritdoc/>
    public Task DisposeAsync()
    {
        Client.Dispose();
        Factory.Dispose();
        return Task.CompletedTask;
    }
}

/// <summary>Platform-audit tests of the Credential Broker host.</summary>
[Collection(ReaperSweepCollection.Name)]
public sealed class BrokerAuditTests : IClassFixture<BrokerAuditFixture>
{
    private readonly BrokerAuditFixture _f;

    /// <summary>Creates the test class.</summary>
    /// <param name="fixture">The shared host and seed.</param>
    public BrokerAuditTests(BrokerAuditFixture fixture) => _f = fixture;

    private static string Peer() => $"172.{Random.Shared.Next(16, 31)}.{Random.Shared.Next(1, 250)}.{Random.Shared.Next(1, 250)}";

    private async Task<HttpResponseMessage> PostAsync(string path, object body, string? token, string? peer = null, string? forwardedFor = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
        request.Headers.UserAgent.ParseAdd("audit-test-agent/1");
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        request.Headers.Add("X-Test-Peer", peer ?? Peer());
        if (forwardedFor is not null)
        {
            request.Headers.Add("X-Forwarded-For", forwardedFor);
        }

        return await _f.Client.SendAsync(request);
    }

    private Task<HttpResponseMessage> LeaseAsync(string? token, Guid runId, int? ttl = null, string? scopeName = null, string? peer = null, string? forwardedFor = null) =>
        PostAsync("/credentials", new { runId, targetType = BrokerAuditFixture.Scope.TargetType, scopeName = scopeName ?? BrokerAuditFixture.Scope.ScopeName, requestedTtlSeconds = ttl }, token, peer, forwardedFor);

    private static string Token(Guid tenant, string clientId = "agent-runner", string? host = null) => ServiceTokens.Mint(new TokenSpec(tenant) { ClientId = clientId, Host = host });

    /// <summary>Reads audit rows (all columns by name) matching a WHERE clause, oldest first; the test database login reads past any filter.</summary>
    private static async Task<List<Dictionary<string, object?>>> RowsAsync(string where, params (string Name, object Value)[] parameters)
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString());
        await connection.OpenAsync();
        await using var command = new SqlCommand($"SELECT * FROM audit.AuditEvents WHERE {where} ORDER BY Sequence", connection);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        var rows = new List<Dictionary<string, object?>>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            var row = new Dictionary<string, object?>();
            for (var i = 0; i < reader.FieldCount; i++)
            {
                row[reader.GetName(i)] = reader.IsDBNull(i) ? null : reader.GetValue(i);
            }

            rows.Add(row);
        }

        return rows;
    }

    private static Task<List<Dictionary<string, object?>>> ByRunAsync(Guid runId, string eventType) =>
        RowsAsync("RunId = @r AND EventType = @t", ("@r", runId), ("@t", eventType));

    private static async Task<Dictionary<string, object?>> SingleByIpAsync(string ip, string reason)
    {
        for (var attempt = 0; attempt < 50; attempt++)
        {
            var rows = await RowsAsync("CallerIp = @ip AND EventType = 'broker.auth.failed' AND ReasonCode = @reason", ("@ip", ip), ("@reason", reason));
            if (rows.Count > 0)
            {
                return rows[0];
            }

            await Task.Delay(100);
        }

        throw new Xunit.Sdk.XunitException($"No broker.auth.failed row with reason {reason} for {ip}.");
    }

    // ---- granted ----

    /// <summary>A grant writes one broker.lease.granted row with every column as expected, and its hash verifies.</summary>
    [Fact]
    public async Task Granted_WritesTheFullRecord()
    {
        var token = Token(_f.TenantA.TenantId, host: "runner-box-7");
        var response = await LeaseAsync(token, _f.TenantA.RunId, ttl: 120, peer: "10.1.2.3", forwardedFor: "198.51.100.77");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var leaseId = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("leaseId").GetGuid();
        var jti = new JwtSecurityTokenHandler().ReadJwtToken(token).Id;

        var row = Assert.Single(await RowsAsync("LeaseId = @l AND EventType = 'broker.lease.granted'", ("@l", leaseId)));
        Assert.Equal("credentials", row["Category"]);
        Assert.Equal("Granted", row["Outcome"]);
        Assert.Null(row["ReasonCode"]);
        Assert.Equal(_f.TenantA.TenantId, row["TenantId"]);
        Assert.Equal(_f.TenantA.RunId, row["RunId"]);
        Assert.Equal("http-api", row["TargetType"]);
        Assert.Equal("http-api", row["TargetSystem"]);
        Assert.Equal("payments-read", row["ScopeName"]);
        Assert.Equal(120, row["RequestedTtlSeconds"]);
        Assert.Equal(120, row["GrantedTtlSeconds"]);
        Assert.Equal("Development", row["VaultProvider"]);
        Assert.NotNull(row["DurationMs"]);
        Assert.Equal("Service", row["PrincipalType"]);
        Assert.Equal("agent-runner", row["ClientId"]);
        Assert.NotNull(row["ServiceAccountId"]);
        Assert.Null(row["UserId"]);
        Assert.Equal(jti, row["TokenId"]);
        Assert.Equal("agentplatform-agent-runner", row["TokenIssuer"]);
        Assert.Equal("agentplatform-credential-broker", row["TokenAudience"]);
        Assert.Equal("10.1.2.3", row["CallerIp"]);
        Assert.Equal("198.51.100.77", row["ForwardedFor"]);
        Assert.Equal("runner-box-7", row["CallerHostReported"]);
        Assert.Equal("audit-test-agent/1", row["UserAgent"]);
        Assert.Equal(Environment.MachineName, row["CalledMachine"]);
        Assert.Equal(Environment.ProcessId, row["CalledProcessId"]);
        Assert.Equal("credential-broker", row["CalledService"]);
        Assert.False(string.IsNullOrWhiteSpace((string?)row["CalledServiceVersion"]));
        Assert.Equal("http://127.0.0.1:8443/credentials", row["CalledEndpoint"]);
        Assert.False(string.IsNullOrWhiteSpace((string?)row["CorrelationId"]));
        // build-connection-wizard: a run lease with no connection on a scope with no list is audited with the host policy it was granted under.
        Assert.Equal("{\"hostPolicy\":\"Unbound\"}", row["Attributes"]);
        Assert.Equal(32, ((byte[])row["Hash"]!).Length);

        var sequence = (long)row["Sequence"]!;
        var verifier = _f.Factory.Services.GetRequiredService<IAuditVerifier>();
        Assert.True((await verifier.VerifyAsync(new AuditVerifyRange(sequence, sequence))).Ok);
    }

    /// <summary>The host claim is optional and never changes the decision: no claim and an arbitrary claim both lease; only the claim's text is recorded, as reported.</summary>
    [Fact]
    public async Task HostClaim_IsRecordedAsReported_AndNeverTrusted()
    {
        var without = await LeaseAsync(Token(_f.TenantB.TenantId), _f.TenantB.RunId);
        var spoofed = await LeaseAsync(Token(_f.TenantB.TenantId, host: "definitely-not-my-machine.example"), _f.TenantB.RunId);
        Assert.Equal(HttpStatusCode.OK, without.StatusCode);
        Assert.Equal(HttpStatusCode.OK, spoofed.StatusCode);
        var ids = new[] { without, spoofed };
        var hosts = new List<object?>();
        foreach (var r in ids)
        {
            var id = (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("leaseId").GetGuid();
            hosts.Add(Assert.Single(await RowsAsync("LeaseId = @l AND EventType = 'broker.lease.granted'", ("@l", id)))["CallerHostReported"]);
        }

        Assert.Null(hosts[0]);
        Assert.Equal("definitely-not-my-machine.example", hosts[1]);
    }

    // ---- denied ----

    /// <summary>Every deny reason writes a broker.lease.denied row with its reason, the run id (no foreign key) and the caller; the response is the usual 403.</summary>
    [Theory]
    [InlineData("RunNotFound")]
    [InlineData("RunNotActive")]
    [InlineData("ScopeNotAuthorized")]
    [InlineData("QuotaExceeded")]
    [InlineData("TenantMismatch")]
    public async Task EveryDenyReason_IsAudited(string reason)
    {
        var (token, runId, scope) = reason switch
        {
            "RunNotFound" => (Token(_f.TenantA.TenantId), Guid.NewGuid(), (string?)null),
            "RunNotActive" => (Token(_f.TenantA.TenantId), _f.CompletedRunId, null),
            "ScopeNotAuthorized" => (Token(_f.TenantA.TenantId), _f.TenantA.RunId, "undeclared-scope-" + Guid.NewGuid().ToString("N")[..8]),
            "QuotaExceeded" => (Token(_f.QuotaZero.TenantId), _f.QuotaZero.RunId, null),
            _ => (Token(_f.TenantB.TenantId), _f.TenantA.RunId, null),
        };

        var response = await LeaseAsync(token, runId, scopeName: scope);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var row = Assert.Single(await ByRunAsync(runId, "broker.lease.denied"), r => (string?)r["ReasonCode"] == reason);
        Assert.Equal("Denied", row["Outcome"]);
        Assert.Equal("agent-runner", row["ClientId"]);
        Assert.Equal("Service", row["PrincipalType"]);
        Assert.Equal("http-api", row["TargetType"]);
        Assert.Null(row["LeaseId"]);
    }

    /// <summary>
    /// A login that is not in the vault (the backend's own not-found, after every policy check; revision 3, SE-R05) writes broker.lease.denied with outcome Denied and reason LoginNotInVault, before the 403,
    /// and no granted row. (Every other backend failure still writes broker.lease.failed, BackendFailed; see CredentialBrokerServiceTests.)
    /// </summary>
    [Fact]
    public async Task MissingLogin_IsAuditedAsDenied_LoginNotInVault()
    {
        var response = await LeaseAsync(Token(_f.TenantC.TenantId), _f.TenantC.RunId);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var row = Assert.Single(await ByRunAsync(_f.TenantC.RunId, "broker.lease.denied"));
        Assert.Equal(("Denied", "LoginNotInVault"), ((string?)row["Outcome"], (string?)row["ReasonCode"]));
        Assert.Empty(await ByRunAsync(_f.TenantC.RunId, "broker.lease.failed"));
        Assert.Empty(await ByRunAsync(_f.TenantC.RunId, "broker.lease.granted"));
    }

    // ---- revoke ----

    /// <summary>Revoke writes a granted row, a repeat writes AlreadyRevoked, and an unknown or foreign lease writes a denied row (the HTTP answer stays one 404).</summary>
    [Fact]
    public async Task Revoke_IsAudited_ForGrantedRepeatedUnknownAndForeign()
    {
        var token = Token(_f.TenantA.TenantId);
        var lease = (await (await LeaseAsync(token, _f.TenantA.RunId)).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("leaseId").GetGuid();

        Assert.Equal(HttpStatusCode.NoContent, (await PostAsync("/credentials/revoke", new { leaseId = lease }, token)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await PostAsync("/credentials/revoke", new { leaseId = lease }, token)).StatusCode);
        var revoked = await RowsAsync("LeaseId = @l AND EventType = 'broker.lease.revoked'", ("@l", lease));
        Assert.Equal(new[] { "Revoked", "AlreadyRevoked" }, revoked.Select(r => (string?)r["ReasonCode"]).ToArray());
        Assert.All(revoked, r => Assert.Equal("Granted", r["Outcome"]));

        var unknown = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.NotFound, (await PostAsync("/credentials/revoke", new { leaseId = unknown }, token)).StatusCode);
        var unknownRow = Assert.Single(await RowsAsync("LeaseId = @l AND EventType = 'broker.lease.revoke-denied'", ("@l", unknown)));
        Assert.Equal(("Denied", "LeaseNotFound"), ((string?)unknownRow["Outcome"], (string?)unknownRow["ReasonCode"]));

        var foreignToken = Token(_f.TenantB.TenantId);
        Assert.Equal(HttpStatusCode.NotFound, (await PostAsync("/credentials/revoke", new { leaseId = lease }, foreignToken)).StatusCode);
        var foreign = (await RowsAsync("LeaseId = @l AND EventType = 'broker.lease.revoke-denied'", ("@l", lease))).Single();
        Assert.Equal("LeaseNotOwned", foreign["ReasonCode"]);
        Assert.Equal(_f.TenantB.TenantId, foreign["TenantId"]);
    }

    /// <summary>The reaper's closing of an expired lease is audited as the system principal of this process.</summary>
    [Fact]
    public async Task Reaper_IsAudited_AsTheSystemPrincipal()
    {
        var token = Token(_f.TenantB.TenantId);
        var lease = (await (await LeaseAsync(token, _f.TenantB.RunId, ttl: 1)).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("leaseId").GetGuid();

        // Poll (up to 20 s) until the one-second lease has expired and a sweep has audited its closing, instead of a fixed sleep.
        var reaped = new List<Dictionary<string, object?>>();
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (reaped.Count == 0 && DateTime.UtcNow < deadline)
        {
            await Task.Delay(250);
            using var scope = _f.Factory.Services.CreateScope();
            await scope.ServiceProvider.GetRequiredService<ILeaseReaper>().ReapExpiredAsync(5_000);
            reaped = await RowsAsync("LeaseId = @l AND EventType = 'broker.lease.reaped'", ("@l", lease));
        }

        var row = Assert.Single(reaped);
        Assert.Equal("Granted", row["Outcome"]);
        Assert.Equal("Expired", row["ReasonCode"]);
        Assert.Equal("Service", row["PrincipalType"]);
        Assert.Equal("system:credential-broker", row["ClientId"]);
        Assert.Equal(_f.TenantB.TenantId, row["TenantId"]);
        Assert.Equal(Environment.MachineName, row["CalledMachine"]);
        Assert.Null(row["CallerIp"]);
        Assert.Null(row["TokenId"]);
    }

    // ---- authentication failures ----

    /// <summary>Every authentication failure writes broker.auth.failed with the right reason code, the source address and (when a token validated) the identity.</summary>
    [Theory]
    [InlineData("TokenMissing")]
    [InlineData("TokenInvalid-garbage")]
    [InlineData("TokenInvalid-foreign-key")]
    [InlineData("TokenExpired")]
    [InlineData("WrongAudience")]
    [InlineData("UserToken")]
    [InlineData("PermissionMissing")]
    [InlineData("AccountInactive")]
    [InlineData("AccountUnknown")]
    public async Task EveryAuthenticationFailure_IsAudited(string kind)
    {
        var tenant = _f.TenantA.TenantId;
        var peer = Peer();
        var (token, reason, principal, client) = kind switch
        {
            "TokenMissing" => ((string?)null, "TokenMissing", "Anonymous", (string?)null),
            "TokenInvalid-garbage" => ("aaa.bbb.ccc", "TokenInvalid", "Anonymous", null),
            "TokenInvalid-foreign-key" => (ServiceTokens.Mint(new TokenSpec(tenant) { ForeignKey = true }), "TokenInvalid", "Anonymous", null),
            "TokenExpired" => (ServiceTokens.Mint(new TokenSpec(tenant) { NotBefore = DateTime.UtcNow.AddMinutes(-10) }), "TokenExpired", "Anonymous", null),
            "WrongAudience" => (ServiceTokens.Mint(new TokenSpec(tenant) { Audience = "agentplatform-platform-api-internal" }), "WrongAudience", "Anonymous", null),
            "UserToken" => (ServiceTokens.Mint(new TokenSpec(tenant) { Algorithm = "HS256", Issuer = "dev-issuer", Audience = "dev-audience", TokenUse = "user" }), "UserToken", "Anonymous", null),
            "PermissionMissing" => (Token(tenant, _f.NoPermissionClient), "PermissionMissing", "Service", _f.NoPermissionClient),
            "AccountInactive" => (Token(tenant, _f.InactiveClient), "AccountInactive", "Service", _f.InactiveClient),
            _ => (Token(tenant, "ghost-" + Guid.NewGuid().ToString("N")[..8]), "AccountUnknown", "Service", null),
        };

        var response = await LeaseAsync(token, _f.TenantA.RunId, peer: peer);

        Assert.Equal(token is null || principal == "Anonymous" ? HttpStatusCode.Unauthorized : HttpStatusCode.Forbidden, response.StatusCode);
        var row = await SingleByIpAsync(peer, reason);
        Assert.Equal("credentials", row["Category"]);
        Assert.Equal("Denied", row["Outcome"]);
        Assert.Equal(principal, row["PrincipalType"]);
        if (client is not null)
        {
            Assert.Equal(client, row["ClientId"]);
        }

        Assert.Equal(peer, row["CallerIp"]);
        Assert.Equal("{\"method\":\"POST\",\"path\":\"/credentials\"}", row["Attributes"]);
        Assert.Equal("audit-test-agent/1", row["UserAgent"]);
        Assert.Equal("credential-broker", row["CalledService"]);
        if (principal == "Anonymous")
        {
            Assert.Null(row["TokenId"]);
            Assert.Null(row["CallerHostReported"]);
        }
    }

    /// <summary>A permission refusal of a known account still records which service account it was.</summary>
    [Fact]
    public async Task PermissionRefusal_NamesTheServiceAccount()
    {
        var peer = Peer();
        await LeaseAsync(Token(_f.TenantA.TenantId, _f.NoPermissionClient), _f.TenantA.RunId, peer: peer);
        var row = await SingleByIpAsync(peer, "PermissionMissing");
        Assert.Equal(_f.NoPermissionClient, row["ClientId"]);
        Assert.NotNull(row["TokenId"]);
    }

    /// <summary>A flood from one source is ONE row plus ONE summary row carrying the suppressed count; the unauthenticated requests are all still refused.</summary>
    [Fact]
    public async Task AuthenticationFailureFlood_IsCoalesced()
    {
        var peer = Peer();
        for (var i = 0; i < 30; i++)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await LeaseAsync(null, _f.TenantA.RunId, peer: peer)).StatusCode);
        }

        var first = await RowsAsync("CallerIp = @ip AND EventType = 'broker.auth.failed'", ("@ip", peer));
        Assert.Single(first);

        // The window is one second; the flush service (or this call) writes the summary row.
        await Task.Delay(1500);
        var coalescer = _f.Factory.Services.GetRequiredService<IAuditCoalescingWriter>();
        List<Dictionary<string, object?>> rows = new();
        for (var attempt = 0; attempt < 40 && rows.Count < 2; attempt++)
        {
            await coalescer.FlushAsync();
            rows = await RowsAsync("CallerIp = @ip AND EventType = 'broker.auth.failed'", ("@ip", peer));
            await Task.Delay(100);
        }

        Assert.Equal(2, rows.Count);
        Assert.Contains("\"suppressedCount\":29", (string)rows[1]["Attributes"]!, StringComparison.Ordinal);
    }

    // ---- addresses ----

    /// <summary>X-Forwarded-For from an untrusted peer is ignored; from a configured trusted proxy the right-most untrusted hop is recorded.</summary>
    [Fact]
    public async Task ForwardedFor_IsHonouredOnlyThroughATrustedProxy()
    {
        var untrusted = Peer();
        await LeaseAsync(null, _f.TenantA.RunId, peer: untrusted, forwardedFor: "198.51.100.200, 6.6.6.6");
        var spoofed = await SingleByIpAsync(untrusted, "TokenMissing");
        Assert.Equal(untrusted, spoofed["CallerIp"]);
        Assert.Null(spoofed["ForwardedFor"]);

        var proxy = "10.1." + Random.Shared.Next(1, 250) + "." + Random.Shared.Next(1, 250);
        await LeaseAsync(null, _f.TenantA.RunId, peer: proxy, forwardedFor: "6.6.6.6, 198.51.100.201");
        var trusted = await SingleByIpAsync(proxy, "TokenMissing");
        Assert.Equal(proxy, trusted["CallerIp"]);
        Assert.Equal("198.51.100.201", trusted["ForwardedFor"]);
    }

    // ---- the event write is part of the decision ----

    /// <summary>When the audit write of a grant fails no lease is issued (503), the lease record is closed (revoked), and the failure is recorded as failed.</summary>
    [Fact]
    public async Task GrantWhoseAuditWriteFails_IsNotIssued()
    {
        var run = await BrokerTestData.SeedAnotherRunAsync(_f.TenantB, "Running");
        _f.Writer.FailGrants = true;
        try
        {
            var response = await LeaseAsync(Token(_f.TenantB.TenantId), run);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            var text = await response.Content.ReadAsStringAsync();
            Assert.DoesNotContain("plain-b-value", text, StringComparison.Ordinal);
        }
        finally
        {
            _f.Writer.FailGrants = false;
        }

        Assert.Empty(await ByRunAsync(run, "broker.lease.granted"));
        var failed = Assert.Single(await ByRunAsync(run, "broker.lease.failed"));
        Assert.Equal("AuditWriteFailed", failed["ReasonCode"]);

        await using var connection = await BrokerTestData.OpenAsync();
        await using var command = new SqlCommand("SELECT COUNT(*) AS Total, SUM(CASE WHEN RevokedAt IS NULL THEN 1 ELSE 0 END) AS OpenLeases FROM security.CredentialLeases WHERE RunId = @r", connection);
        command.Parameters.AddWithValue("@r", run);
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        Assert.Equal(1, reader.GetInt32(0));
        Assert.Equal(0, reader.IsDBNull(1) ? 0 : reader.GetInt32(1));
    }

    /// <summary>When the audit write of a denial or an authentication failure fails, the denial is still returned.</summary>
    [Fact]
    public async Task DenialWhoseAuditWriteFails_IsStillReturned()
    {
        _f.Writer.FailAll = true;
        try
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await LeaseAsync(Token(_f.TenantA.TenantId), _f.TenantA.RunId, scopeName: "undeclared-" + Guid.NewGuid().ToString("N")[..8])).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await LeaseAsync(null, _f.TenantA.RunId)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await LeaseAsync(Token(_f.TenantA.TenantId, _f.NoPermissionClient), _f.TenantA.RunId)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await PostAsync("/credentials/revoke", new { leaseId = Guid.NewGuid() }, Token(_f.TenantA.TenantId))).StatusCode);
        }
        finally
        {
            _f.Writer.FailAll = false;
        }
    }

    // ---- no secrets ----

    /// <summary>
    /// With secret-shaped values in the vault, a full run (lease, revoke, denials, failures, authentication failures) leaves none of them, nor the vault path,
    /// nor any token in any column or attribute of any audit row written since the host started, nor in the structured audit log.
    /// </summary>
    [Fact]
    public async Task NoSecretEntersAnyAuditRowOrLog()
    {
        var token = Token(_f.TenantA.TenantId, host: "runner-box-9");
        var leaseResponse = await LeaseAsync(token, _f.TenantA.RunId);
        Assert.Equal(HttpStatusCode.OK, leaseResponse.StatusCode);
        var body = await leaseResponse.Content.ReadAsStringAsync();
        Assert.Contains("hunter2-Passw0rd", body, StringComparison.Ordinal);   // the caller gets the value ...
        var leaseId = JsonDocument.Parse(body).RootElement.GetProperty("leaseId").GetGuid();
        await PostAsync("/credentials/revoke", new { leaseId }, token);
        await LeaseAsync(token, Guid.NewGuid());
        await LeaseAsync(Token(_f.TenantC.TenantId), _f.TenantC.RunId);
        await LeaseAsync(null, _f.TenantA.RunId);
        await LeaseAsync("not.a.jwt", _f.TenantA.RunId);

        var rows = await RowsAsync("OccurredAtUtc >= @since", ("@since", _f.StartedUtc));
        Assert.True(rows.Count >= 6);
        var allText = string.Join("\n", rows.Select(r => string.Join("|", r.Select(c => c.Value is byte[] b ? Convert.ToHexString(b) : c.Value?.ToString()))));
        foreach (var marker in BrokerAuditFixture.SecretMarkers)
        {
            Assert.DoesNotContain(marker, allText, StringComparison.Ordinal);
            Assert.DoesNotContain(marker, _f.AuditLog.AllText(), StringComparison.Ordinal);
        }

        Assert.DoesNotContain("credentials/" + _f.TenantA.TenantId.ToString("D"), allText, StringComparison.OrdinalIgnoreCase);   // no vault path
        Assert.DoesNotContain(token, allText, StringComparison.Ordinal);
        Assert.DoesNotContain(token, _f.AuditLog.AllText(), StringComparison.Ordinal);
        Assert.True(_f.AuditLog.Count >= 6, "the structured audit log must have seen the records");
    }
}


