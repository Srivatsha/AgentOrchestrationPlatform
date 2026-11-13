// File: AdminUsersHttpTests.cs
// HTTP tests (real host, real JWT validation, real database personas) for the Admin-only user administration
// routes of build-admin-users: GET /api/v1/admin/users (search) and GET /api/v1/admin/personas/holders.
// Proven here: only the Admin persona (personas.manage) may call them (every other persona, and a persona-less
// member, is 403; no token is 401); the tenant comes from the token so another tenant's users never appear;
// email appears on these routes and on NO other route a non-Admin can reach (the Studio name-only directory);
// search matches name and email and treats LIKE wildcards literally; the persona holders list names who holds
// what; and the last-Admin guard answers a distinct 409 with the machine-readable code LAST_ADMIN.

using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace AgentPlatform.WebApiGateway.Tests.Integration;

public sealed class AdminUsersHttpTests : IClassFixture<AuthAndHealthIntegrationTests.GatewayFactory>, IAsyncLifetime
{
    private static readonly string[] Admins = { "Admin" };
    private static readonly string[] NotAdmins = { "Project Owner", "Author", "Approver", "Viewer", PersonaTenant.None };

    private readonly WebApplicationFactory<Program> _factory;
    private PersonaTenant _tenant = null!;
    private PersonaTenant _other = null!;

    public AdminUsersHttpTests(AuthAndHealthIntegrationTests.GatewayFactory factory)
    {
        _factory = factory;
    }

    public async Task InitializeAsync()
    {
        _tenant = await PersonaTenant.CreateAsync();
        _other = await PersonaTenant.CreateAsync();
    }

    public Task DisposeAsync() => Task.CompletedTask;

    /// <summary>The Admin-only routes: method, path, admitted personas, refused personas (feeds the route-enumeration guard).</summary>
    public static IEnumerable<object[]> Routes()
    {
        yield return new object[] { "GET", "/api/v1/admin/users", Admins, NotAdmins };
        yield return new object[] { "GET", "/api/v1/admin/personas/holders", Admins, NotAdmins };
    }

