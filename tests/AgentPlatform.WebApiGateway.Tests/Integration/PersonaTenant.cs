// File: PersonaTenant.cs
// Shared setup for the Gateway's persona-based HTTP permission tests: the fixed Test Main tenant (tests/Shared/FixedTestData.cs) with its one user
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

/// <summary>
/// Locks the fixed tenants of a test that counts whole-tenant rows: Test Isolation as the tenant under test (users "Admin" and "Author") and, when asked,
/// Test Settings as the second tenant (users "Admin", "Author", "Approver", "Viewer"). Settings is taken first, then Isolation, and they are released in the
/// opposite order; disposing purges the workflow, run and asset rows the test left in each tenant and resets both.
/// </summary>
public sealed class TenantPair : IAsyncDisposable
{
    private readonly TestSupport.IsolationLock? _settings;
    private readonly TestSupport.IsolationLock _isolation;

    private TenantPair(TestSupport.IsolationLock? settings, TestSupport.IsolationLock isolation, PersonaTenant tenant, PersonaTenant? other)
    {
        _settings = settings;
        _isolation = isolation;
        Tenant = tenant;
        Other = other;
    }

    /// <summary>The tenant under test: Test Isolation.</summary>
    public PersonaTenant Tenant { get; }

    /// <summary>The second tenant: Test Settings, or null when it was not asked for.</summary>
    public PersonaTenant? Other { get; }

    /// <summary>Takes the locks and builds the persona tenants.</summary>
    /// <param name="withOther">True to also lock Test Settings as the second tenant.</param>
    /// <returns>The held pair; dispose it (await using) at the end of the test.</returns>
    /// <remarks>Steps: 1. Lock Settings (when asked), then Isolation. 2. Build the persona tenants over the fixed users.</remarks>
    public static async Task<TenantPair> AcquireAsync(bool withOther)
    {
        var settings = withOther ? await TestSupport.IsolationLock.AcquireAsync(FixedTestData.TestSettings) : null;
        var isolation = await TestSupport.IsolationLock.AcquireAsync();
        var other = withOther ? await PersonaTenant.CreateSettingsAsync() : null;
        return new TenantPair(settings, isolation, await PersonaTenant.CreateIsolationAsync(), other);
    }

    /// <summary>Releases Isolation, then Settings (each purges its rows and resets the tenant).</summary>
    /// <returns>A task that completes when both are released.</returns>
    public async ValueTask DisposeAsync()
    {
        try
        {
            await _isolation.DisposeAsync();
        }
        finally
        {
            if (_settings is not null)
            {
                await _settings.DisposeAsync();
            }
        }
    }
}

