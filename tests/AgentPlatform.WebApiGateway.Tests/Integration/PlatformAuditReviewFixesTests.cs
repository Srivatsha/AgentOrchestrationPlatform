// File: PlatformAuditReviewFixesTests.cs
// HTTP tests of the build-platform-audit review cycle 1 fixes (threat note docs/architecture/threat-models/platform-audit.md, section 8) over the REAL
// Platform API host and the real audit store. The coalescers run on a manual clock with a one-hour window (QA-09): a test closes the windows explicitly
// (advance the clock, flush both lanes) instead of waiting. A recording store proves where each append ran. Proven here:
//   PA-F01  200 anonymous wrong-secret webhook calls give at most the cap of immediate rows plus a summary with the suppressed count, and no anonymous
//           append runs on a request thread; a Production host with the dev issuer off writes no auth.dev-token.issued (nor auth.tenant.switched) row.
//   PA-F02  two different unmatched paths (one holding an e-mail address) coalesce into ONE key; no row holds the path text; the route attribute and
//           CalledEndpoint carry the fixed [unmatched] marker.
//   PA-F05  2,000 anonymous 401s, then one authenticated first request: its access.session.first-seen row is present (its own lane and budget).
//   PA-F06  malformed JSON to an audited minimal API writes ONE Denied declared row (VALIDATION_FAILED), no unaudited row, and no Error from the audit
//           middleware.
//   PA-F07  an export filtered by projectId and runId has NULL ProjectId and RunId columns, and the filters in the filter attributes.
//   PA-F08  a free-text (e-mail) eventType filter is recorded as "invalid", never verbatim.
//   QA-03   two requests with the same token write exactly one first-seen row (User principal, tenant); a new token id writes a second.
// Queue step 16: every test holds the fixed Test Settings tenant through HeldTenants (InitializeAsync and DisposeAsync): the approval, session-first-seen and export proofs read one user's activity in one
// tenant, so the tenant is exclusive, and every audit read stays scoped by the request's unique User-Agent marker.

using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using AgentPlatform.Audit.Application;
using AgentPlatform.Audit.AspNetCore;
using AgentPlatform.Audit.Infrastructure;
using AgentPlatform.WebApiGateway.Api.Contracts;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace AgentPlatform.WebApiGateway.Tests.Integration;

/// <summary>The review cycle 1 fixes over HTTP; see this file's header.</summary>
public sealed class PlatformAuditReviewFixesTests : IClassFixture<AuthAndHealthIntegrationTests.GatewayFactory>, IClassFixture<TenantSwitcherTests.ProductionFactory>, IAsyncLifetime
{
    private readonly AuthAndHealthIntegrationTests.GatewayFactory _base;
    private readonly TenantSwitcherTests.ProductionFactory _production;
    private readonly ManualAuditClock _clock = new();
    private readonly CapturingLoggerProvider _logs = new();
    private WebApplicationFactory<Program> _host = null!;
    private HeldTenants _held = null!;
    private PersonaTenant _t = null!;

    /// <summary>Creates the class over the shared real host and a Production host.</summary>
    /// <param name="base">The real Platform API host (Development).</param>
    /// <param name="production">The real Platform API host in Production (dev issuer off).</param>
    public PlatformAuditReviewFixesTests(AuthAndHealthIntegrationTests.GatewayFactory @base, TenantSwitcherTests.ProductionFactory production)
    {
        _base = @base;
        _production = production;
    }

