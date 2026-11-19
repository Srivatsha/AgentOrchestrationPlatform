// File: BrokerTestData.cs
// Real-database seeding for the Credential Broker's integration tests: a tenant with a quota row, a workflow version that declares credential scopes,
// a run in a chosen status, and service accounts with chosen permissions. Every id is freshly generated per call (never a fixed constant), so a test
// is independent of how often the suite ran before; rows are never cleaned up (the audit table is insert-only and its rows reference the runs), the
// same as every other seeded fixture in this suite. Direct ADO.NET: the assertions never trust the code under test to read its own work.

namespace AgentPlatform.CredentialBroker.Tests.TestSupport;

using AgentPlatform.CredentialBroker.Domain.ValueObjects;

using Microsoft.Data.SqlClient;

/// <summary>A seeded tenant, workflow version and run.</summary>
/// <param name="TenantId">The tenant.</param>
/// <param name="WorkflowVersionId">The workflow version (declares the seeded scopes).</param>
/// <param name="RunId">A Running run of that version.</param>
public sealed record SeededRun(Guid TenantId, Guid WorkflowVersionId, Guid RunId);

/// <summary>Seeds and reads rows directly through ADO.NET.</summary>
public static class BrokerTestData
{
    // The pre-existing dev user seeded by build-data-model-migrations' DevSeed fixture (0001_DevTenantAndUser.sql).
    private static readonly Guid DevUserId = Guid.Parse("22222222-2222-2222-2222-222222222222");

    /// <summary>Opens a connection to the test database.</summary>
    /// <returns>An open connection the caller disposes.</returns>
    public static async Task<SqlConnection> OpenAsync()
    {
        var connection = new SqlConnection(TestDatabase.ConnectionString());
        await connection.OpenAsync();
        return connection;
    }

    /// <summary>Seeds a tenant, its quota, a workflow version declaring the given scopes, and a run in the given status.</summary>
    /// <param name="maxLeasesPerHour">The tenant's hourly lease quota.</param>
    /// <param name="status">The run's status (Running, Completed...).</param>
    /// <param name="declared">The credential scopes the workflow version declares.</param>
    /// <returns>The ids.</returns>
    public static async Task<SeededRun> SeedRunAsync(int maxLeasesPerHour, string status, params CredentialScope[] declared)
    {
        await using var connection = await OpenAsync();
        var suffix = Guid.NewGuid().ToString("N")[..12];
        var tenantId = Guid.NewGuid();
        var workflowId = Guid.NewGuid();
        var versionId = Guid.NewGuid();
        var runId = Guid.NewGuid();

        await Exec(connection, @"
            INSERT INTO tenancy.Tenants (TenantId, Name, DataResidencyRegion, CreatedAt) VALUES (@T, @Name, 'us-dev', SYSUTCDATETIME());
            INSERT INTO tenancy.TenantQuotas (TenantId, MaxActiveRuns, MaxTokensPerDay, MaxCredentialLeasesPerHour) VALUES (@T, 50, 5000000, @Q);
            INSERT INTO registry.WorkflowDefinitions (WorkflowId, TenantId, Name, Description, CreatedBy, CreatedAt)
                VALUES (@W, @T, @WName, 'Seeded by the Credential Broker tests', @U, SYSUTCDATETIME());
            INSERT INTO registry.WorkflowVersions (WorkflowVersionId, WorkflowId, VersionNumber, GraphDocument, ContentHash, Status, AuthorId, CreatedAt)
                VALUES (@V, @W, 1, '{}', HASHBYTES('SHA2_256', '{}'), 'Draft', @U, SYSUTCDATETIME());
            INSERT INTO execution.RunHistory (RunId, TenantId, WorkflowVersionId, TriggerId, Status, DtfInstanceId, StartedAt, CompletedAt)
                VALUES (@R, @T, @V, NULL, @Status, @Dtf, SYSUTCDATETIME(), CASE WHEN @Status = 'Completed' THEN SYSUTCDATETIME() ELSE NULL END);",
            ("@T", tenantId), ("@Name", $"Broker test tenant {suffix}"), ("@Q", maxLeasesPerHour), ("@W", workflowId), ("@WName", $"Broker test workflow {suffix}"),
            ("@U", DevUserId), ("@V", versionId), ("@R", runId), ("@Status", status), ("@Dtf", $"broker-test-{suffix}"));

        foreach (var scope in declared)
        {
            await Exec(connection, "INSERT INTO registry.CredentialScopeDeclarations (WorkflowVersionId, TargetType, ScopeName) VALUES (@V, @Target, @Scope);",
                ("@V", versionId), ("@Target", scope.TargetType), ("@Scope", scope.ScopeName));
        }

        return new SeededRun(tenantId, versionId, runId);
    }

    /// <summary>Seeds one more run of an existing tenant and workflow version.</summary>
    /// <param name="run">The existing seed.</param>
    /// <param name="status">The new run's status.</param>
    /// <returns>The new run id.</returns>
    public static async Task<Guid> SeedAnotherRunAsync(SeededRun run, string status)
    {
        await using var connection = await OpenAsync();
        var runId = Guid.NewGuid();
        await Exec(connection, @"
            INSERT INTO execution.RunHistory (RunId, TenantId, WorkflowVersionId, TriggerId, Status, DtfInstanceId, StartedAt, CompletedAt)
            VALUES (@R, @T, @V, NULL, @Status, @Dtf, SYSUTCDATETIME(), CASE WHEN @Status = 'Completed' THEN SYSUTCDATETIME() ELSE NULL END);",
            ("@R", runId), ("@T", run.TenantId), ("@V", run.WorkflowVersionId), ("@Status", status), ("@Dtf", $"broker-test-{Guid.NewGuid():N}"));
        return runId;
    }

