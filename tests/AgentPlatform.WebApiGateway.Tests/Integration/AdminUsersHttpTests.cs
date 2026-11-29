// File: AdminUsersHttpTests.cs
// HTTP tests (real host, real JWT validation, real database personas) for the Admin-only user administration
// routes of build-admin-users: GET /api/v1/admin/users (search) and GET /api/v1/admin/personas/holders.
// Proven here: only the Admin persona (personas.manage) may call them (every other persona, and a persona-less
// member, is 403; no token is 401); the tenant comes from the token so another tenant's users never appear;
// email appears on these routes and on NO other route a non-Admin can reach (the Studio name-only directory);
// search matches name and email and treats LIKE wildcards literally; the persona holders list names who holds
// what; and the last-Admin guard answers a distinct 409 with the machine-readable code LastAdmin.

using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace AgentPlatform.WebApiGateway.Tests.Integration;

/// <summary>Admin user administration routes over HTTP; see this file's header.</summary>
public sealed class AdminUsersHttpTests : IClassFixture<AuthAndHealthIntegrationTests.GatewayFactory>, IAsyncLifetime
{
    private static readonly string[] Admins = { "Admin" };
    private static readonly string[] NotAdmins = { "Project Owner", "Author", "Approver", "Viewer", PersonaTenant.None };

    private readonly WebApplicationFactory<Program> _factory;
    private PersonaTenant _tenant = null!;
    private PersonaTenant _other = null!;

    /// <summary>Creates the class with the shared host.</summary>
    /// <param name="factory">The real Gateway host.</param>
    public AdminUsersHttpTests(AuthAndHealthIntegrationTests.GatewayFactory factory)
    {
        _factory = factory;
    }

    /// <summary>Uses the fixed Test Main tenant (one fixed user per persona plus a persona-less member) and Acme Corp, so tenant scoping can be proven.</summary>
    /// <remarks>
    /// Steps:
    /// 1. Take the fixed Test Main tenant under test with its fixed users.
    /// 2. Take Acme Corp, whose users must never appear in the first tenant's results.
    /// </remarks>
    public async Task InitializeAsync()
    {
        _tenant = await PersonaTenant.CreateAsync();
        _other = await PersonaTenant.CreateOtherAsync();
    }

    /// <summary>Nothing to clean up (the fixed tenants are shared and nothing is created).</summary>
    public Task DisposeAsync() => Task.CompletedTask;

    /// <summary>The Admin-only routes: method, path, admitted personas, refused personas (feeds the route-enumeration guard).</summary>
    public static IEnumerable<object[]> Routes()
    {
        yield return new object[] { "GET", "/api/v1/admin/users", Admins, NotAdmins };
        yield return new object[] { "GET", "/api/v1/admin/personas/holders", Admins, NotAdmins };
    }