    [Theory]
    [MemberData(nameof(Routes))]
    public async Task NoToken_Is401(string method, string path, string[] admitted, string[] refused)
    {
        _ = (admitted, refused);
        using var client = await _tenant.ClientAsync(_factory, null);
        using var response = await client.SendAsync(new HttpRequestMessage(new HttpMethod(method), path));
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Theory]
    [MemberData(nameof(Routes))]
    public async Task RefusedPersonas_Are403_AndSeeNoEmail(string method, string path, string[] admitted, string[] refused)
    {
        _ = admitted;
        foreach (var persona in refused)
        {
            using var client = await _tenant.ClientAsync(_factory, persona);
            using var response = await client.SendAsync(new HttpRequestMessage(new HttpMethod(method), path));
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            Assert.DoesNotContain("@", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }
    }

    [Theory]
    [MemberData(nameof(Routes))]
    public async Task Admin_Gets200(string method, string path, string[] admitted, string[] refused)
    {
        _ = refused;
        foreach (var persona in admitted)
        {
            using var client = await _tenant.ClientAsync(_factory, persona);
            using var response = await client.SendAsync(new HttpRequestMessage(new HttpMethod(method), path));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
    }

    /// <summary>The user list is the caller's tenant only, carries email and personas, and a user of another tenant never appears.</summary>
    [Fact]
    public async Task UserList_IsTenantScoped_WithEmailAndPersonas()
    {
        using var admin = await _tenant.ClientAsync(_factory, "Admin");
        var users = JsonDocument.Parse(await admin.GetStringAsync("/api/v1/admin/users")).RootElement;

        var ids = users.EnumerateArray().Select(u => u.GetProperty("userId").GetGuid()).ToHashSet();
        Assert.True(_tenant.Users.Values.All(ids.Contains), "every member of the tenant is listed");
        Assert.True(_other.Users.Values.All(id => !ids.Contains(id)), "no user of another tenant is listed");

        var author = users.EnumerateArray().Single(u => u.GetProperty("userId").GetGuid() == _tenant.Users["Author"]);
        Assert.Contains("@", author.GetProperty("email").GetString(), StringComparison.Ordinal);
        Assert.Equal("Active", author.GetProperty("status").GetString());
        Assert.Contains("Author", author.GetProperty("personas").EnumerateArray().Select(p => p.GetProperty("name").GetString()));

        var none = users.EnumerateArray().Single(u => u.GetProperty("userId").GetGuid() == _tenant.Users[PersonaTenant.None]);
        Assert.Equal("NoPersona", none.GetProperty("status").GetString());
        Assert.Empty(none.GetProperty("personas").EnumerateArray());
    }

    /// <summary>Search matches display name or email (case-insensitive contains) inside the tenant, and wildcard characters are literal.</summary>
    [Fact]
    public async Task UserList_Search_MatchesNameOrEmail_AndTreatsWildcardsLiterally()
    {
        using var admin = await _tenant.ClientAsync(_factory, "Admin");
        var all = JsonDocument.Parse(await admin.GetStringAsync("/api/v1/admin/users")).RootElement;
        var sample = all.EnumerateArray().First(u => u.GetProperty("userId").GetGuid() == _tenant.Users["Viewer"]);
        var email = sample.GetProperty("email").GetString()!;

        var byEmail = JsonDocument.Parse(await admin.GetStringAsync($"/api/v1/admin/users?search={Uri.EscapeDataString(email.ToUpperInvariant())}")).RootElement;
        Assert.Single(byEmail.EnumerateArray());
        Assert.Equal(_tenant.Users["Viewer"], byEmail[0].GetProperty("userId").GetGuid());

        var wildcard = JsonDocument.Parse(await admin.GetStringAsync("/api/v1/admin/users?search=%25")).RootElement;
        Assert.Empty(wildcard.EnumerateArray());

        var nobody = JsonDocument.Parse(await admin.GetStringAsync($"/api/v1/admin/users?search={Guid.NewGuid():N}")).RootElement;
        Assert.Empty(nobody.EnumerateArray());
    }

    /// <summary>Email is returned by the Admin route only: the name-only Studio directory every viewer can read carries no email.</summary>
    [Fact]
    public async Task Email_NeverAppearsOnTheStudioDirectory_ForAnyPersona()
    {
        foreach (var persona in new[] { "Admin", "Author", "Viewer" })
        {
            using var client = await _tenant.ClientAsync(_factory, persona);
            var body = await client.GetStringAsync("/api/v1/workflow-studio/directory/members");
            Assert.DoesNotContain("@", body, StringComparison.Ordinal);
            Assert.DoesNotContain("email", body, StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>Persona holders lists every persona, with the people who hold it (names only) and an empty list for a persona nobody holds.</summary>
    [Fact]
    public async Task PersonaHolders_ListsWhoHoldsWhat_WithoutEmail()
    {
        using var admin = await _tenant.ClientAsync(_factory, "Admin");
        var text = await admin.GetStringAsync("/api/v1/admin/personas/holders");
        Assert.DoesNotContain("@", text, StringComparison.Ordinal);
        var personas = JsonDocument.Parse(text).RootElement;

        var adminPersona = personas.EnumerateArray().Single(p => p.GetProperty("personaName").GetString() == "Admin");
        Assert.Contains(_tenant.Users["Admin"], adminPersona.GetProperty("holders").EnumerateArray().Select(h => h.GetProperty("userId").GetGuid()));
        Assert.DoesNotContain(_other.Users["Admin"], adminPersona.GetProperty("holders").EnumerateArray().Select(h => h.GetProperty("userId").GetGuid()));
    }

    /// <summary>Revoking the sole Admin is refused with a distinct 409 and the machine-readable code LAST_ADMIN; with a second Admin it succeeds.</summary>
    [Fact]
    public async Task RevokingTheLastAdmin_Is409_WithCodeLastAdmin_AndSucceedsWithASecondAdmin()
    {
        using var admin = await _tenant.ClientAsync(_factory, "Admin");
        var adminRole = await PersonaTenant.ScalarGuidAsync("SELECT RoleId FROM tenancy.Roles WHERE Name = 'Admin'");

        var refused = await admin.PostAsJsonAsync("/api/v1/personas/revoke", new { userId = _tenant.Users["Admin"], personaRoleId = adminRole });
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        var problem = JsonDocument.Parse(await refused.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal("LAST_ADMIN", problem.GetProperty("code").GetString());
        Assert.Equal(1, await PersonaTenant.ScalarAsync(
            "SELECT COUNT(*) FROM tenancy.TenantUserRoles WHERE TenantId = @T AND RoleId = @R", ("@T", _tenant.TenantId), ("@R", adminRole)));

        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsJsonAsync("/api/v1/personas/assign", new { userId = _tenant.Users["Author"], personaRoleId = adminRole })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsJsonAsync("/api/v1/personas/revoke", new { userId = _tenant.Users["Admin"], personaRoleId = adminRole })).StatusCode);
    }
}
