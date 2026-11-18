// File: TriggerSeed.cs
// Real-database seeding and inspection helpers for the trigger tests: a tenant with its quota row and an author, a workflow
// with one version promoted to the served environment (Dev), and reads of what a run start left behind. Parameterized SQL only.
// Cleanup removes everything a test created (best effort, children first) so no enabled trigger of a finished test is left for
// a later scheduler to fire.

using Microsoft.Data.SqlClient;

namespace AgentPlatform.PlatformApi.Tests.Hosts;

/// <summary>Seeds and reads trigger-test data in the test database.</summary>
public sealed class TriggerSeed
{
    private readonly List<Guid> _tenants = new();

    /// <summary>The seeded service account id of the trigger scheduler (migration 0040).</summary>
    public static readonly Guid TriggerSchedulerAccountId = new("3F0A7C10-0000-4000-8000-000000000002");

    /// <summary>The permission the trigger-scheduler account holds.</summary>
    public const string StartForTrigger = "svc.runs.start-for-trigger";

    /// <summary>The smallest graph the run starter accepts: one terminal node that is also the start node.</summary>
    private const string GraphJson = "{\"startNodeId\":\"start\",\"nodes\":[{\"nodeId\":\"start\",\"nodeType\":\"terminal\",\"displayName\":\"Start\",\"properties\":{}}],\"edges\":[]}";