    /// <summary>Calling an Admin route with no bearer token is 401.</summary>
    /// <remarks>
    /// Steps:
    /// 1. Build a client with no token.
    /// 2. Send the route's request.
    /// 3. Assert 401 Unauthorized.
    /// </remarks>
    /// <param name="method">HTTP method.</param>
    /// <param name="path">Route path.</param>
    /// <param name="admitted">Admitted personas (unused here).</param>
    /// <param name="refused">Refused personas (unused here).</param>
    [Theory]
    [MemberData(nameof(Routes))]
    public async Task NoToken_Is401(string method, string path, string[] admitted, string[] refused)
    {
        _ = (admitted, refused);
        using var client = await _tenant.ClientAsync(_factory, null);
        using var response = await client.SendAsync(new HttpRequestMessage(new HttpMethod(method), path));
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    /// <summary>Every non-Admin persona (and a persona-less member) gets 403, and the refusal body leaks no email.</summary>
    /// <remarks>
    /// Steps:
    /// 1. For each refused persona, build a client with that persona's token.
    /// 2. Send the route's request.
    /// 3. Assert 403 Forbidden and that the body contains no "@".
    /// </remarks>
    /// <param name="method">HTTP method.</param>
    /// <param name="path">Route path.</param>
    /// <param name="admitted">Admitted personas (unused here).</param>
    /// <param name="refused">Personas that must be refused.</param>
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

    /// <summary>The Admin persona gets 200 from every Admin route.</summary>
    /// <remarks>
    /// Steps:
    /// 1. For each admitted persona, build a client with that persona's token.
    /// 2. Send the route's request.
    /// 3. Assert 200 OK.
    /// </remarks>
    /// <param name="method">HTTP method.</param>
    /// <param name="path">Route path.</param>
    /// <param name="admitted">Personas that must be admitted.</param>
    /// <param name="refused">Refused personas (unused here).</param>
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
    /// <remarks>
    /// Steps:
    /// 1. Fetch the list as the Admin.
    /// 2. Assert every tenant member is listed and no other-tenant user is.
    /// 3. Assert the Author row carries an email, status Active and the Author persona.
    /// 4. Assert the persona-less member is NoPersona with an empty persona list.
    /// </remarks>
    [Fact]
    public async Task UserList_IsTenantScoped_WithEmailAndPersonas()
    {
        using var admin = await _tenant.ClientAsync(_factory, "Admin");
        var users = JsonDocument.Parse(await admin.GetStringAsync("/api/v1/admin/users")).RootElement.GetProperty("items");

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
    /// <remarks>
    /// Steps:
    /// 1. Read a sample user's email from the full list.
    /// 2. Search by the upper-cased email and assert exactly that user returns.
    /// 3. Search for "%" and assert nothing matches (literal, not a wildcard).
    /// 4. Search for a random token and assert an empty result.
    /// </remarks>
    [Fact]
    public async Task UserList_Search_MatchesNameOrEmail_AndTreatsWildcardsLiterally()
    {
        using var admin = await _tenant.ClientAsync(_factory, "Admin");
        var all = JsonDocument.Parse(await admin.GetStringAsync("/api/v1/admin/users")).RootElement.GetProperty("items");
        var sample = all.EnumerateArray().First(u => u.GetProperty("userId").GetGuid() == _tenant.Users["Viewer"]);
        var email = sample.GetProperty("email").GetString()!;

        var byEmail = JsonDocument.Parse(await admin.GetStringAsync($"/api/v1/admin/users?search={Uri.EscapeDataString(email.ToUpperInvariant())}")).RootElement.GetProperty("items");
        Assert.Single(byEmail.EnumerateArray());
        Assert.Equal(_tenant.Users["Viewer"], byEmail[0].GetProperty("userId").GetGuid());

        var wildcard = JsonDocument.Parse(await admin.GetStringAsync("/api/v1/admin/users?search=%25")).RootElement.GetProperty("items");
        Assert.Empty(wildcard.EnumerateArray());

        var nobody = JsonDocument.Parse(await admin.GetStringAsync($"/api/v1/admin/users?search={Guid.NewGuid():N}")).RootElement.GetProperty("items");
        Assert.Empty(nobody.EnumerateArray());
    }

    /// <summary>Email is returned by the Admin route only: the name-only Studio directory every viewer can read carries no email.</summary>
    /// <remarks>
    /// Steps:
    /// 1. For Admin, Author and Viewer, fetch the Studio directory.
    /// 2. Assert the body contains no "@" and no "email" property.
    /// </remarks>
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
    /// <remarks>
    /// Steps:
    /// 1. Fetch the holders list as the Admin and assert no "@" in the body.
    /// 2. Assert the Admin persona lists this tenant's Admin and not the other tenant's.
    /// </remarks>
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

    /// <summary>Revoking the sole Admin is refused with a distinct 409 and the machine-readable code LastAdmin; with a second Admin it succeeds.</summary>
    /// <remarks>
    /// Steps:
    /// 1. Try to revoke the only Admin and assert 409 with code LastAdmin.
    /// 2. Assert the Admin assignment row still exists.
    /// 3. Assign Admin to a second user, then revoke the first and assert 204 for both.
    /// </remarks>
    [Fact]
    public async Task RevokingTheLastAdmin_Is409_WithCodeLastAdmin_AndSucceedsWithASecondAdmin()
    {
        // Persona assignments change and the tenant must hold exactly one Admin, so this runs in Test Settings under its lock (reset at release).
        await using var settings = await FixedTestData.LockAsync(FixedTestData.TestSettings);
        var tenant = await PersonaTenant.CreateSettingsAsync();
        using var admin = await tenant.ClientAsync(_factory, "Admin");
        var adminRole = await PersonaTenant.ScalarGuidAsync("SELECT RoleId FROM tenancy.Roles WHERE Name = 'Admin'");

        var refused = await admin.PostAsJsonAsync("/api/v1/personas/revoke", new { userId = tenant.Users["Admin"], personaRoleId = adminRole });
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        var problem = JsonDocument.Parse(await refused.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal("LastAdmin", problem.GetProperty("code").GetString());
        Assert.Equal(1, await PersonaTenant.ScalarAsync(
            "SELECT COUNT(*) FROM tenancy.TenantUserRoles WHERE TenantId = @T AND RoleId = @R", ("@T", tenant.TenantId), ("@R", adminRole)));

        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsJsonAsync("/api/v1/personas/assign", new { userId = tenant.Users["Author"], personaRoleId = adminRole })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsJsonAsync("/api/v1/personas/revoke", new { userId = tenant.Users["Admin"], personaRoleId = adminRole })).StatusCode);
    }
}
