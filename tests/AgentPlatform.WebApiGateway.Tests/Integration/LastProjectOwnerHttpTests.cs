// File: LastProjectOwnerHttpTests.cs
// build-membership-hardening, last-owner guard: end-to-end proof through the real Gateway host and the real SQL database
// that removing or demoting the only Project Owner member of a project is refused with HTTP 409 and the machine-readable
// problem extension code "last_project_owner" (even when the caller is a tenant Admin), and that the Admin can still
// assign a new owner first and then remove the old one. The store-level race and persona cases are covered in
// AgentPlatform.ProjectsService.Tests (LastProjectOwnerGuardIntegrationTests); this file proves the HTTP mapping.

using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Xunit;

namespace AgentPlatform.WebApiGateway.Tests.Integration;

/// <summary>The last-owner guard over HTTP; see this file's header.</summary>
public sealed class LastProjectOwnerHttpTests : IClassFixture<AuthAndHealthIntegrationTests.GatewayFactory>, IAsyncLifetime
{
    private readonly WebApplicationFactory<Program> _factory;
    private PersonaTenant _t = null!;
    private Guid _project;
    private Guid _owner;
    private Guid _successor;

    /// <summary>Creates the class over the shared real host.</summary>
    /// <param name="factory">The real Gateway host.</param>
    public LastProjectOwnerHttpTests(AuthAndHealthIntegrationTests.GatewayFactory factory) => _factory = factory;

    /// <summary>Seeds a tenant, a project whose only owner member is one user, and a second user who could succeed them.</summary>
    public async Task InitializeAsync()
    {
        _t = await PersonaTenant.CreateAsync();
        _owner = _t.Users["Project Owner"];
        _successor = _t.Users["Author"];
        _project = Guid.NewGuid();
        await ExecAsync("INSERT INTO projects.Projects (ProjectId, TenantId, Name, StatusId, CreatedBy, CreatedAt) VALUES (@P, @T, @N, 1, @U, SYSUTCDATETIME());",
            ("@P", _project), ("@T", _t.TenantId), ("@N", $"lastowner-{_project:N}"), ("@U", _t.Users["Admin"]));
        await ExecAsync("INSERT INTO projects.ProjectMembers (ProjectId, UserId, RoleId, AddedAt, TenantId) SELECT @P, @U, RoleId, SYSUTCDATETIME(), @T FROM tenancy.Roles WHERE Name = 'Project Owner';",
            ("@P", _project), ("@U", _owner), ("@T", _t.TenantId));
    }

    /// <summary>Nothing to clean up (throwaway tenant).</summary>
    public Task DisposeAsync() => Task.CompletedTask;

    /// <summary>An Admin removing the only owner gets 409 with code last_project_owner and the owner stays a member.</summary>
    [Fact]
    public async Task Remove_LastOwner_AsAdmin_Is409_WithCode()
    {
        using var client = await _t.ClientAsync(_factory, "Admin");
        using var response = await client.DeleteAsync($"/api/v1/projects/{_project}/members/{_owner}");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("last_project_owner", (await ReadAsync(response)).GetProperty("code").GetString());
        Assert.Equal(1, await OwnerCountAsync());
    }

    /// <summary>An Admin changing the only owner to Author gets 409 with code last_project_owner and the persona is unchanged.</summary>
    [Fact]
    public async Task Demote_LastOwner_AsAdmin_Is409_WithCode()
    {
        var author = await PersonaTenant.ScalarGuidAsync("SELECT RoleId FROM tenancy.Roles WHERE Name = 'Author'");
        using var client = await _t.ClientAsync(_factory, "Admin");
        using var response = await client.PostAsJsonAsync($"/api/v1/projects/{_project}/members", new { userId = _owner, personaRoleId = author });

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("last_project_owner", (await ReadAsync(response)).GetProperty("code").GetString());
        Assert.Equal(1, await OwnerCountAsync());
    }

    /// <summary>The Admin workflow works: assign a new owner (204), then remove the old owner (204).</summary>
    [Fact]
    public async Task AssignNewOwnerFirst_ThenRemoveOldOwner_Succeeds()
    {
        var ownerRole = await PersonaTenant.ScalarGuidAsync("SELECT RoleId FROM tenancy.Roles WHERE Name = 'Project Owner'");
        using var client = await _t.ClientAsync(_factory, "Admin");

        using var add = await client.PostAsJsonAsync($"/api/v1/projects/{_project}/members", new { userId = _successor, personaRoleId = ownerRole });
        Assert.Equal(HttpStatusCode.NoContent, add.StatusCode);

        using var remove = await client.DeleteAsync($"/api/v1/projects/{_project}/members/{_owner}");
        Assert.Equal(HttpStatusCode.NoContent, remove.StatusCode);
        Assert.Equal(1, await OwnerCountAsync());
    }

    /// <summary>Reads a response body as JSON.</summary>
    /// <param name="response">The response.</param>
    private static async Task<JsonElement> ReadAsync(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();

    /// <summary>Counts the project's Project Owner member rows straight from the table.</summary>
    private async Task<long> OwnerCountAsync() =>
        await PersonaTenant.ScalarAsync("SELECT COUNT(*) FROM projects.ProjectMembers pm JOIN tenancy.Roles r ON r.RoleId = pm.RoleId WHERE pm.ProjectId = @P AND r.Name = 'Project Owner'", ("@P", _project));

    /// <summary>Executes one parameterized statement against the test database.</summary>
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
