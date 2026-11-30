// File: AuditEventsHttpTests.cs
// HTTP tests (real Platform API host, real JWT validation, real database personas, real audit store on the test database) of the Admin audit read route
// GET /api/v1/audit/events (build-connector-credentials part 1b). Proven here: no token is 401; every persona except Admin (and a persona-less member) is 403;
// a service principal (a validly signed Runner service token, here also carrying the signed host claim, which validation must tolerate) is refused with
// 403 on this person route; an Admin sees ONLY their own tenant's rows (never another tenant's, never a row with no tenant) whatever filter they send;
// paging, the page-size ceiling and the filters work; reading the log is itself audited (event audit.read, with the reader's user id and persona).
// Queue step 16: every test holds the fixed Test Settings tenant and Test Isolation (the other tenant) through HeldTenants (InitializeAsync and DisposeAsync): the tests write audit rows into both tenants and
// read them back per tenant, always narrowed by a unique client marker (the audit trail is append-only and keeps every earlier test's rows), and the "audit.read" check reads the Admin's newest row, which
// no other test's Admin may overwrite while the tenant is held.

using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using AgentPlatform.Audit.Application;
using AgentPlatform.Audit.Domain;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace AgentPlatform.WebApiGateway.Tests.Integration;

/// <summary>The Admin audit read route over HTTP; see this file's header.</summary>
public sealed class AuditEventsHttpTests : IClassFixture<AuthAndHealthIntegrationTests.GatewayFactory>, IAsyncLifetime
{
    private const string Route = "/api/v1/audit/events";
    private static readonly string[] Admins = { "Admin" };
    private static readonly string[] NotAdmins = { "Project Owner", "Author", "Approver", "Viewer", PersonaTenant.None };

    private readonly WebApplicationFactory<Program> _factory;
    private HeldTenants _held = null!;
    private PersonaTenant _tenant = null!;
    private PersonaTenant _other = null!;

    /// <summary>Creates the class over the real host.</summary>
    /// <param name="factory">The real Platform API host.</param>
    public AuditEventsHttpTests(AuthAndHealthIntegrationTests.GatewayFactory factory) => _factory = factory;

    /// <summary>Holds the fixed Test Settings tenant and Test Isolation (the other tenant), each with its fixed users.</summary>
    public async Task InitializeAsync()
    {
        _held = await HeldTenants.AcquireAsync(withOther: true);
        _tenant = _held.Tenant;
        _other = _held.Other!;
    }

    /// <summary>Releases the held tenants (the audit table is append-only by design: the rows stay, and every read is scoped by a unique marker).</summary>
    public async Task DisposeAsync() => await _held.DisposeAsync();

    /// <summary>The route: method, path, admitted personas, refused personas (feeds the route-enumeration guard).</summary>
    public static IEnumerable<object[]> Routes()
    {
        yield return new object[] { "GET", Route, Admins, NotAdmins };
        yield return new object[] { "GET", Route + "/export", Admins, NotAdmins };
    }

    /// <summary>build-platform-audit: every non-Admin persona is 403 on the CSV export too.</summary>
    [Fact]
    public async Task NonAdminPersonas_Are403_OnTheExport()
    {
        foreach (var persona in NotAdmins)
        {
            using var client = await _tenant.ClientAsync(_factory, persona);
            using var response = await client.GetAsync(Route + "/export");
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }
    }

    private async Task AppendAsync(string marker, Guid? tenant, string eventType = "audit.read", string category = "audit", AuditOutcome outcome = AuditOutcome.Granted, Guid? runId = null, Guid? userId = null, DateTimeOffset? at = null)
    {
        var writer = _factory.Services.GetRequiredService<IAuditWriter>();
        await writer.AppendAsync(new AuditEvent
        {
            Category = category,
            EventType = eventType,
            Outcome = outcome,
            TenantId = tenant,
            RunId = runId,
            OccurredAt = at,
            Caller = new AuditCallerContext { PrincipalType = userId is null ? AuditPrincipalType.Service : AuditPrincipalType.User, ClientId = marker, UserId = userId, TenantId = tenant },
            Attributes = eventType == "audit.purged" ? new Dictionary<string, object?> { ["purgedCount"] = 1 } : new Dictionary<string, object?> { ["returned"] = 1 },
        });
    }