/// <summary>The fixed Test Main tenant with one fixed user per persona; see this file's header.</summary>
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

    /// <summary>Wraps a fixed tenant and a label-to-user map (used by <see cref="HeldTenants"/>).</summary>
    /// <param name="tenantId">The fixed tenant.</param>
    /// <param name="users">User id by persona label.</param>
    /// <returns>The persona tenant.</returns>
    public static PersonaTenant ForUsers(Guid tenantId, Dictionary<string, Guid> users) => new(tenantId, users);

    /// <summary>The tenant every user belongs to.</summary>
    public Guid TenantId { get; }

    /// <summary>User id by persona label (the five personas and <see cref="None"/>).</summary>
    public Dictionary<string, Guid> Users { get; }

    /// <summary>Returns the fixed Test Main tenant with its six fixed users (nothing is created or changed).</summary>
    /// <returns>The Test Main tenant and its Admin, Project Owner, Author, Approver, Viewer and No Access users.</returns>
    /// <remarks>Steps: 1. Make sure the fixed data exists. 2. Map each persona label to its fixed user. 3. The No Access label maps to the member with no persona.</remarks>
    public static async Task<PersonaTenant> CreateAsync()
    {
        await FixedTestData.EnsureAsync();
        var users = new Dictionary<string, Guid>();
        foreach (var persona in Personas)
        {
            users[persona] = TestSupport.MainUserFor(persona);
        }

        users[None] = FixedTestData.Users.MainNoAccess;
        return new PersonaTenant(FixedTestData.TestMain, users);
    }

    /// <summary>
    /// LEGACY. Creates a throwaway tenant with one user per persona plus a persona-less member (the old behaviour of <see cref="CreateAsync"/>). Only the test classes
    /// listed as "left" in the queue step 16 report call it: they count whole-tenant rows and need more personas than the fixed Settings and Isolation tenants hold.
    /// </summary>
    /// <returns>The seeded throwaway tenant.</returns>
    /// <remarks>Steps: 1. Create a tenant with its first user as Admin. 2. Create one user per remaining persona. 3. Create a persona-less member.</remarks>
    public static async Task<PersonaTenant> CreateLegacyAsync()
    {
        var (tenantId, firstUser) = await TestSupport.CreateLegacyTenantAsync();
        await TestSupport.GrantLegacyPersonaAsync(tenantId, firstUser, "Admin");
        var users = new Dictionary<string, Guid> { ["Admin"] = firstUser };
        foreach (var persona in Personas.Skip(1))
        {
            users[persona] = await TestSupport.CreateLegacyUserWithPersonaAsync(tenantId, persona);
        }

        users[None] = await TestSupport.CreateLegacyUserWithPersonaAsync(tenantId, null);
        return new PersonaTenant(tenantId, users);
    }

    /// <summary>Returns the fixed Test Isolation tenant with its two fixed users (Admin and Author); for whole-tenant counts, under <c>FixedTestData.LockAsync(TestIsolation)</c>.</summary>
    /// <returns>The Test Isolation tenant with an "Admin" and an "Author" user.</returns>
    /// <remarks>Steps: 1. Make sure the fixed data exists. 2. Map "Admin" and "Author" to the Isolation users. The caller holds the Isolation lock.</remarks>
    public static async Task<PersonaTenant> CreateIsolationAsync()
    {
        await FixedTestData.EnsureAsync();
        var users = new Dictionary<string, Guid>
        {
            ["Admin"] = FixedTestData.Users.IsolationAdmin,
            ["Author"] = FixedTestData.Users.IsolationAuthor,
        };
        return new PersonaTenant(FixedTestData.TestIsolation, users);
    }

    /// <summary>Returns the fixed Test Settings tenant with its four fixed users (Admin, Author, Approver, Viewer); for tests that change personas or settings, under <c>FixedTestData.LockAsync(TestSettings)</c>.</summary>
    /// <returns>The Test Settings tenant with an "Admin", "Author", "Approver" and "Viewer" user.</returns>
    /// <remarks>Steps: 1. Make sure the fixed data exists. 2. Map the four persona labels to the Settings users. The caller holds the Settings lock.</remarks>
    public static async Task<PersonaTenant> CreateSettingsAsync()
    {
        await FixedTestData.EnsureAsync();
        var users = new Dictionary<string, Guid>
        {
            ["Admin"] = FixedTestData.Users.SettingsAdmin,
            ["Author"] = FixedTestData.Users.SettingsAuthor,
            ["Approver"] = FixedTestData.Users.SettingsApprover,
            ["Viewer"] = FixedTestData.Users.SettingsViewer,
        };
        return new PersonaTenant(FixedTestData.TestSettings, users);
    }

    /// <summary>Returns the fixed Acme Corp tenant (the "other tenant" of cross-tenant checks) with its one fixed user, "Admin". Nothing in it may be changed.</summary>
    /// <returns>The Acme Corp tenant with an "Admin" user.</returns>
    /// <remarks>Steps: 1. Make sure the fixed data exists. 2. Map "Admin" to the Acme Admin.</remarks>
    public static async Task<PersonaTenant> CreateOtherAsync()
    {
        await FixedTestData.EnsureAsync();
        return new PersonaTenant(FixedTestData.AcmeCorp, new Dictionary<string, Guid> { ["Admin"] = FixedTestData.Users.AcmeAdmin });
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
