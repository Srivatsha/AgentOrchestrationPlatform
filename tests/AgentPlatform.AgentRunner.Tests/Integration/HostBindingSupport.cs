// File: HostBindingSupport.cs
// Shared arrange code of the host-binding Runner tests (build-connection-wizard W10, W12, W14): bind a tenant's credential scope to a host (the entry is added Pending by the
// author and approved by the approver, which creates the binding through the migration's trigger), add a Draft revision next to the Active one, and read the audit and lease rows
// a test asserts on. Plain SQL as the database owner, the way the triggers see it.

using System.Text;
using AgentPlatform.AgentRunner.Tests.TestSupport;
using Microsoft.Data.SqlClient;

namespace AgentPlatform.AgentRunner.Tests.Integration;

/// <summary>Arrange and read helpers for the host-binding tests.</summary>
internal static class HostBindingSupport
{
    /// <summary>Binds the scope of a tenant and lists one host and port (Pending by the author, Active by the approver).</summary>
    /// <param name="rig">The rig (its world supplies the tenant and the two users).</param>
    /// <param name="host">The normalised host pattern.</param>
    /// <param name="port">The port.</param>
    /// <param name="scope">The credential scope (target type HttpApi).</param>
    public static async Task BindAsync(DefinitionRig rig, string host, int port, string scope = "invoke")
    {
        var entry = Guid.NewGuid();
        await RowsAsync("IF NOT EXISTS (SELECT 1 FROM registry.AllowedCredentialScopes WHERE TargetType = N'HttpApi' AND ScopeName = @S) INSERT INTO registry.AllowedCredentialScopes (TargetType, ScopeName) VALUES (N'HttpApi', @S);", ("@S", scope));
        await RowsAsync(
            "INSERT INTO security.CredentialScopeAllowedHosts (EntryId, TenantId, TargetType, ScopeName, HostPattern, Port, IsWildcard, Status, AddedBy) VALUES (@E, @T, N'HttpApi', @S, @H, @P, 0, N'Pending', @A);",
            ("@E", entry), ("@T", rig.World.TenantId), ("@S", scope), ("@H", host), ("@P", port), ("@A", rig.Maker));
        await RowsAsync("UPDATE security.CredentialScopeAllowedHosts SET Status = N'Active', ApprovedBy = @B, ApprovedAt = SYSUTCDATETIME() WHERE EntryId = @E;", ("@E", entry), ("@B", rig.Checker));
    }

    /// <summary>Adds a second revision of the rig's connection, still a Draft, with the same base URL and credential scope.</summary>
    /// <param name="rig">The rig.</param>
    /// <returns>The Draft revision id.</returns>
    public static async Task<Guid> NewDraftAsync(DefinitionRig rig)
    {
        var draftId = Guid.NewGuid();
        await RowsAsync(
            "INSERT INTO connectors.ConnectionRevisions (RevisionId, ConnectionId, TenantId, RevisionNumber, Status, BaseUrl, ParametersJson, CredentialTargetType, CredentialScopeName, MaxRecordsPerCall, AuthoredBy) SELECT @N, ConnectionId, TenantId, 2, N'Draft', BaseUrl, ParametersJson, CredentialTargetType, CredentialScopeName, MaxRecordsPerCall, AuthoredBy FROM connectors.ConnectionRevisions WHERE RevisionId = @R",
            ("@N", draftId), ("@R", rig.RevisionId));
        return draftId;
    }

    /// <summary>Runs a statement and returns every row as pipe-separated text.</summary>
    /// <param name="sql">The SQL.</param>
    /// <param name="parameters">Name and value pairs.</param>
    /// <returns>One text per row.</returns>
    public static async Task<List<string>> RowsAsync(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString());
        await connection.OpenAsync();
        await using var command = new SqlCommand(sql, connection);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        var rows = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            var text = new StringBuilder();
            for (var i = 0; i < reader.FieldCount; i++)
            {
                text.Append(reader.IsDBNull(i) ? "null" : Convert.ToString(reader.GetValue(i), System.Globalization.CultureInfo.InvariantCulture)).Append('|');
            }

            rows.Add(text.ToString());
        }

        return rows;
    }

    /// <summary>The audit rows of a connection test (Broker probe events and the Runner's delivery event): type, outcome, reason, revision state, host policy, host, scope.</summary>
    /// <param name="testId">The test.</param>
    /// <returns>One text per row, in order.</returns>
    public static Task<List<string>> TestAuditAsync(Guid testId) =>
        RowsAsync(
            "SELECT EventType, Outcome, ReasonCode, JSON_VALUE(Attributes, '$.revisionState'), JSON_VALUE(Attributes, '$.hostPolicy'), JSON_VALUE(Attributes, '$.host'), ScopeName FROM audit.AuditEvents WHERE JSON_VALUE(Attributes, '$.connectionTestId') = @I ORDER BY Sequence",
            ("@I", testId.ToString("D")));

    /// <summary>The audit rows of a run's credential events: type, outcome, reason, host policy, host, connection id.</summary>
    /// <param name="runId">The run.</param>
    /// <returns>One text per row, in order.</returns>
    public static Task<List<string>> RunAuditAsync(Guid runId) =>
        RowsAsync(
            "SELECT EventType, Outcome, ReasonCode, JSON_VALUE(Attributes, '$.hostPolicy'), JSON_VALUE(Attributes, '$.host'), JSON_VALUE(Attributes, '$.connectionId') FROM audit.AuditEvents WHERE RunId = @R AND (EventType LIKE 'broker.lease.%' OR EventType LIKE 'runner.connector.%') ORDER BY Sequence",
            ("@R", runId));
}
