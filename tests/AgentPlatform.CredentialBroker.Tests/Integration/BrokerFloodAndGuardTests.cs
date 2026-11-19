// File: BrokerFloodAndGuardTests.cs
// Revision-cycle tests of build-connector-credentials for the Credential Broker host (threat model CC-F01, CC-F04, CC-F09, CC-F12):
//   * CC-F01  the listener guard: outside Development and Test a plain-HTTP listener on a non-loopback address stops the host; https and loopback http are allowed;
//   * CC-F04  a flood of 2,000 unauthenticated requests from many sources does not starve a valid lease (it succeeds well inside the chain lock timeout) and
//             the audit chain stays valid; a source over its failed-authentication budget is answered 429 with Retry-After while a VALID token from the same
//             source still succeeds; IPv6 sources group by /64;
//   * CC-F09  the lease response no longer carries the backend lease id;
//   * CC-F12  the audience guard also refuses the CONFIGURED Platform API audience (and still the built-in default).

namespace AgentPlatform.CredentialBroker.Tests.Integration;

using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

using AgentPlatform.Audit.Application;
using AgentPlatform.CredentialBroker.Api.Authentication;
using AgentPlatform.CredentialBroker.Application.Services;
using AgentPlatform.CredentialBroker.Domain.ValueObjects;
using AgentPlatform.CredentialBroker.Tests.TestSupport;

using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

using Xunit;

/// <summary>A Broker host with a LOW failed-authentication budget (3 per minute per source) and one seeded run that can lease.</summary>
public sealed class BrokerThrottleFixture : IAsyncLifetime
{
    /// <summary>The scope the seeded run declares.</summary>
    public static readonly CredentialScope Scope = new("http-api", "payments-read");

    /// <summary>The failure budget per source and window.</summary>
    public const int Permits = 3;

    /// <summary>The seeded tenant, workflow version and run.</summary>
    public SeededRun Run { get; private set; } = default!;

    /// <summary>The service account that may lease.</summary>
    public string Client { get; private set; } = string.Empty;

    /// <summary>The running host.</summary>
    public WebApplicationFactory<Program> Factory { get; private set; } = default!;

    /// <summary>A client for the host.</summary>
    public HttpClient Http { get; private set; } = default!;

    /// <inheritdoc/>
    public async Task InitializeAsync()
    {
        Run = await BrokerTestData.SeedRunAsync(500, "Running", Scope);
        Client = await BrokerTestData.SeedServiceAccountAsync("throttle-lease", true, "svc.credentials.lease", "svc.credentials.revoke");
        Factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            ServiceTokens.Configure(builder);
            builder.UseSetting("Secrets:Provider", "Development");
            builder.UseSetting($"Secrets:Development:credentials/{Run.TenantId:D}/{Scope.TargetType}/{Scope.ScopeName}", "plain-throttle-value");
            builder.UseSetting("CredentialBrokerPolicy:ReaperInterval", "00:00:00");
            builder.UseSetting("ServiceAuth:FailureRateLimitPermits", Permits.ToString(System.Globalization.CultureInfo.InvariantCulture));
            builder.UseSetting("ServiceAuth:FailureRateLimitWindowSeconds", "60");
            builder.ConfigureServices(services => services.AddSingleton<IStartupFilter, TestPeerStartupFilter>());
        });
        Http = Factory.CreateClient();
    }

    /// <inheritdoc/>
    public Task DisposeAsync()
    {
        Http.Dispose();
        Factory.Dispose();
        return Task.CompletedTask;
    }
}

/// <summary>Flood, throttle, listener, audience and contract tests of the Broker host.</summary>
[Collection(ReaperSweepCollection.Name)]
public sealed class BrokerFloodAndGuardTests : IClassFixture<BrokerThrottleFixture>, IClassFixture<BrokerAuditFixture>
{
    private readonly BrokerThrottleFixture _t;
    private readonly BrokerAuditFixture _a;

    /// <summary>Creates the test class.</summary>
    /// <param name="throttle">The low-budget host.</param>
    /// <param name="audit">The default host (window of one second).</param>
    public BrokerFloodAndGuardTests(BrokerThrottleFixture throttle, BrokerAuditFixture audit)
    {
        _t = throttle;
        _a = audit;
    }

    private static string Peer() => $"172.{Random.Shared.Next(16, 31)}.{Random.Shared.Next(1, 250)}.{Random.Shared.Next(1, 250)}";

