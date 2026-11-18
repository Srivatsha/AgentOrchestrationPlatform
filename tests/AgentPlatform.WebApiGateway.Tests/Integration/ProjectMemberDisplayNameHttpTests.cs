// File: ProjectMemberDisplayNameHttpTests.cs
// build-membership-hardening, member list: GET /api/v1/projects/{id}/members returns each member's display name, resolved
// server-side through the tenant's own user directory, so the Console never has to show "Unknown user" for a real member.
// Proven through the real Gateway host and the real database. Email is deliberately not returned (the directory is
// name-only and every project member may read this list). The database itself (FK_ProjectMembers_TenantUser) refuses a
// member row for a user outside the tenant, and the name join is also constrained to the tenant's own user rows.

using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Xunit;

namespace AgentPlatform.WebApiGateway.Tests.Integration;

/// <summary>Member display names over HTTP; see this file's header.</summary>
public sealed class ProjectMemberDisplayNameHttpTests : IClassFixture<AuthAndHealthIntegrationTests.GatewayFactory>, IAsyncLifetime
{
    private readonly WebApplicationFactory<Program> _factory;
    private PersonaTenant _t = null!;
    private Guid _project, _author, _owner;

    /// <summary>Creates the class over the shared real host.</summary>
    /// <param name="factory">The real Gateway host.</param>
    public ProjectMemberDisplayNameHttpTests(AuthAndHealthIntegrationTests.GatewayFactory factory) => _factory = factory;

    /// <summary>Seeds a project with two named members.</summary>
    public async Task InitializeAsync()
    {
        _t = await PersonaTenant.CreateAsync();
        _author = _t.Users["Author"];
        _owner = _t.Users["Project Owner"];
        _project = Guid.NewGuid();

        await ExecAsync("UPDATE tenancy.Users SET DisplayName = @N WHERE UserId = @U;", ("@N", "Alice Author"), ("@U", _author));
        await ExecAsync("UPDATE tenancy.Users SET DisplayName = @N WHERE UserId = @U;", ("@N", "Oscar Owner"), ("@U", _owner));
        await ExecAsync("INSERT INTO projects.Projects (ProjectId, TenantId, Name, StatusId, CreatedBy, CreatedAt) VALUES (@P, @T, @N, 1, @U, SYSUTCDATETIME());",
            ("@P", _project), ("@T", _t.TenantId), ("@N", $"names-{_project:N}"), ("@U", _t.Users["Admin"]));
        foreach (var (user, role) in new[] { (_author, "Author"), (_owner, "Project Owner") })
        {
            await ExecAsync("INSERT INTO projects.ProjectMembers (ProjectId, UserId, RoleId, AddedAt, TenantId) SELECT @P, @U, RoleId, SYSUTCDATETIME(), @T FROM tenancy.Roles WHERE Name = @R;",
                ("@P", _project), ("@U", user), ("@T", _t.TenantId), ("@R", role));
        }
    }

    /// <summary>Nothing to clean up (throwaway tenants).</summary>
    public Task DisposeAsync() => Task.CompletedTask;

    /// <summary>Every member carries its display name and no email address is returned.</summary>
    [Fact]
    public async Task ListMembers_ReturnsDisplayNames_AndNoEmail()
    {
        using var client = await _t.ClientAsync(_factory, "Admin");
        using var response = await client.GetAsync($"/api/v1/projects/{_project}/members");
        var text = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var rows = JsonDocument.Parse(text).RootElement.GetProperty("items").EnumerateArray().ToDictionary(r => r.GetProperty("userId").GetGuid());
        Assert.Equal("Alice Author", rows[_author].GetProperty("displayName").GetString());
        Assert.Equal("Oscar Owner", rows[_owner].GetProperty("displayName").GetString());
        Assert.DoesNotContain("@webapigateway.tests.local", text);
    }

    /// <summary>A member of the project (not an Admin) reads the same names; a non-member gets the usual 404.</summary>
    [Fact]
    public async Task ListMembers_AsMember_ReturnsNames_AsNonMember_Is404()
    {
        using var member = await _t.ClientAsync(_factory, "Author");
        using var ok = await member.GetAsync($"/api/v1/projects/{_project}/members");
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Contains("Oscar Owner", await ok.Content.ReadAsStringAsync());

        using var outsider = await _t.ClientAsync(_factory, "Viewer");
        using var hidden = await outsider.GetAsync($"/api/v1/projects/{_project}/members");
        Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
    }

    /// <summary>Executes one parameterized statement.</summary>
    /// <param name="sql">The statement.</param>
    /// <param name="parameters">Named parameters.</param>
    private static async Task ExecAsync(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        await command.ExecuteNonQueryAsync();
    }
}
