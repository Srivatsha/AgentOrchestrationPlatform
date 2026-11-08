// File: PersonaTenant.cs
// Shared setup for the Gateway's persona-based HTTP permission tests: one throwaway tenant with one user
// per seeded persona (Admin, Project Owner, Author, Approver, Viewer) plus a member holding no persona,
// identity-only bearer tokens from the dev issuer (sub and tenant_id, no role), and a scalar SQL helper
// so a test can prove a refused write persisted nothing. Everything is real: the host, the JWT
// validation, the permission handler and the database personas.

using System.Net.Http.Headers;
using System.Net.Http.Json;
using AgentPlatform.WebApiGateway.Api.Contracts;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;

namespace AgentPlatform.WebApiGateway.Tests.Integration;

/// <summary>A throwaway tenant with one user per persona; see this file's header.</summary>
public sealed class PersonaTenant
{
    /// <summary>The persona label for a tenant member who holds no persona at all.</summary>
    public const string None = "None";

    /// <summary>The five seeded personas.</summary>
    public static readonly string[] Personas = { "Admin", "Project Owner", "Author", "Approver", "Viewer" };

    private PersonaTenant(Guid tenantId, Dictionary<string, Guid> users)
    {
        TenantId = tenantId;
        Users = users;
    }

    /// <summary>The tenant every user belongs to.</summary>
    public Guid TenantId { get; }

    /// <summary>User id by persona label (the five personas and <see cref="None"/>).</summary>
    public Dictionary<string, Guid> Users { get; }

    /// <summary>Creates the tenant and its six users.</summary>
    /// <returns>The seeded tenant.</returns>
    public static async Task<PersonaTenant> CreateAsync()
    {
        var (tenantId, firstUser) = await TestSupport.CreateTestTenantAsync();
        await TestSupport.GrantPersonaAsync(tenantId, firstUser, "Admin");
        var users = new Dictionary<string, Guid> { ["Admin"] = firstUser };
        foreach (var persona in Personas.Skip(1))
        {
            users[persona] = await TestSupport.CreateUserWithPersonaAsync(tenantId, persona);
        }

        users[None] = await TestSupport.CreateUserWithPersonaAsync(tenantId, null);
        return new PersonaTenant(tenantId, users);
    }

    /// <summary>Builds a client carrying an identity-only token for the persona's user, or no token when <paramref name="persona"/> is null.</summary>
    /// <param name="factory">The real host.</param>
    /// <param name="persona">A persona label, <see cref="None"/>, or null for an anonymous client.</param>
    /// <returns>The configured client; it also sends a fresh Idempotency-Key.</returns>
    public async Task<HttpClient> ClientAsync(WebApplicationFactory<Program> factory, string? persona)
    {
        var client = factory.CreateClient();
        if (persona is not null)
        {
            var tokenResponse = await client.PostAsJsonAsync("/api/v1/dev-auth/token", new DevTokenHttpRequest(Users[persona], TenantId));
            tokenResponse.EnsureSuccessStatusCode();
            var token = (await tokenResponse.Content.ReadFromJsonAsync<DevTokenHttpResponse>())!.AccessToken;
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        client.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString());
        return client;
    }

    /// <summary>Runs a single-value SQL query and returns the value as a long.</summary>
    /// <param name="sql">Parameterized SQL returning one integer.</param>
    /// <param name="parameters">Named parameters.</param>
    /// <returns>The scalar.</returns>
    public static async Task<long> ScalarAsync(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return Convert.ToInt64(await command.ExecuteScalarAsync());
    }

    /// <summary>Runs a single-value SQL query returning one uniqueidentifier.</summary>
    /// <param name="sql">Parameterized SQL returning one GUID.</param>
    /// <param name="parameters">Named parameters.</param>
    /// <returns>The GUID.</returns>
    public static async Task<Guid> ScalarGuidAsync(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return (Guid)(await command.ExecuteScalarAsync())!;
    }

    /// <summary>Inserts a live workflow definition in the tenant, returning its id.</summary>
    /// <returns>The new workflow id.</returns>
    public async Task<Guid> CreateWorkflowAsync()
    {
        var workflowId = Guid.NewGuid();
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "INSERT INTO registry.WorkflowDefinitions (WorkflowId, TenantId, Name, CreatedBy, CreatedAt) VALUES (@W, @T, @N, @U, SYSUTCDATETIME());";
        command.Parameters.AddWithValue("@W", workflowId);
        command.Parameters.AddWithValue("@T", TenantId);
        command.Parameters.AddWithValue("@N", $"persona-test-{workflowId:N}");
        command.Parameters.AddWithValue("@U", Users["Admin"]);
        await command.ExecuteNonQueryAsync();
        return workflowId;
    }
}
