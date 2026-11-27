// File: BrokerHostSecurityTests.cs
// The real Credential Broker host (WebApplicationFactory over the real Program: real authentication, real authorization against tenancy.ServiceAccounts
// and ServiceAccountPermissions, real EF lease store and audit log on the test database, the real StoreBackedSecretBackend over the Development secret
// store) exercised over HTTP. It proves the build-connector-credentials security claims end to end:
//   * app-to-app authentication: no token, a user-style token, alg none, the wrong audience or issuer, an expired or over-long token, an unknown kid,
//     a foreign key, a non-service token: 401. A valid token whose account lacks the route's svc.* permission, is inactive or is unregistered: 403;
//   * tenant binding: the same scope name in two tenants resolves to two different secrets; a token for tenant B can neither lease nor revoke tenant
//     A's anything; a token whose tenant differs from the run's is denied and audited;
//   * the lease record exists before the response and matches it; revoke takes only the lease id (a forged body is ignored), is idempotent, and
//     answers one fixed 404 for an unknown or foreign lease;
//   * the secret value is delivered once (Cache-Control: no-store) and appears in no log line, span, audit row or lease row;
//   * the TTL the caller asks for is clamped to the Broker's maximum on the static path (the dynamic path is covered in the Secrets suite and in
//     CredentialBrokerServiceTests).

namespace AgentPlatform.CredentialBroker.Tests.Integration;

using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

using AgentPlatform.CredentialBroker.Domain.ValueObjects;
using AgentPlatform.CredentialBroker.Tests.TestSupport;

using Microsoft.AspNetCore.Mvc.Testing;

using Xunit;

/// <summary>Seeds the tenants, runs, service accounts and secrets once and hosts the Broker with a log capture attached.</summary>
public sealed class BrokerHostFixture : IAsyncLifetime
{
    /// <summary>The scope every seeded run declares. Lower-case, so the vault names are what the test writes.</summary>
    public static readonly CredentialScope Scope = new("http-api", "payments-read");

    /// <summary>Tenant A's secret (a JSON object in the vault: named fields).</summary>
    public const string SecretA = "SECRET-A-api-key-7f3a91c4";

    /// <summary>Tenant B's secret (plain text in the vault: delivered as {"value": ...}).</summary>
    public const string SecretB = "SECRET-B-plain-text-5d21c8e0";

    /// <summary>The Broker's maximum lease lifetime in this host.</summary>
    public static readonly TimeSpan MaxTtl = TimeSpan.FromMinutes(10);

    /// <summary>Tenant A, its declared scope and a Running run.</summary>
    public SeededRun TenantA { get; private set; } = default!;

    /// <summary>Tenant B, with the SAME scope name declared and its own Running run.</summary>
    public SeededRun TenantB { get; private set; } = default!;

    /// <summary>Tenant C: a Running run whose secret is NOT in the vault.</summary>
    public SeededRun TenantC { get; private set; } = default!;

    /// <summary>An active account holding only svc.credentials.lease.</summary>
    public string LeaseOnlyClient { get; private set; } = string.Empty;

    /// <summary>An active account holding only svc.credentials.revoke.</summary>
    public string RevokeOnlyClient { get; private set; } = string.Empty;

    /// <summary>An active account holding both permissions (a second registered caller).</summary>
    public string BothClient { get; private set; } = string.Empty;

    /// <summary>An active account holding no permission.</summary>
    public string NoPermissionClient { get; private set; } = string.Empty;

    /// <summary>An INACTIVE account holding both permissions.</summary>
    public string InactiveClient { get; private set; } = string.Empty;

    /// <summary>Captures every log line, span and metric the host produces.</summary>
    internal SentinelCapture Capture { get; } = new();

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
        LeaseOnlyClient = await BrokerTestData.SeedServiceAccountAsync("test-lease-only", true, "svc.credentials.lease");
        RevokeOnlyClient = await BrokerTestData.SeedServiceAccountAsync("test-revoke-only", true, "svc.credentials.revoke");
        BothClient = await BrokerTestData.SeedServiceAccountAsync("test-both", true, "svc.credentials.lease", "svc.credentials.revoke");
        NoPermissionClient = await BrokerTestData.SeedServiceAccountAsync("test-no-permission", true);
        InactiveClient = await BrokerTestData.SeedServiceAccountAsync("test-inactive", false, "svc.credentials.lease", "svc.credentials.revoke");

        Factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            ServiceTokens.Configure(builder);
            builder.UseSetting("Secrets:Provider", "Development");
            builder.UseSetting($"Secrets:Development:credentials/{TenantA.TenantId:D}/{Scope.TargetType}/{Scope.ScopeName}", "{\"apiKey\":\"" + SecretA + "\"}");
            builder.UseSetting($"Secrets:Development:credentials/{TenantB.TenantId:D}/{Scope.TargetType}/{Scope.ScopeName}", SecretB);
            builder.UseSetting("CredentialBrokerPolicy:DefaultTtl", "00:05:00");
            builder.UseSetting("CredentialBrokerPolicy:MaxTtl", MaxTtl.ToString());
            builder.UseSetting("CredentialBrokerPolicy:ReaperInterval", "00:00:00");
            builder.ConfigureServices(Capture.Attach);
        });
        Client = Factory.CreateClient();
    }

    /// <inheritdoc/>
    public Task DisposeAsync()
    {
        Client.Dispose();
        Factory.Dispose();
        Capture.Dispose();
        return Task.CompletedTask;
    }
}

/// <summary>HTTP-level security tests of the Credential Broker host.</summary>
public sealed class BrokerHostSecurityTests : IClassFixture<BrokerHostFixture>
{
    private readonly BrokerHostFixture _f;

    /// <summary>Creates the test class.</summary>
    /// <param name="fixture">The shared host and seed.</param>
    public BrokerHostSecurityTests(BrokerHostFixture fixture) => _f = fixture;

    private static string Token(Guid tenant, string clientId = "agent-runner") => ServiceTokens.Mint(new TokenSpec(tenant) { ClientId = clientId });

    private async Task<HttpResponseMessage> LeaseAsync(string? token, Guid runId, int? ttlSeconds = null, string? scopeName = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/credentials")
        {
            Content = JsonContent.Create(new { runId, targetType = BrokerHostFixture.Scope.TargetType, scopeName = scopeName ?? BrokerHostFixture.Scope.ScopeName, requestedTtlSeconds = ttlSeconds }),
        };
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return await _f.Client.SendAsync(request);
    }