    private async Task<JsonElement> GetAsync(PersonaTenant tenant, string query)
    {
        using var client = await tenant.ClientAsync(_factory, "Admin");
        using var response = await client.GetAsync(Route + query);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    /// <summary>No bearer token is 401.</summary>
    [Fact]
    public async Task NoToken_Is401()
    {
        using var client = await _tenant.ClientAsync(_factory, null);
        using var response = await client.GetAsync(Route);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    /// <summary>Every non-Admin persona, and a persona-less member, is 403 and sees nothing.</summary>
    [Fact]
    public async Task NonAdminPersonas_Are403()
    {
        foreach (var persona in NotAdmins)
        {
            using var client = await _tenant.ClientAsync(_factory, persona);
            using var response = await client.GetAsync(Route);
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            Assert.DoesNotContain("items", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }
    }

    /// <summary>A service principal is refused on this person route; the signed host claim in its token is tolerated by validation (403, not 401).</summary>
    [Fact]
    public async Task ServicePrincipal_IsRefused_AndTheHostClaimIsTolerated()
    {
        using var factory = new PrincipalKindHttpTests.PlatformFactory();
        var claims = new[]
        {
            new System.Security.Claims.Claim("sub", "agent-runner"), new System.Security.Claims.Claim("client_id", "agent-runner"),
            new System.Security.Claims.Claim("tenant_id", _tenant.TenantId.ToString()), new System.Security.Claims.Claim("token_use", "service"),
            new System.Security.Claims.Claim("host", "runner-box-7"),
        };
        var now = DateTime.UtcNow;
        var token = new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(
            "agentplatform-agent-runner", "agentplatform-platform-api-internal", claims, now, now.AddMinutes(2),
            new SigningCredentials(new RsaSecurityKey(PrincipalKindHttpTests.PlatformFactory.RunnerKey), SecurityAlgorithms.RsaSha256)));
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await client.GetAsync(Route);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    /// <summary>An Admin sees only their own tenant's rows: not another tenant's, not a row with no tenant, whatever filters they send.</summary>
    [Fact]
    public async Task Admin_SeesOnlyTheirOwnTenant()
    {
        var marker = "http-" + Guid.NewGuid().ToString("N")[..12];
        for (var i = 0; i < 3; i++)
        {
            await AppendAsync(marker, _tenant.TenantId);
        }

        for (var i = 0; i < 2; i++)
        {
            await AppendAsync(marker, _other.TenantId);
        }

        await AppendAsync(marker, null);

        var mine = await GetAsync(_tenant, "?clientId=" + marker);
        var theirs = await GetAsync(_other, "?clientId=" + marker);

        Assert.Equal(3, mine.GetProperty("items").GetArrayLength());
        Assert.All(mine.GetProperty("items").EnumerateArray(), i => Assert.Equal(_tenant.TenantId, i.GetProperty("tenantId").GetGuid()));
        Assert.Equal(2, theirs.GetProperty("items").GetArrayLength());
        Assert.All(theirs.GetProperty("items").EnumerateArray(), i => Assert.Equal(_other.TenantId, i.GetProperty("tenantId").GetGuid()));

        // The unfiltered list of a tenant never contains another tenant's rows or a null-tenant row either.
        var all = await GetAsync(_tenant, "?pageSize=200");
        Assert.All(all.GetProperty("items").EnumerateArray(), i => Assert.Equal(_tenant.TenantId, i.GetProperty("tenantId").GetGuid()));
    }

    /// <summary>Paging: newest first, a cursor walks the whole set, the last page has no cursor; the page size is clamped to 1..200 and a bad outcome is 400.</summary>
    [Fact]
    public async Task Paging_Works_AndTheSizeIsClamped()
    {
        var marker = "page-" + Guid.NewGuid().ToString("N")[..12];
        for (var i = 0; i < 5; i++)
        {
            await AppendAsync(marker, _tenant.TenantId);
        }

        var seen = new List<long>();
        long? cursor = null;
        var pages = 0;
        do
        {
            var page = await GetAsync(_tenant, $"?clientId={marker}&pageSize=2" + (cursor is null ? string.Empty : "&cursor=" + cursor));
            var items = page.GetProperty("items");
            Assert.True(items.GetArrayLength() <= 2);
            seen.AddRange(items.EnumerateArray().Select(i => i.GetProperty("sequence").GetInt64()));
            cursor = page.GetProperty("nextCursor").ValueKind == JsonValueKind.Null ? null : page.GetProperty("nextCursor").GetInt64();
            pages++;
        }
        while (cursor is not null && pages < 10);

        Assert.Equal(3, pages);
        Assert.Equal(5, seen.Count);
        Assert.Equal(seen.OrderByDescending(s => s).ToList(), seen);

        using var client = await _tenant.ClientAsync(_factory, "Admin");
        var big = await client.GetFromJsonAsync<JsonElement>(Route + "?pageSize=100000");
        Assert.True(big.GetProperty("items").GetArrayLength() <= AuditQuery.MaxPageSize);
        using var bad = await client.GetAsync(Route + "?outcome=Maybe");
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
    }

    /// <summary>The filters narrow the result: category, event type, outcome, run, user, time window.</summary>
    [Fact]
    public async Task Filters_Narrow_TheResult()
    {
        var marker = "filter-" + Guid.NewGuid().ToString("N")[..12];
        var run = Guid.NewGuid();
        var user = Guid.NewGuid();
        var old = DateTimeOffset.UtcNow.AddDays(-3);
        await AppendAsync(marker, _tenant.TenantId, outcome: AuditOutcome.Denied, runId: run, at: old);
        await AppendAsync(marker, _tenant.TenantId, outcome: AuditOutcome.Granted, userId: user);
        await AppendAsync(marker, _tenant.TenantId, eventType: "audit.purged", outcome: AuditOutcome.Granted);

        async Task<int> Count(string query) => (await GetAsync(_tenant, $"?clientId={marker}&{query}")).GetProperty("items").GetArrayLength();

        Assert.Equal(3, await Count("category=audit"));
        Assert.Equal(0, await Count("category=credentials"));
        Assert.Equal(2, await Count("eventType=audit.read"));
        Assert.Equal(1, await Count("eventType=audit.purged"));
        Assert.Equal(1, await Count("outcome=Denied"));
        Assert.Equal(2, await Count("outcome=granted"));
        Assert.Equal(1, await Count("runId=" + run));
        Assert.Equal(1, await Count("userId=" + user));
        Assert.Equal(2, await Count("from=" + Uri.EscapeDataString(DateTimeOffset.UtcNow.AddDays(-1).ToString("O"))));
        Assert.Equal(1, await Count("to=" + Uri.EscapeDataString(DateTimeOffset.UtcNow.AddDays(-1).ToString("O"))));
    }

    /// <summary>Reading the audit log is itself audited, with the reader's user id (never an email) and the persona held at the time.</summary>
    [Fact]
    public async Task ReadingTheLog_IsAudited_WithUserAndPersona()
    {
        await GetAsync(_tenant, "?pageSize=1&category=audit");
        var admin = _tenant.Users["Admin"];

        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        await using var command = new SqlCommand("SELECT TOP (1) PrincipalType, PersonaAtTime, TenantId, ClientId, CallerIp, CalledService, Attributes FROM audit.AuditEvents WHERE EventType = 'audit.read' AND UserId = @u ORDER BY Sequence DESC", connection);
        command.Parameters.AddWithValue("@u", admin);
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        Assert.Equal("User", reader.GetString(0));
        Assert.Equal("Admin", reader.GetString(1));
        Assert.Equal(_tenant.TenantId, reader.GetGuid(2));
        Assert.True(reader.IsDBNull(3));
        Assert.Equal("platform-api", reader.GetString(5));
        Assert.Contains("\"filterCategory\":\"audit\"", reader.GetString(6), StringComparison.Ordinal);
    }
}