    private static async Task ExecAsync(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString());
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        await command.ExecuteNonQueryAsync();
    }

    private static async Task<T> ScalarAsync<T>(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString());
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        var result = await command.ExecuteScalarAsync();
        return result is null or DBNull ? default! : (T)result;
    }

    /// <summary>Creates a tenant (with quota) and an author user.</summary>
    /// <returns>The tenant and user ids.</returns>
    public async Task<(Guid TenantId, Guid UserId)> CreateTenantAsync()
    {
        var tenantId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        await ExecAsync(@"
            INSERT INTO tenancy.Tenants (TenantId, Name, DataResidencyRegion) VALUES (@T, @N, 'US');
            INSERT INTO tenancy.TenantQuotas (TenantId) VALUES (@T);
            INSERT INTO tenancy.Users (UserId, Email, IdentityProviderSubject, DisplayName) VALUES (@U, @E, @S, 'Trigger test author');",
            ("@T", tenantId), ("@N", $"PlatformApiTests {tenantId:N}"), ("@U", userId), ("@E", $"{userId:N}@platformapi.tests.local"), ("@S", $"papi-test-{userId:N}"));
        _tenants.Add(tenantId);
        return (tenantId, userId);
    }

    /// <summary>Creates a workflow with one version promoted to Dev (the served environment), so a run of it can be started.</summary>
    /// <param name="tenantId">The owning tenant.</param>
    /// <param name="userId">The author.</param>
    /// <param name="promoted">Whether to promote the version.</param>
    /// <param name="deleted">Whether the workflow is soft-deleted.</param>
    /// <param name="name">The workflow name; defaults to a unique one. Pass the same name for two workflows in different projects.</param>
    /// <param name="projectId">The workflow's project, or null for none.</param>
    /// <returns>The workflow id and the version id.</returns>
    public async Task<(Guid WorkflowId, Guid VersionId)> CreateWorkflowAsync(Guid tenantId, Guid userId, bool promoted = true, bool deleted = false, string? name = null, Guid? projectId = null)
    {
        var workflowId = Guid.NewGuid();
        var versionId = Guid.NewGuid();
        await ExecAsync(@"
            INSERT INTO registry.WorkflowDefinitions (WorkflowId, TenantId, Name, Description, CreatedBy, CreatedAt, DeletedAt, ProjectId)
            VALUES (@W, @T, @N, 'trigger test', @U, SYSUTCDATETIME(), CASE WHEN @D = 1 THEN SYSUTCDATETIME() END, @Proj);
            INSERT INTO registry.WorkflowVersions (WorkflowVersionId, WorkflowId, VersionNumber, GraphDocument, ContentHash, Status, AuthorId, CreatedAt)
            VALUES (@V, @W, 1, @G, HASHBYTES('SHA2_256', @G), 'Draft', @U, SYSUTCDATETIME());
            IF @P = 1 INSERT INTO registry.WorkflowPromotions (WorkflowId, Environment, PromotedVersionId) VALUES (@W, 'Dev', @V);",
            ("@W", workflowId), ("@T", tenantId), ("@N", name ?? $"PlatformApiTests {workflowId:N}"), ("@U", userId), ("@V", versionId), ("@P", promoted), ("@D", deleted), ("@G", GraphJson), ("@Proj", (object?)projectId ?? DBNull.Value));
        return (workflowId, versionId);
    }

    /// <summary>Creates an active project of the tenant.</summary>
    /// <param name="tenantId">The owning tenant.</param>
    /// <param name="userId">The creating user.</param>
    /// <param name="name">The project name.</param>
    /// <returns>The project id.</returns>
    public async Task<Guid> CreateProjectAsync(Guid tenantId, Guid userId, string name)
    {
        var projectId = Guid.NewGuid();
        await ExecAsync("INSERT INTO projects.Projects (ProjectId, TenantId, Name, StatusId, CreatedBy, CreatedAt) VALUES (@P, @T, @N, 1, @U, SYSUTCDATETIME());",
            ("@P", projectId), ("@T", tenantId), ("@N", name), ("@U", userId));
        return projectId;
    }

    /// <summary>Inserts a trigger row directly (used for disabled or foreign triggers the admin service would not create).</summary>
    /// <param name="workflowId">The workflow.</param>
    /// <param name="enabled">Whether it is enabled.</param>
    /// <returns>The trigger id.</returns>
    public async Task<Guid> CreateRawCronTriggerAsync(Guid workflowId, bool enabled)
    {
        var triggerId = Guid.NewGuid();
        await ExecAsync("INSERT INTO registry.Triggers (TriggerId, WorkflowId, TriggerType, ConfigJson, IsEnabled) VALUES (@Trg, @W, 'Cron', '{\"cronExpression\":\"* * * * *\"}', @E);",
            ("@Trg", triggerId), ("@W", workflowId), ("@E", enabled));
        return triggerId;
    }

    /// <summary>Sets a trigger's enabled flag.</summary>
    public Task SetTriggerEnabledAsync(Guid triggerId, bool enabled) =>
        ExecAsync("UPDATE registry.Triggers SET IsEnabled = @E WHERE TriggerId = @T;", ("@E", enabled), ("@T", triggerId));

    /// <summary>Counts the runs recorded for a workflow's versions.</summary>
    public Task<int> RunCountAsync(Guid workflowId) =>
        ScalarAsync<int>("SELECT COUNT(*) FROM execution.RunHistory r JOIN registry.WorkflowVersions v ON v.WorkflowVersionId = r.WorkflowVersionId WHERE v.WorkflowId = @W;", ("@W", workflowId));

    /// <summary>Reads the attribution columns of the (single) run of a workflow.</summary>
    public async Task<(Guid TenantId, Guid? TriggerId, Guid? StartedByUserId)> SingleRunAsync(Guid workflowId)
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString());
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT r.TenantId, r.TriggerId, r.StartedByUserId FROM execution.RunHistory r JOIN registry.WorkflowVersions v ON v.WorkflowVersionId = r.WorkflowVersionId WHERE v.WorkflowId = @W;";
        command.Parameters.AddWithValue("@W", workflowId);
        await using var reader = await command.ExecuteReaderAsync();
        Xunit.Assert.True(await reader.ReadAsync(), "expected a run");
        var row = (reader.GetGuid(0), reader.IsDBNull(1) ? (Guid?)null : reader.GetGuid(1), reader.IsDBNull(2) ? (Guid?)null : reader.GetGuid(2));
        Xunit.Assert.False(await reader.ReadAsync(), "expected exactly one run");
        return row;
    }

    /// <summary>Removes the service permission from the trigger-scheduler account; returns whether a row was removed.</summary>
    public static async Task<bool> RevokeAsync()
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString());
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM tenancy.ServiceAccountPermissions WHERE ServiceAccountId = @A AND PermissionCode = @P;";
        command.Parameters.AddWithValue("@A", TriggerSchedulerAccountId);
        command.Parameters.AddWithValue("@P", StartForTrigger);
        return await command.ExecuteNonQueryAsync() > 0;
    }

    /// <summary>Restores the permission removed by <see cref="RevokeAsync"/>.</summary>
    public static Task RestoreAsync() => ExecAsync(
        "IF NOT EXISTS (SELECT 1 FROM tenancy.ServiceAccountPermissions WHERE ServiceAccountId = @A AND PermissionCode = @P) INSERT INTO tenancy.ServiceAccountPermissions (ServiceAccountId, PermissionCode) VALUES (@A, @P);",
        ("@A", TriggerSchedulerAccountId), ("@P", StartForTrigger));

    /// <summary>Sets the trigger-scheduler account active or inactive.</summary>
    public static Task SetAccountActiveAsync(bool active) =>
        ExecAsync("UPDATE tenancy.ServiceAccounts SET IsActive = @A WHERE ServiceAccountId = @S;", ("@A", active), ("@S", TriggerSchedulerAccountId));

    /// <summary>Deletes everything the seeded tenants created, children first. Failures are swallowed: cleanup must not hide a test result.</summary>
    public async Task CleanupAsync()
    {
        foreach (var tenant in _tenants)
        {
            try
            {
                await ExecAsync(@"
                    DELETE FROM execution.RunInputs WHERE RunId IN (SELECT RunId FROM execution.RunHistory WHERE TenantId = @T);
                    DELETE FROM execution.RunHistory WHERE TenantId = @T;
                    DELETE FROM execution.IdempotencyKeys WHERE TenantId = @T;
                    DELETE FROM registry.TriggerFireLog WHERE TriggerId IN (SELECT t.TriggerId FROM registry.Triggers t JOIN registry.WorkflowDefinitions w ON w.WorkflowId = t.WorkflowId WHERE w.TenantId = @T);
                    DELETE FROM registry.Triggers WHERE WorkflowId IN (SELECT WorkflowId FROM registry.WorkflowDefinitions WHERE TenantId = @T);
                    DELETE FROM registry.WorkflowPromotions WHERE WorkflowId IN (SELECT WorkflowId FROM registry.WorkflowDefinitions WHERE TenantId = @T);",
                    ("@T", tenant));
            }
            catch (SqlException)
            {
            }
        }

        // Safety net: whatever else a test left enabled for these tenants must not be fired by a later scheduler.
        foreach (var tenant in _tenants)
        {
            try
            {
                await ExecAsync("UPDATE registry.Triggers SET IsEnabled = 0 WHERE WorkflowId IN (SELECT WorkflowId FROM registry.WorkflowDefinitions WHERE TenantId = @T);", ("@T", tenant));
            }
            catch (SqlException)
            {
            }
        }
    }
}