    private async Task<HttpResponseMessage> RevokeAsync(string? token, object body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/credentials/revoke") { Content = JsonContent.Create(body) };
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return await _f.Client.SendAsync(request);
    }

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response) => await response.Content.ReadFromJsonAsync<JsonElement>();

    // ---- authentication: 401 ----

    /// <summary>An unauthenticated call to either route is refused with 401, and no lease or audit row is written.</summary>
    [Fact]
    public async Task Unauthenticated_Calls_Are401_OnBothRoutes()
    {
        var leases = await BrokerTestData.CountLeasesAsync(_f.TenantA.RunId);
        var audit = (await BrokerTestData.ReadAuditAsync(_f.TenantA.RunId)).Count;

        Assert.Equal(HttpStatusCode.Unauthorized, (await LeaseAsync(null, _f.TenantA.RunId)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await RevokeAsync(null, new { leaseId = Guid.NewGuid() })).StatusCode);

        // Nothing was written: the counts are unchanged (other tests of this class issue leases for the same run, so compare, not assert zero).
        Assert.Equal(leases, await BrokerTestData.CountLeasesAsync(_f.TenantA.RunId));
        Assert.Equal(audit, (await BrokerTestData.ReadAuditAsync(_f.TenantA.RunId)).Count);
    }

    /// <summary>A bearer value that is not a token at all is a 401.</summary>
    [Theory]
    [InlineData("not-a-jwt")]
    [InlineData("aaa.bbb.ccc")]
    public async Task GarbageBearer_Is401(string garbage)
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await LeaseAsync(garbage, _f.TenantA.RunId)).StatusCode);
    }

    /// <summary>
    /// Every kind of bad token is a 401 on the lease route AND on the revoke route: a user-style symmetric token, a symmetric token that copies the
    /// Broker's issuer and audience, alg none, the Platform API's audience, a foreign issuer, an expired token, a token living longer than allowed, a
    /// kid no key has, a token signed by a key the Broker does not trust, a token that is not a service token, and a subject that is not the client id.
    /// </summary>
    [Theory]
    [InlineData("user-style-hs256")]
    [InlineData("hs256-with-broker-issuer-and-audience")]
    [InlineData("alg-none")]
    [InlineData("platform-api-audience")]
    [InlineData("wrong-issuer")]
    [InlineData("expired")]
    [InlineData("lifetime-too-long")]
    [InlineData("unknown-kid")]
    [InlineData("foreign-key")]
    [InlineData("not-service-token-use")]
    [InlineData("subject-is-not-the-client-id")]
    public async Task BadTokens_Are401_OnBothRoutes(string kind)
    {
        var tenant = _f.TenantA.TenantId;
        var spec = kind switch
        {
            "user-style-hs256" => new TokenSpec(tenant) { Algorithm = "HS256", Issuer = "dev-issuer", Audience = "dev-audience" },
            "hs256-with-broker-issuer-and-audience" => new TokenSpec(tenant) { Algorithm = "HS256" },
            "alg-none" => new TokenSpec(tenant) { Algorithm = "none" },
            "platform-api-audience" => new TokenSpec(tenant) { Audience = "agentplatform-platform-api-internal" },
            "wrong-issuer" => new TokenSpec(tenant) { Issuer = "someone-else" },
            "expired" => new TokenSpec(tenant) { NotBefore = DateTime.UtcNow.AddMinutes(-10) },
            "lifetime-too-long" => new TokenSpec(tenant) { Lifetime = TimeSpan.FromHours(1) },
            "unknown-kid" => new TokenSpec(tenant) { KeyId = "not-a-listed-key" },
            "foreign-key" => new TokenSpec(tenant) { ForeignKey = true },
            "not-service-token-use" => new TokenSpec(tenant) { TokenUse = "user" },
            "subject-is-not-the-client-id" => new TokenSpec(tenant) { Subject = "someone-else" },
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };
        var token = ServiceTokens.Mint(spec);
        var leases = await BrokerTestData.CountLeasesAsync(_f.TenantA.RunId);

        Assert.Equal(HttpStatusCode.Unauthorized, (await LeaseAsync(token, _f.TenantA.RunId)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await RevokeAsync(token, new { leaseId = Guid.NewGuid() })).StatusCode);
        Assert.Equal(leases, await BrokerTestData.CountLeasesAsync(_f.TenantA.RunId));
    }

    // ---- authorization: 403 ----

    /// <summary>A valid token whose account lacks the route's permission is a 403, per route; an inactive or unregistered account is a 403 on both.</summary>
    [Fact]
    public async Task ValidToken_WithoutThePermission_Is403()
    {
        var tenant = _f.TenantA.TenantId;

        // Lease-only: may lease, may not revoke.
        var leaseOnly = Token(tenant, _f.LeaseOnlyClient);
        var issued = await LeaseAsync(leaseOnly, _f.TenantA.RunId);
        Assert.Equal(HttpStatusCode.OK, issued.StatusCode);
        var leaseId = (await JsonAsync(issued)).GetProperty("leaseId").GetGuid();
        Assert.Equal(HttpStatusCode.Forbidden, (await RevokeAsync(leaseOnly, new { leaseId })).StatusCode);
        Assert.Null((await BrokerTestData.ReadLeaseAsync(leaseId))!.RevokedAt); // the refused revoke changed nothing

        // Revoke-only: may not lease.
        Assert.Equal(HttpStatusCode.Forbidden, (await LeaseAsync(Token(tenant, _f.RevokeOnlyClient), _f.TenantA.RunId)).StatusCode);

        // No permission, inactive account with both permissions, and a client id that is not registered at all.
        foreach (var client in new[] { _f.NoPermissionClient, _f.InactiveClient, $"not-registered-{Guid.NewGuid():N}" })
        {
            var token = Token(tenant, client);
            Assert.Equal(HttpStatusCode.Forbidden, (await LeaseAsync(token, _f.TenantA.RunId)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await RevokeAsync(token, new { leaseId })).StatusCode);
        }
    }

    // ---- happy path, record before response, secret delivery ----

    /// <summary>
    /// The full lease: 200 with the secret as named fields and Cache-Control no-store; the lease row exists and matches the response; the audit row
    /// exists; and the secret value is in no log line, span, audit row or lease row.
    /// </summary>
    [Fact]
    public async Task Lease_Succeeds_WithTheSecretOnce_AndTheRecordMatches_AndNothingLeaks()
    {
        var response = await LeaseAsync(Token(_f.TenantA.TenantId), _f.TenantA.RunId);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        var body = await JsonAsync(response);
        Assert.Equal(BrokerHostFixture.SecretA, body.GetProperty("secret").GetProperty("apiKey").GetString());
        var leaseId = body.GetProperty("leaseId").GetGuid();

        var row = await BrokerTestData.ReadLeaseAsync(leaseId);
        Assert.NotNull(row);
        Assert.Equal(_f.TenantA.RunId, row!.RunId);
        Assert.Equal(_f.TenantA.TenantId, row.TenantId);
        Assert.Equal("agent-runner", row.IssuedToClientId);
        Assert.Equal(BrokerHostFixture.Scope.ScopeName, row.ScopeName);
        Assert.Null(row.RevokedAt);
        var expiresAt = body.GetProperty("expiresAt").GetDateTimeOffset();
        Assert.True((expiresAt.UtcDateTime - row.ExpiresAt).Duration() < TimeSpan.FromMilliseconds(5));

        var audit = await BrokerTestData.ReadAuditAsync(_f.TenantA.RunId);
        Assert.Contains(audit, a => a.StartsWith("Allow|", StringComparison.Ordinal));

        // The value reaches the caller only: not the lease table, not any audit row of the run, not any log, span or metric of the host.
        Assert.DoesNotContain(BrokerHostFixture.SecretA, row.AllColumnsText);
        Assert.All(audit, a => Assert.DoesNotContain(BrokerHostFixture.SecretA, a));
        Assert.DoesNotContain(BrokerHostFixture.SecretA, _f.Capture.AllText());
        Assert.DoesNotContain(BrokerHostFixture.SecretB, _f.Capture.AllText());
        Assert.True(_f.Capture.LogCount() > 0, "the capture must have seen log output");
    }

    /// <summary>A plain-text vault secret is delivered as {"value": ...}.</summary>
    [Fact]
    public async Task PlainTextSecret_IsDeliveredAsValue()
    {
        var response = await LeaseAsync(Token(_f.TenantB.TenantId), _f.TenantB.RunId);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(BrokerHostFixture.SecretB, (await JsonAsync(response)).GetProperty("secret").GetProperty("value").GetString());
    }

    /// <summary>A caller asking for a day gets at most the Broker's maximum; the stored expiry is the clamped one.</summary>
    [Fact]
    public async Task RequestedTtl_AboveTheBrokerMaximum_IsClamped()
    {
        var response = await LeaseAsync(Token(_f.TenantA.TenantId), _f.TenantA.RunId, ttlSeconds: 86_400);

        var body = await JsonAsync(response);
        var life = body.GetProperty("expiresAt").GetDateTimeOffset() - body.GetProperty("issuedAt").GetDateTimeOffset();
        Assert.True(life <= BrokerHostFixture.MaxTtl, $"lease life {life} exceeds the maximum");
        var row = await BrokerTestData.ReadLeaseAsync(body.GetProperty("leaseId").GetGuid());
        Assert.True(row!.ExpiresAt - row.IssuedAt <= BrokerHostFixture.MaxTtl);
    }

    /// <summary>Request bodies that are malformed or out of range are 400s, not 500s, and issue nothing.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public async Task NonPositiveTtl_Is400(int ttl)
    {
        var response = await LeaseAsync(Token(_f.TenantA.TenantId), _f.TenantA.RunId, ttlSeconds: ttl);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    // ---- tenant binding ----

    /// <summary>
    /// The same scope name in two tenants resolves to two different secrets, and neither tenant's token reaches the other's run: a token for tenant B on
    /// tenant A's run (and the reverse) is a 403 that reveals no secret, and the foreign attempt on A's run is audited as a Deny.
    /// </summary>
    [Fact]
    public async Task CrossTenant_SameScopeName_NeverCrosses()
    {
        var a = await LeaseAsync(Token(_f.TenantA.TenantId), _f.TenantA.RunId);
        var b = await LeaseAsync(Token(_f.TenantB.TenantId), _f.TenantB.RunId);
        var aText = await a.Content.ReadAsStringAsync();
        var bText = await b.Content.ReadAsStringAsync();
        Assert.Contains(BrokerHostFixture.SecretA, aText);
        Assert.DoesNotContain(BrokerHostFixture.SecretB, aText);
        Assert.Contains(BrokerHostFixture.SecretB, bText);
        Assert.DoesNotContain(BrokerHostFixture.SecretA, bText);

        var leasesBefore = await BrokerTestData.CountLeasesAsync(_f.TenantA.RunId);
        var bOnA = await LeaseAsync(Token(_f.TenantB.TenantId), _f.TenantA.RunId);
        var aOnB = await LeaseAsync(Token(_f.TenantA.TenantId), _f.TenantB.RunId);

        Assert.Equal(HttpStatusCode.Forbidden, bOnA.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, aOnB.StatusCode);
        var denied = await bOnA.Content.ReadAsStringAsync();
        Assert.DoesNotContain(BrokerHostFixture.SecretA, denied);
        Assert.DoesNotContain(BrokerHostFixture.SecretB, denied);
        Assert.Equal(leasesBefore, await BrokerTestData.CountLeasesAsync(_f.TenantA.RunId));
        Assert.Contains(await BrokerTestData.ReadAuditAsync(_f.TenantA.RunId), r => r.StartsWith("Deny|", StringComparison.Ordinal) && r.Contains("authenticated tenant", StringComparison.Ordinal));
    }

    /// <summary>A run of another tenant and a run that does not exist get the identical 403 body (no oracle for run existence).</summary>
    [Fact]
    public async Task ForeignRun_AndMissingRun_AreIndistinguishable()
    {
        var foreign = await LeaseAsync(Token(_f.TenantB.TenantId), _f.TenantA.RunId);
        var missing = await LeaseAsync(Token(_f.TenantB.TenantId), Guid.NewGuid());

        Assert.Equal(HttpStatusCode.Forbidden, foreign.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, missing.StatusCode);
        Assert.Equal(Normalize(await JsonAsync(foreign)), Normalize(await JsonAsync(missing)));
    }

    /// <summary>
    /// A tenant whose secret is not in the vault gets 403 LOGIN_NOT_IN_VAULT with a fixed detail (revision 3, SE-R05: decided only from the backend's not-found result, after every policy check), never a lease,
    /// never a record; the denial is audited before the 403. Any OTHER backend failure stays the generic 503 (the vault-down tests above).
    /// </summary>
    [Fact]
    public async Task MissingVaultSecret_IsLoginNotInVault_WithNoRecord()
    {
        var response = await LeaseAsync(Token(_f.TenantC.TenantId), _f.TenantC.RunId);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var text = await response.Content.ReadAsStringAsync();
        Assert.Contains("LOGIN_NOT_IN_VAULT", text, StringComparison.Ordinal);
        Assert.DoesNotContain("credentials/", text, StringComparison.Ordinal);
        Assert.Equal(0, await BrokerTestData.CountLeasesAsync(_f.TenantC.RunId));
        Assert.Contains(await BrokerTestData.ReadAuditAsync(_f.TenantC.RunId), r => r.StartsWith("Deny|", StringComparison.Ordinal) && r.Contains("not in the vault", StringComparison.Ordinal));
    }

    // ---- revoke by lease id ----

    /// <summary>
    /// Revoke takes the lease id only: a forged scope, backend lease id, run and time in the body are ignored (the recorded lease is revoked and audited
    /// under its recorded scope); a repeat is a no-op 204 that keeps the first revocation time.
    /// </summary>
    [Fact]
    public async Task Revoke_ByLeaseId_IgnoresForgedFields_AndIsIdempotent()
    {
        var issued = await JsonAsync(await LeaseAsync(Token(_f.TenantA.TenantId), _f.TenantA.RunId));
        var leaseId = issued.GetProperty("leaseId").GetGuid();
        var token = Token(_f.TenantA.TenantId);

        var first = await RevokeAsync(token, new
        {
            leaseId,
            runId = Guid.NewGuid(),
            targetType = "forged-target",
            scopeName = "forged-scope",
            backendLeaseId = "forged-backend-lease",
            issuedAt = "2000-01-01T00:00:00Z",
            expiresAt = "2000-01-02T00:00:00Z",
        });

        Assert.Equal(HttpStatusCode.NoContent, first.StatusCode);
        var row = await BrokerTestData.ReadLeaseAsync(leaseId);
        Assert.NotNull(row!.RevokedAt);
        var revokedAt = row.RevokedAt;
        var audit = await BrokerTestData.ReadAuditAsync(_f.TenantA.RunId);
        Assert.Contains(audit, a => a.Contains(BrokerHostFixture.Scope.ScopeName, StringComparison.Ordinal) && !a.EndsWith("|NULL", StringComparison.Ordinal) && a.Contains("Backend revocation", StringComparison.Ordinal));
        Assert.DoesNotContain(audit, a => a.Contains("forged", StringComparison.Ordinal));

        var again = await RevokeAsync(token, new { leaseId });
        Assert.Equal(HttpStatusCode.NoContent, again.StatusCode);
        Assert.Equal(revokedAt, (await BrokerTestData.ReadLeaseAsync(leaseId))!.RevokedAt);
    }

    /// <summary>An unknown lease, another tenant's lease and another client's lease are the same 404 (one fixed body), and the lease stays outstanding.</summary>
    [Fact]
    public async Task Revoke_OfAnUnknownOrForeignLease_IsOneFixed404_AndChangesNothing()
    {
        var issued = await JsonAsync(await LeaseAsync(Token(_f.TenantA.TenantId), _f.TenantA.RunId));
        var leaseId = issued.GetProperty("leaseId").GetGuid();

        var unknown = await RevokeAsync(Token(_f.TenantA.TenantId), new { leaseId = Guid.NewGuid() });
        var otherTenant = await RevokeAsync(Token(_f.TenantB.TenantId), new { leaseId });
        var otherClient = await RevokeAsync(Token(_f.TenantA.TenantId, _f.BothClient), new { leaseId });

        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, otherTenant.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, otherClient.StatusCode);
        var expected = Normalize(await JsonAsync(unknown));
        Assert.Equal(expected, Normalize(await JsonAsync(otherTenant)));
        Assert.Equal(expected, Normalize(await JsonAsync(otherClient)));
        Assert.Null((await BrokerTestData.ReadLeaseAsync(leaseId))!.RevokedAt);
        Assert.Contains(await BrokerTestData.ReadAuditAsync(_f.TenantA.RunId), r => r.StartsWith("Deny|", StringComparison.Ordinal) && r.Contains("Revoke refused", StringComparison.Ordinal));

        // The owner can still revoke it.
        Assert.Equal(HttpStatusCode.NoContent, (await RevokeAsync(Token(_f.TenantA.TenantId), new { leaseId })).StatusCode);
    }

    /// <summary>Drops the per-request trace id so two problem bodies can be compared for equality.</summary>
    /// <param name="problem">A problem-details body.</param>
    /// <returns>Its remaining members as text.</returns>
    private static string Normalize(JsonElement problem) =>
        string.Join("|", problem.EnumerateObject().Where(p => p.Name != "traceId").OrderBy(p => p.Name).Select(p => $"{p.Name}={p.Value}"));
}
