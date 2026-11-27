// File: LinkLoginEvidenceSupport.cs
// Arrange helpers for the link login check tests (build-project-connections-b, slice L3). They play the RUNNER with plain SQL as the test principal: a LinkLoginCheck job for a link revision is
// inserted on the connection's Active revision, claimed and completed with the outcome, warning codes and the evidence hash the Runner would store (WriteRightsTarget.Hash of the revision's frozen pair and
// the connection's ACTIVE server, port and database: the one pure function both sides use). Nothing here reads a secret.

using AgentPlatform.RelationalEngine.Domain;
using Microsoft.Data.SqlClient;
using static AgentPlatform.AgentCatalog.Tests.Integration.CatalogTestSupport;

namespace AgentPlatform.AgentCatalog.Tests.Integration;

/// <summary>Plays the Runner for link login checks.</summary>
internal static class LinkLoginEvidenceSupport
{
    /// <summary>The facts of a link revision's check target as the database holds them now.</summary>
    /// <param name="ConnectionId">The connection.</param>
    /// <param name="ActiveRevisionId">The connection's Active revision.</param>
    /// <param name="Engine">The engine of the connection's definition.</param>
    /// <param name="TargetType">The revision's frozen target type, or null.</param>
    /// <param name="ScopeName">The revision's frozen scope name, or null.</param>
    /// <param name="Server">The Active destination's server, or null.</param>
    /// <param name="Port">The port (0 when none).</param>
    /// <param name="Database">The database, or null.</param>
    internal sealed record Target(Guid ConnectionId, Guid? ActiveRevisionId, string Engine, string? TargetType, string? ScopeName, string? Server, int Port, string? Database)
    {
        /// <summary>The evidence hash of this target (the pair with the Active destination).</summary>
        public string Hash() => WriteRightsTarget.Hash(TargetType, ScopeName, Server!, Port, Database!);
    }

    /// <summary>Reads the check target of a link revision.</summary>
    /// <param name="linkRevisionId">The link revision.</param>
    /// <returns>The facts.</returns>
    public static async Task<Target> ReadTargetAsync(Guid linkRevisionId)
    {
        await using var connection = new SqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = @"SELECT l.ConnectionId, c.ActiveRevisionId, d.EngineType, r.CredentialTargetType, r.CredentialScopeName, rd.ServerName, rd.Port, rd.DatabaseName
            FROM connectors.ProjectConnectionLinkRevisions r
            INNER JOIN connectors.ProjectConnectionLinks l ON l.LinkId = r.LinkId
            INNER JOIN connectors.Connections c ON c.ConnectionId = l.ConnectionId
            INNER JOIN connectors.ConnectorDefinitions d ON d.DefinitionId = c.DefinitionId
            LEFT JOIN connectors.RelationalConnectionDetails rd ON rd.RevisionId = c.ActiveRevisionId
            WHERE r.RevisionId = @R;";
        command.Parameters.AddWithValue("@R", linkRevisionId);
        await using var reader = await command.ExecuteReaderAsync();
        await reader.ReadAsync();
        return new Target(
            reader.GetGuid(0), reader.IsDBNull(1) ? null : reader.GetGuid(1), reader.GetString(2), reader.IsDBNull(3) ? null : reader.GetString(3), reader.IsDBNull(4) ? null : reader.GetString(4),
            reader.IsDBNull(5) ? null : reader.GetString(5), reader.IsDBNull(6) ? 0 : reader.GetInt32(6), reader.IsDBNull(7) ? null : reader.GetString(7));
    }

    /// <summary>Plays the Runner: inserts a LinkLoginCheck job for the link revision, claims it and finishes it.</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="requester">The requester (a tenant user).</param>
    /// <param name="linkRevisionId">The link revision the job checks.</param>
    /// <param name="warnings">The stored comma list of warning codes, or null.</param>
    /// <param name="status">Completed or Failed.</param>
    /// <param name="outcome">The outcome code.</param>
    /// <param name="hash">The hash to store: null stores the real evidence hash of the revision's pair and the Active destination; "none" stores no hash; anything else is stored as given.</param>
    /// <param name="completedSecondsFromNow">Offset of CompletedAt from now (a larger value is newer).</param>
    /// <param name="requestedMinutesAgo">How long ago the job was requested (the hourly limits count RequestedAt).</param>
    /// <returns>The job id.</returns>
    public static async Task<Guid> RecordCheckAsync(
        Guid tenantId, Guid requester, Guid linkRevisionId, string? warnings, string status = "Completed", string outcome = "OK", string? hash = null, int completedSecondsFromNow = 0, int requestedMinutesAgo = 0)
    {
        var target = await ReadTargetAsync(linkRevisionId);
        var stored = hash == "none" ? null : hash ?? target.Hash();
        var job = Guid.NewGuid();
        await ExecAsync(
            "INSERT INTO connectors.RelationalIntrospectionJobs (JobId, TenantId, ConnectionId, RevisionId, RequestedBy, JobKind, LinkRevisionId, RequestedAt) VALUES (@J, @T, @C, @A, @U, N'LinkLoginCheck', @L, DATEADD(MINUTE, -@M, SYSUTCDATETIME()));",
            ("@J", job), ("@T", tenantId), ("@C", target.ConnectionId), ("@A", target.ActiveRevisionId), ("@U", requester), ("@L", linkRevisionId), ("@M", requestedMinutesAgo));
        await ExecAsync("UPDATE connectors.RelationalIntrospectionJobs SET Status = N'Running', ClaimedAt = SYSUTCDATETIME(), ClaimedBy = N'link-check-test' WHERE JobId = @J;", ("@J", job));
        await ExecAsync(
            "UPDATE connectors.RelationalIntrospectionJobs SET Status = @S, CompletedAt = DATEADD(SECOND, @O, SYSUTCDATETIME()), OutcomeCode = @Code, WarningCodes = @W, ElapsedMs = 7, TestedTargetSha256 = @H WHERE JobId = @J;",
            ("@S", status), ("@O", completedSecondsFromNow), ("@Code", outcome), ("@W", warnings), ("@H", stored), ("@J", job));
        return job;
    }

    /// <summary>Records a clean, read-only check when the revision's connection is Relational and the revision has a pair (other engines need none).</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="requester">The requester.</param>
    /// <param name="linkRevisionId">The link revision.</param>
    /// <returns>A task.</returns>
    public static async Task RecordReadOnlyIfRelationalAsync(Guid tenantId, Guid requester, Guid linkRevisionId)
    {
        var target = await ReadTargetAsync(linkRevisionId);
        if (target.Engine == "Relational" && target.ScopeName is not null && target.Server is not null)
        {
            await RecordCheckAsync(tenantId, requester, linkRevisionId, null);
        }
    }
}