    /// <summary>Seeds a service account (unique client id) holding the given service permissions.</summary>
    /// <param name="namePrefix">A readable prefix of the generated client id.</param>
    /// <param name="active">Whether the account is active.</param>
    /// <param name="permissions">The <c>svc.*</c> codes it holds.</param>
    /// <returns>The generated client id.</returns>
    public static async Task<string> SeedServiceAccountAsync(string namePrefix, bool active, params string[] permissions)
    {
        await using var connection = await OpenAsync();
        var id = Guid.NewGuid();
        var clientId = $"{namePrefix}-{id.ToString("N")[..10]}";
        await Exec(connection, "INSERT INTO tenancy.ServiceAccounts (ServiceAccountId, ClientId, DisplayName, IsActive) VALUES (@I, @C, @C, @A);",
            ("@I", id), ("@C", clientId), ("@A", active));
        foreach (var permission in permissions)
        {
            await Exec(connection, "INSERT INTO tenancy.ServiceAccountPermissions (ServiceAccountId, PermissionCode) VALUES (@I, @P);", ("@I", id), ("@P", permission));
        }

        return clientId;
    }

    /// <summary>Reads one lease row, every column, as text (for "no secret in the table" checks) plus the typed times.</summary>
    /// <param name="leaseId">The lease id.</param>
    /// <returns>The row, or null when there is none.</returns>
    public static async Task<LeaseRow?> ReadLeaseAsync(Guid leaseId)
    {
        await using var connection = await OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT RunId, TenantId, TargetType, ScopeName, BackendLeaseId, IssuedToClientId, IssuedAt, ExpiresAt, RevokedAt FROM security.CredentialLeases WHERE LeaseId = @L;";
        command.Parameters.AddWithValue("@L", leaseId);
        await using var reader = await command.ExecuteReaderAsync();
        if (!await reader.ReadAsync())
        {
            return null;
        }

        var all = string.Join("|", Enumerable.Range(0, reader.FieldCount).Select(i => reader.IsDBNull(i) ? "NULL" : Convert.ToString(reader.GetValue(i))));
        return new LeaseRow(
            reader.GetGuid(0), reader.GetGuid(1), reader.GetString(2), reader.GetString(3), reader.GetString(4), reader.GetString(5),
            reader.GetDateTime(6), reader.GetDateTime(7), reader.IsDBNull(8) ? null : reader.GetDateTime(8), all);
    }

    /// <summary>Counts the lease rows of a run.</summary>
    /// <param name="runId">The run.</param>
    /// <returns>The number of rows.</returns>
    public static async Task<int> CountLeasesAsync(Guid runId)
    {
        await using var connection = await OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM security.CredentialLeases WHERE RunId = @R;";
        command.Parameters.AddWithValue("@R", runId);
        return (int)(await command.ExecuteScalarAsync())!;
    }

    /// <summary>Reads every audit row of a run as one text per row (all columns), newest last.</summary>
    /// <param name="runId">The run.</param>
    /// <returns>One "Decision|TargetType|ScopeName|Reason|IssuedAt|ExpiresAt|RevokedAt" text per row.</returns>
    public static async Task<IReadOnlyList<string>> ReadAuditAsync(Guid runId)
    {
        await using var connection = await OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT Decision, TargetType, ScopeName, Reason, IssuedAt, ExpiresAt, RevokedAt FROM security.CredentialAuditLog WHERE RunId = @R ORDER BY IssuedAt, RevokedAt;";
        command.Parameters.AddWithValue("@R", runId);
        var rows = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            rows.Add(string.Join("|", Enumerable.Range(0, reader.FieldCount).Select(i => reader.IsDBNull(i) ? "NULL" : Convert.ToString(reader.GetValue(i)))));
        }

        return rows;
    }

    private static async Task Exec(SqlConnection connection, string sql, params (string Name, object Value)[] parameters)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        await command.ExecuteNonQueryAsync();
    }
}

/// <summary>One <c>security.CredentialLeases</c> row as read back by a test.</summary>
/// <param name="RunId">The run.</param>
/// <param name="TenantId">The tenant.</param>
/// <param name="TargetType">The target type.</param>
/// <param name="ScopeName">The scope name.</param>
/// <param name="BackendLeaseId">The backend lease id.</param>
/// <param name="IssuedToClientId">The owner client.</param>
/// <param name="IssuedAt">When issued (UTC, unspecified kind).</param>
/// <param name="ExpiresAt">When it expires.</param>
/// <param name="RevokedAt">When it was revoked, or null.</param>
/// <param name="AllColumnsText">Every column joined as text, to search for a secret value.</param>
public sealed record LeaseRow(
    Guid RunId, Guid TenantId, string TargetType, string ScopeName, string BackendLeaseId, string IssuedToClientId,
    DateTime IssuedAt, DateTime ExpiresAt, DateTime? RevokedAt, string AllColumnsText);