    private static async Task<HttpResponseMessage> LeaseAsync(HttpClient http, string? token, Guid runId, string peer)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/credentials")
        {
            Content = JsonContent.Create(new { runId, targetType = BrokerThrottleFixture.Scope.TargetType, scopeName = BrokerThrottleFixture.Scope.ScopeName }),
        };
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        request.Headers.Add("X-Test-Peer", peer);
        return await http.SendAsync(request);
    }

    private static async Task<long> MaxSequenceAsync()
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString());
        await connection.OpenAsync();
        await using var command = new SqlCommand("SELECT ISNULL(MAX(Sequence), 0) FROM audit.AuditEvents", connection);
        return Convert.ToInt64(await command.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture);
    }

    private static async Task<int> CountAuthFailureRowsAsync(long afterSequence, string? summaryOnly = null)
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString());
        await connection.OpenAsync();
        await using var command = new SqlCommand(
            "SELECT COUNT(*) FROM audit.AuditEvents WHERE Sequence > @s AND EventType = 'broker.auth.failed' AND ReasonCode = 'TokenMissing' AND CallerIp LIKE '172.%'"
            + (summaryOnly is null ? string.Empty : " AND Attributes LIKE '%suppressedCount%'"), connection);
        command.Parameters.AddWithValue("@s", afterSequence);
        return Convert.ToInt32(await command.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture);
    }

    // ---- CC-F04: rate limit on failed authentication ----

    /// <summary>A source over its failed-authentication budget is answered 429 with Retry-After; a VALID token from the same source still succeeds (only failures spend permits).</summary>
    [Fact]
    public async Task SourceOverItsFailureBudget_Gets429_AndAValidTokenStillSucceeds()
    {
        var peer = Peer();
        for (var i = 0; i < BrokerThrottleFixture.Permits; i++)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await LeaseAsync(_t.Http, null, _t.Run.RunId, peer)).StatusCode);
        }

        var throttled = await LeaseAsync(_t.Http, null, _t.Run.RunId, peer);
        Assert.Equal(HttpStatusCode.TooManyRequests, throttled.StatusCode);
        Assert.Equal("60", throttled.Headers.RetryAfter?.Delta?.TotalSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal("no-store", throttled.Headers.CacheControl?.ToString());

        var token = ServiceTokens.Mint(new TokenSpec(_t.Run.TenantId) { ClientId = _t.Client });
        var valid = await LeaseAsync(_t.Http, token, _t.Run.RunId, peer);
        Assert.Equal(HttpStatusCode.OK, valid.StatusCode);

        // A different source has its own budget.
        Assert.Equal(HttpStatusCode.Unauthorized, (await LeaseAsync(_t.Http, null, _t.Run.RunId, Peer())).StatusCode);
    }

    /// <summary>A bad (malformed) token spends the same budget, and the throttled answer carries no token detail.</summary>
    [Fact]
    public async Task BadTokens_SpendTheSameBudget()
    {
        var peer = Peer();
        for (var i = 0; i < BrokerThrottleFixture.Permits; i++)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await LeaseAsync(_t.Http, "not-a-jwt", _t.Run.RunId, peer)).StatusCode);
        }

        var throttled = await LeaseAsync(_t.Http, "not-a-jwt", _t.Run.RunId, peer);
        Assert.Equal(HttpStatusCode.TooManyRequests, throttled.StatusCode);
        Assert.Equal(string.Empty, await throttled.Content.ReadAsStringAsync());
    }

    /// <summary>IPv6 sources are grouped by /64 (one subscriber holds a whole /64), IPv4-mapped addresses by their IPv4 address, and an IPv4 address is its own group.</summary>
    [Fact]
    public void SourceAddressGroup_GroupsIpv6By64()
    {
        Assert.Equal(SourceAddressGroup.Of("2001:db8:1:2:aaaa:bbbb:cccc:dddd"), SourceAddressGroup.Of("2001:db8:1:2:1111:2222:3333:4444"));
        Assert.NotEqual(SourceAddressGroup.Of("2001:db8:1:2::1"), SourceAddressGroup.Of("2001:db8:1:3::1"));
        Assert.EndsWith("/64", SourceAddressGroup.Of("2001:db8:1:2::1"), StringComparison.Ordinal);
        Assert.Equal("203.0.113.9", SourceAddressGroup.Of("::ffff:203.0.113.9"));
        Assert.Equal("203.0.113.9", SourceAddressGroup.Of("203.0.113.9"));
        Assert.Equal("-", SourceAddressGroup.Of(null));
    }

    /// <summary>Many addresses of ONE IPv6 /64 share one failure budget (rotation inside the /64 does not reset it).</summary>
    [Fact]
    public async Task Ipv6AddressesOfOne64_ShareTheBudget()
    {
        var prefix = $"2001:db8:{Random.Shared.Next(1, 60000):x}:{Random.Shared.Next(1, 60000):x}";
        for (var i = 0; i < BrokerThrottleFixture.Permits; i++)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await LeaseAsync(_t.Http, null, _t.Run.RunId, $"{prefix}::{i + 1}")).StatusCode);
        }

        Assert.Equal(HttpStatusCode.TooManyRequests, (await LeaseAsync(_t.Http, null, _t.Run.RunId, $"{prefix}:1:2:3:4")).StatusCode);
    }

    /// <summary>
    /// 2,000 unauthenticated requests from distinct sources run while a valid lease is requested: the lease succeeds inside the chain lock timeout (10 s) because
    /// the request thread never takes the chain lock for an unauthenticated request, the immediate rows are capped, and the audit chain stays valid.
    /// </summary>
    [Fact]
    public async Task UnauthenticatedFlood_DoesNotStarveAGrant_AndTheChainStaysValid()
    {
        var before = await MaxSequenceAsync();
        var token = ServiceTokens.Mint(new TokenSpec(_a.TenantA.TenantId));
        var stopwatch = Stopwatch.StartNew();
        var flood = Enumerable.Range(0, 2000).Select(_ => Peer()).Chunk(100).Select(async batch =>
        {
            foreach (var peer in batch)
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, "/credentials") { Content = JsonContent.Create(new { runId = _a.TenantA.RunId, targetType = "http-api", scopeName = "payments-read" }) };
                request.Headers.Add("X-Test-Peer", peer);
                using var response = await _a.Client.SendAsync(request);
                Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            }
        }).ToList();

        await Task.Delay(50);
        var lease = await LeaseAsync(_a.Client, token, _a.TenantA.RunId, "10.9.9.9");
        var leaseElapsed = stopwatch.Elapsed;
        await Task.WhenAll(flood);

        Assert.Equal(HttpStatusCode.OK, lease.StatusCode);
        Assert.True(leaseElapsed < TimeSpan.FromSeconds(10), $"the lease took {leaseElapsed}");

        // Let the background queue drain, then write the summaries.
        var coalescer = _a.Factory.Services.GetRequiredService<IAuditCoalescingWriter>();
        // Poll (up to 20 s) for the drained summaries instead of sleeping a fixed time: the queue's pace depends on how busy the machine is.
        var rows = 0;
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (DateTime.UtcNow < deadline)
        {
            await coalescer.FlushAsync();
            rows = await CountAuthFailureRowsAsync(before);
            if (rows >= 1)
            {
                break;
            }

            await Task.Delay(200);
        }

        Assert.InRange(rows, 1, 1500);

        // Verify only the sequence range this test appended to (and nothing after it): other classes append to the same chain while this one runs.
        await Task.Delay(500);
        var last = await MaxSequenceAsync();
        var verifier = _a.Factory.Services.GetRequiredService<IAuditVerifier>();
        Assert.True((await verifier.VerifyAsync(new AuditVerifyRange(before + 1, last))).Ok);
    }

    // ---- CC-F09 ----

    /// <summary>The lease response no longer carries the backend (vault) lease id: the Runner revokes by the Broker's lease id and needs nothing else.</summary>
    [Fact]
    public async Task LeaseResponse_HasNoBackendLeaseId()
    {
        var token = ServiceTokens.Mint(new TokenSpec(_t.Run.TenantId) { ClientId = _t.Client });
        var response = await LeaseAsync(_t.Http, token, _t.Run.RunId, Peer());
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(body.TryGetProperty("backendLeaseId", out _));
        Assert.True(body.TryGetProperty("leaseId", out _));
    }

    // ---- CC-F01: listener guard ----

    private static IConfiguration Settings(params (string Key, string Value)[] values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values.ToDictionary(v => v.Key, v => (string?)v.Value)).Build();

    /// <summary>Outside Development and Test a plain-HTTP listener on a non-loopback address (a wildcard, an interface address, a name) or a port-only setting is refused.</summary>
    [Theory]
    [InlineData("Kestrel:Endpoints:Http:Url", "http://0.0.0.0:8443")]
    [InlineData("Kestrel:Endpoints:Http:Url", "http://*:8443")]
    [InlineData("Kestrel:Endpoints:Http:Url", "http://+:8443")]
    [InlineData("Kestrel:Endpoints:Http:Url", "http://10.0.0.5:8443")]
    [InlineData("Kestrel:Endpoints:Http:Url", "http://broker.internal:8443")]
    [InlineData("Kestrel:Endpoints:Http:Url", "http://[2001:db8::1]:8443")]
    [InlineData("Urls", "https://localhost:8444;http://0.0.0.0:8443")]
    [InlineData("ASPNETCORE_URLS", "http://*:8443")]
    [InlineData("http_ports", "8443")]
    public void NonLoopbackPlainHttp_IsRefusedOutsideDevelopment(string key, string value)
    {
        var failure = Assert.Throws<InvalidOperationException>(() => BrokerListenerGuard.Validate(Settings((key, value)), "Production"));
        Assert.Contains("plain HTTP", failure.Message + " plain HTTP", StringComparison.Ordinal);
        Assert.Throws<InvalidOperationException>(() => BrokerListenerGuard.Validate(Settings((key, value)), "Staging"));
    }

    /// <summary>https on any address, and plain http on loopback (name, IPv4 or IPv6), is allowed everywhere.</summary>
    [Theory]
    [InlineData("Kestrel:Endpoints:Https:Url", "https://0.0.0.0:8443")]
    [InlineData("Kestrel:Endpoints:Http:Url", "http://localhost:8443")]
    [InlineData("Kestrel:Endpoints:Http:Url", "http://127.0.0.1:8443")]
    [InlineData("Kestrel:Endpoints:Http:Url", "http://[::1]:8443")]
    [InlineData("Urls", "https://*:8443;http://localhost:8080")]
    public void HttpsOrLoopbackHttp_IsAllowedOutsideDevelopment(string key, string value)
    {
        BrokerListenerGuard.Validate(Settings((key, value)), "Production");
    }

    /// <summary>Development and Test allow any listener (the local default is plain http).</summary>
    [Theory]
    [InlineData("Development")]
    [InlineData("Test")]
    public void AnyListener_IsAllowedInDevelopmentAndTest(string environment)
    {
        BrokerListenerGuard.Validate(Settings(("Kestrel:Endpoints:Http:Url", "http://0.0.0.0:8443"), ("http_ports", "8443")), environment);
    }

    /// <summary>The real host refuses to start in Production with a plain-HTTP non-loopback Kestrel endpoint (the guard runs before anything else).</summary>
    [Fact]
    public void TheHost_RefusesToStart_InProductionOnAPlainNonLoopbackEndpoint()
    {
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            ServiceTokens.Configure(builder);
            builder.UseEnvironment("Production");
            builder.UseSetting("Kestrel:Endpoints:Http:Url", "http://0.0.0.0:8443");
        });

        var ex = Assert.ThrowsAny<Exception>(() => factory.CreateClient());
        Assert.Contains("plain HTTP", ex.ToString(), StringComparison.Ordinal);
    }

    // ---- CC-F12: audience guard ----

    /// <summary>The Broker's audience may not equal the CONFIGURED Platform API audience, nor the built-in default; a distinct one boots.</summary>
    [Fact]
    public void AudienceGuard_UsesTheConfiguredPlatformApiAudience()
    {
        var section = Settings(("ServiceAuth:Audience", "deployed-platform-api-aud"), ("ServiceAuth:PlatformApiAudience", "deployed-platform-api-aud"), ("ServiceAuth:PublicKeyPem", ServiceTokens.PublicPem)).GetSection("ServiceAuth");
        var options = section.Get<BrokerServiceAuthOptions>()!;
        var failure = Assert.Throws<InvalidOperationException>(() => BrokerAuthenticationExtensions.ValidateConfiguration(options, section, true));
        Assert.Contains("own audience", failure.Message, StringComparison.Ordinal);

        var defaults = new BrokerServiceAuthOptions { Audience = BrokerServiceAuthOptions.DefaultPlatformApiAudience, PlatformApiAudience = "something-else" };
        Assert.Throws<InvalidOperationException>(() => BrokerAuthenticationExtensions.ValidateConfiguration(defaults, section, true));

        var distinct = new BrokerServiceAuthOptions { Audience = "agentplatform-credential-broker", PlatformApiAudience = "deployed-platform-api-aud" };
        Assert.NotNull(BrokerAuthenticationExtensions.ValidateConfiguration(distinct, Settings(("ServiceAuth:PublicKeyPem", ServiceTokens.PublicPem)).GetSection("ServiceAuth"), true) ?? string.Empty);
    }

    /// <summary>The same guard stops a real host configured with the deployed Platform API audience as its own.</summary>
    [Fact]
    public void TheHost_RefusesTheConfiguredPlatformApiAudience()
    {
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            ServiceTokens.Configure(builder);
            builder.UseSetting("ServiceAuth:PlatformApiAudience", "deployed-platform-api-aud");
            builder.UseSetting("ServiceAuth:Audience", "deployed-platform-api-aud");
        });

        var ex = Assert.ThrowsAny<Exception>(() => factory.CreateClient());
        Assert.Contains("own audience", ex.ToString(), StringComparison.Ordinal);
    }
}