    /// <summary>Builds the review host (manual coalescing clock, recording store, captured logs) and seeds a tenant.</summary>
    public async Task InitializeAsync()
    {
        _host = _base.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            AuditTestHost.Use(services, _clock);
            services.Replace(ServiceDescriptor.Singleton<IAuditStore>(sp =>
                new RecordingAuditStore(ActivatorUtilities.CreateInstance<SqlAuditStore>(sp), sp.GetRequiredService<IHttpContextAccessor>())));
            services.AddSingleton<ILoggerProvider>(_logs);
        }));
        _held = await HeldTenants.AcquireAsync();
        _t = _held.Tenant;
    }

    /// <summary>Disposes the review host and releases the held tenant.</summary>
    /// <returns>A task that completes when both are released.</returns>
    public async Task DisposeAsync()
    {
        try
        {
            await _host.DisposeAsync();
        }
        finally
        {
            await _held.DisposeAsync();
        }
    }

    private static string Marker() => "audit-review/" + Guid.NewGuid().ToString("N");

    private RecordingAuditStore Store => (RecordingAuditStore)_host.Services.GetRequiredService<IAuditStore>();

    private HttpClient Anonymous(string marker)
    {
        var client = _host.CreateClient();
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", marker);
        return client;
    }

    private async Task<HttpClient> UserAsync(string persona, string marker)
    {
        var client = await _t.ClientAsync(_host, persona);
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", marker);
        return client;
    }

    private static int Suppressed(AuditRow row)
    {
        var attributes = System.Text.Json.JsonDocument.Parse(row.Attributes).RootElement;
        return attributes.TryGetProperty("suppressedCount", out var count) ? count.GetInt32() : 0;
    }

    /// <summary>PA-F01: an anonymous flood of wrong-secret webhook calls is coalesced off the request thread: at most the cap of immediate rows plus a summary.</summary>
    [Fact]
    public async Task AnonymousWebhookFlood_IsCoalesced_AndNeverWrittenOnTheRequestThread()
    {
        await AuditQueueProbe.CloseWindowsAsync(_host.Services, _clock);
        var marker = Marker();
        using var client = Anonymous(marker);
        client.DefaultRequestHeaders.Add("X-Webhook-Secret", "wrong-secret");
        for (var i = 0; i < 200; i++)
        {
            using var response = await client.PostAsync($"/api/v1/triggers/{Guid.NewGuid()}/webhook", new StringContent("{}", Encoding.UTF8, "application/json"));
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }

        await AuditQueueProbe.CloseWindowsAsync(_host.Services, _clock);
        var rows = (await AuditRows.ByUserAgentAsync(marker)).Where(r => r.EventType == "workflows.trigger.webhook-fired").ToList();
        var cap = _host.Services.GetRequiredService<AuditOptions>().CoalesceMaxImmediatePerWindow;
        var immediate = rows.Where(r => Suppressed(r) == 0).ToList();
        Assert.InRange(immediate.Count, 1, cap);
        Assert.Contains(rows, r => Suppressed(r) > 0);
        Assert.Equal(200, immediate.Count + rows.Sum(Suppressed));
        Assert.All(rows, r => Assert.Equal(("Denied", "Anonymous", (Guid?)null), (r.Outcome, r.PrincipalType, r.TenantId)));

        var appends = Store.Appends.Where(a => a.UserAgent == marker).ToList();
        Assert.NotEmpty(appends);
        Assert.All(appends, a => Assert.False(a.OnRequestThread, $"An anonymous {a.EventType} append ran on the request thread."));
        Assert.DoesNotContain(Store.Appends, a => a.PrincipalType == "Anonymous" && a.OnRequestThread);
    }

    /// <summary>PA-F01: in Production with the dev issuer off, the dev-token and tenant-switch routes answer 404 and write nothing at all.</summary>
    [Fact]
    public async Task ProductionHost_DisabledDevRoutes_WriteNoRows()
    {
        var marker = Marker();
        using var client = _production.CreateClient();
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", marker);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsJsonAsync("/api/v1/dev-auth/token", new DevTokenHttpRequest(Guid.NewGuid(), Guid.NewGuid()))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsJsonAsync("/api/v1/dev-auth/switch-tenant", new DevSwitchTenantHttpRequest(Guid.NewGuid()))).StatusCode);

        await AuditQueueProbe.WaitIdleAsync(_production.Services);
        await Task.Delay(500);
        var rows = await AuditRows.ByUserAgentAsync(marker);
        Assert.DoesNotContain(rows, r => r.EventType is "auth.dev-token.issued" or "auth.tenant.switched");
        Assert.DoesNotContain(rows, r => r.EventType == RequestAuditEventTypes.RequestUnaudited);
    }

    /// <summary>PA-F02: unmatched paths share one coalescing key and the fixed marker; no row holds the path text (here an e-mail address).</summary>
    [Fact]
    public async Task UnmatchedPaths_CoalesceIntoOneKey_AndNoRowHoldsThePath()
    {
        await AuditQueueProbe.CloseWindowsAsync(_host.Services, _clock);
        var marker = Marker();
        var first = FixedTestData.UniqueName("zz");
        var second = FixedTestData.UniqueName("yy");
        using var client = Anonymous(marker);
        var a = await client.GetAsync($"/api/v1/{first}/alice.smith@example.com/details");
        var b = await client.GetAsync($"/api/v1/{second}/other");
        Assert.Equal(a.StatusCode, b.StatusCode);
        Assert.True(a.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden, "Expected an access refusal, got " + (int)a.StatusCode);

        await AuditQueueProbe.CloseWindowsAsync(_host.Services, _clock);
        var rows = (await AuditRows.ByUserAgentAsync(marker)).Where(r => r.EventType.StartsWith("access.", StringComparison.Ordinal)).ToList();
        Assert.Single(rows, r => Suppressed(r) == 0);
        Assert.Equal(1, rows.Sum(Suppressed));
        Assert.All(rows, r =>
        {
            Assert.Contains("\"route\":\"[unmatched]\"", r.Attributes, StringComparison.Ordinal);
            Assert.EndsWith("/[unmatched]", r.CalledEndpoint, StringComparison.Ordinal);
            Assert.DoesNotContain("alice.smith", r.AllText, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(first, r.AllText, StringComparison.Ordinal);
            Assert.DoesNotContain(second, r.AllText, StringComparison.Ordinal);
        });
    }

    /// <summary>PA-F05: an anonymous flood cannot evict or cap away the first-seen row of an authenticated caller.</summary>
    [Fact]
    public async Task AnonymousFlood_DoesNotEvict_AnAuthenticatedFirstSeenRow()
    {
        await AuditQueueProbe.CloseWindowsAsync(_host.Services, _clock);
        var flood = Marker();
        using (var anonymous = Anonymous(flood))
        {
            var batch = Enumerable.Range(0, 2000).Select(async i =>
            {
                using var response = await anonymous.GetAsync(i % 2 == 0 ? "/api/v1/projects" : $"/api/v1/unmatched-{i}");
                return response.StatusCode;
            });
            Assert.All(await Task.WhenAll(batch), s => Assert.Equal(HttpStatusCode.Unauthorized, s));
        }

        var marker = Marker();
        using (var user = await UserAsync("Viewer", marker))
        {
            Assert.Equal(HttpStatusCode.OK, (await user.GetAsync("/api/v1/projects")).StatusCode);
        }

        await AuditQueueProbe.WaitIdleAsync(_host.Services);
        var row = Assert.Single(await AuditRows.WaitAsync(marker, r => r.Any(x => x.EventType == RequestAuditEventTypes.SessionFirstSeen)), r => r.EventType == RequestAuditEventTypes.SessionFirstSeen);
        Assert.Equal(("User", (Guid?)_t.TenantId, (Guid?)_t.Users["Viewer"]), (row.PrincipalType, row.TenantId, row.UserId));
        await AuditQueueProbe.CloseWindowsAsync(_host.Services, _clock);
    }

    /// <summary>PA-F06: malformed JSON to an audited minimal API is one Denied declared row (VALIDATION_FAILED), never the unaudited fallback, no audit Error log.</summary>
    [Fact]
    public async Task MalformedJson_ToAnAuditedMinimalApi_IsOneDeniedDeclaredRow()
    {
        var marker = Marker();
        using var client = await UserAsync("Admin", marker);
        using var response = await client.PostAsync("/api/v1/workflows", new StringContent("{ \"name\": ", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);

        var rows = (await AuditRows.WaitAsync(marker, r => r.Any(x => x.EventType == "workflows.workflow.created"))).Where(r => r.EventType != RequestAuditEventTypes.SessionFirstSeen).ToList();
        var row = Assert.Single(rows);
        Assert.Equal(("workflows.workflow.created", "Denied", "VALIDATION_FAILED"), (row.EventType, row.Outcome, row.ReasonCode));
        Assert.DoesNotContain(rows, r => r.EventType == RequestAuditEventTypes.RequestUnaudited);
        Assert.DoesNotContain(_logs.Entries, e => e.Level >= LogLevel.Error && e.Category.Contains("RequestAuditMiddleware", StringComparison.Ordinal));
    }

    /// <summary>PA-F07 and PA-F08: an export's typed columns stay empty whatever its filters say; free-text filters are recorded as "invalid".</summary>
    [Fact]
    public async Task Export_TypedColumnsAreExplicit_AndFreeTextFiltersAreNotRecorded()
    {
        var marker = Marker();
        var project = Guid.NewGuid();
        var run = Guid.NewGuid();
        using var client = await UserAsync("Admin", marker);
        using var response = await client.GetAsync($"/api/v1/audit/events/export?projectId={project}&runId={run}&eventType=alice%40example.com&category=projects");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var row = Assert.Single(await AuditRows.WaitAsync(marker, r => r.Any(x => x.EventType == "audit.exported")), r => r.EventType == "audit.exported");
        Assert.Null(row.ProjectId);
        Assert.Null(row.RunId);
        Assert.Contains($"\"filterProjectId\":\"{project}\"", row.Attributes, StringComparison.OrdinalIgnoreCase);
        Assert.Contains($"\"filterRunId\":\"{run}\"", row.Attributes, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("\"filterEventType\":\"invalid\"", row.Attributes, StringComparison.Ordinal);
        Assert.Contains("\"filterCategory\":\"projects\"", row.Attributes, StringComparison.Ordinal);
        Assert.DoesNotContain("alice@example.com", row.AllText, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>QA-03: the same token writes exactly one first-seen row (User principal, tenant); a new token id writes a second.</summary>
    [Fact]
    public async Task FirstSeen_IsOncePerTokenId()
    {
        var marker = Marker();
        using (var first = await UserAsync("Viewer", marker))
        {
            Assert.Equal(HttpStatusCode.OK, (await first.GetAsync("/api/v1/projects")).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await first.GetAsync("/api/v1/projects")).StatusCode);
        }

        // QA-12: close every coalescing window before reading, so a second first-seen record that the coalescer held back
        // would surface here as a summary row (suppressedCount > 0) instead of hiding until the window ends.
        await AuditQueueProbe.CloseWindowsAsync(_host.Services, _clock);
        var once = (await AuditRows.WaitAsync(marker, r => r.Any(x => x.EventType == RequestAuditEventTypes.SessionFirstSeen))).Where(r => r.EventType == RequestAuditEventTypes.SessionFirstSeen).ToList();
        var row = Assert.Single(once);
        Assert.DoesNotContain(once, r => Suppressed(r) > 0);
        Assert.Equal(("User", (Guid?)_t.TenantId, (Guid?)_t.Users["Viewer"]), (row.PrincipalType, row.TenantId, row.UserId));

        using (var second = await UserAsync("Viewer", marker))
        {
            Assert.Equal(HttpStatusCode.OK, (await second.GetAsync("/api/v1/projects")).StatusCode);
        }

        await AuditQueueProbe.CloseWindowsAsync(_host.Services, _clock);
        var twice = (await AuditRows.WaitAsync(marker, r => r.Count(x => x.EventType == RequestAuditEventTypes.SessionFirstSeen) >= 2)).Where(r => r.EventType == RequestAuditEventTypes.SessionFirstSeen).ToList();
        Assert.Equal(2, twice.Count);
        Assert.DoesNotContain(twice, r => Suppressed(r) > 0);
    }

    /// <summary>QA-04: a well-formed but invalid JWT is a 401 row that holds neither the token nor its signature segment.</summary>
    [Fact]
    public async Task InvalidJwt_401Row_HoldsNoTokenText()
    {
        var key = new SymmetricSecurityKey(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
        var token = new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(
            issuer: "someone-else", audience: "agent-platform", claims: new[] { new System.Security.Claims.Claim("sub", Guid.NewGuid().ToString()) },
            expires: DateTime.UtcNow.AddMinutes(5), signingCredentials: new SigningCredentials(key, SecurityAlgorithms.HmacSha256)));
        var signature = token.Split('.')[2];
        var marker = Marker();
        using var client = Anonymous(marker);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/projects")).StatusCode);

        await AuditQueueProbe.WaitIdleAsync(_host.Services);
        var row = Assert.Single(await AuditRows.WaitAsync(marker, r => r.Count > 0), r => r.EventType == RequestAuditEventTypes.AuthenticationFailed);
        Assert.DoesNotContain(token, row.AllText, StringComparison.Ordinal);
        Assert.DoesNotContain(signature, row.AllText, StringComparison.Ordinal);
        Assert.DoesNotContain(token.Split('.')[1], row.AllText, StringComparison.Ordinal);
    }
}
