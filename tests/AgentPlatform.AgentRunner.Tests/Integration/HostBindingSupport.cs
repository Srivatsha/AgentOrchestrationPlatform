// File: HostBindingSupport.cs
// Shared arrange code of the host-binding Runner tests (build-connection-wizard W10, W12, W14; binding rule of build-destination-simplification): add a Draft revision next to the
// Active one (optionally with another destination), submit it for approval or withdraw the submission (a Draft receives its credential only while an open submission exists), and
// read the audit and lease rows a test asserts on. Plain SQL as the database owner, the way the triggers see it. There is no host list to set up.
// A Draft copied with the Active revision's scope AND destination is ApprovedDestination (Option 2); give it another destination or a FRESH scope name to test the claim rules.

using System.Text;
using AgentPlatform.AgentRunner.Tests.TestSupport;
using Microsoft.Data.SqlClient;

namespace AgentPlatform.AgentRunner.Tests.Integration;

/// <summary>Arrange and read helpers for the host-binding tests.</summary>
internal static class HostBindingSupport
{
    /// <summary>Adds a second revision of the rig's connection, still a Draft, with the same credential scope and the same base URL (or <paramref name="baseUrl"/>, or <paramref name="scopeName"/>).</summary>
    /// <param name="rig">The rig.</param>
    /// <param name="baseUrl">Another base URL for the Draft (a changed destination), or null to copy the Active one.</param>
    /// <param name="scopeName">Another credential scope name for the Draft, or null to copy the Active one. A scope no Active or Superseded revision uses is FRESH (never approved), so the earliest-claim rule decides and a submitted Draft is audited Bound, not ApprovedDestination.</param>
    /// <returns>The Draft revision id.</returns>
    public static async Task<Guid> NewDraftAsync(DefinitionRig rig, string? baseUrl = null, string? scopeName = null)
    {
        var draftId = Guid.NewGuid();
        await RowsAsync(
            "INSERT INTO connectors.ConnectionRevisions (RevisionId, ConnectionId, TenantId, RevisionNumber, Status, BaseUrl, ParametersJson, CredentialTargetType, CredentialScopeName, MaxRecordsPerCall, AuthoredBy) SELECT @N, ConnectionId, TenantId, 2, N'Draft', COALESCE(@B, BaseUrl), ParametersJson, CredentialTargetType, COALESCE(@S, CredentialScopeName), MaxRecordsPerCall, AuthoredBy FROM connectors.ConnectionRevisions WHERE RevisionId = @R",
            ("@N", draftId), ("@R", rig.RevisionId), ("@B", (object?)baseUrl ?? DBNull.Value), ("@S", (object?)scopeName ?? DBNull.Value));
        return draftId;
    }

    /// <summary>Reads the <c>submitted</c> attribute the Broker recorded on the probe grant of a test (only an ApprovedDestination grant carries it).</summary>
    /// <param name="testId">The connection test.</param>
    /// <returns>"true", "false", or null when the grant has no such attribute.</returns>
    public static async Task<string?> ProbeSubmittedFlagAsync(Guid testId)
    {
        var rows = await RowsAsync("SELECT JSON_VALUE(Attributes, '$.submitted') FROM audit.AuditEvents WHERE EventType = N'broker.probe.granted' AND JSON_VALUE(Attributes, '$.connectionTestId') = @I", ("@I", testId.ToString("D")));
        var text = rows.Single().TrimEnd('|');
        return text == "null" ? null : text;
    }

    /// <summary>Submits a Draft revision for approval (an open Pending submission by the maker), as the wizard's submit does.</summary>
    /// <param name="rig">The rig.</param>
    /// <param name="draftId">The Draft revision.</param>
    public static Task SubmitAsync(DefinitionRig rig, Guid draftId) =>
        RowsAsync(
            "INSERT INTO connectors.ConnectionSubmissions (TenantId, ConnectionId, RevisionId, ManifestSha256, RevisionSha256, SubmittedBy) VALUES (@T, @C, @R, REPLICATE('a', 64), REPLICATE('b', 64), @U);",
            ("@T", rig.World.TenantId), ("@C", rig.ConnectionId), ("@R", draftId), ("@U", rig.Maker));

    /// <summary>Withdraws every open submission of a Draft revision (the maker withdraws it), so the Draft is no longer eligible for its credential.</summary>
    /// <param name="rig">The rig.</param>
    /// <param name="draftId">The Draft revision.</param>
    public static Task WithdrawAsync(DefinitionRig rig, Guid draftId) =>
        RowsAsync(
            "UPDATE connectors.ConnectionSubmissions SET Status = N'Withdrawn', DecidedBy = @U, DecidedAt = SYSUTCDATETIME() WHERE TenantId = @T AND RevisionId = @R AND Status = N'Pending';",
            ("@T", rig.World.TenantId), ("@R", draftId), ("@U", rig.Maker));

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
