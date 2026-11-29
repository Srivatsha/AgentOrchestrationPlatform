// File: EfProbeIntakeReader.cs
// The real IProbeIntakeReader (build-email-intake EI-C05, EI-C03): parameterised, read-only queries through EF Core's SqlQuery (the ids are SQL parameters, never
// concatenated).
//   * cycle: intake.IntakeCycles -> intake.Intakes (status) -> connectors.Connections (archived flag, ActiveRevisionId) -> that ACTIVE revision (credential pointer)
//     -> connectors.MailboxConnectionDetails (protocol, server, port: the host the policy decides on);
//   * mailbox job: intake.MailboxJobs -> its revision (Draft or Active, credential pointer); the host is the job's own details SNAPSHOT (copied at insert, EI-R01),
//     the same values the Runner dials, so an edit of the Draft details after the job was requested cannot change where the credential goes. A SendTest job also returns its
//     Kind and the SMTP server and port snapshot (build-send-email-step), which the Broker's MailboxSend host decision uses.
// A cycle row also returns the intake's ConnectionId and ProjectId (build-project-connections D4): they select the project link whose login the cycle lease issues.
// The Broker never writes any of these tables.

namespace AgentPlatform.CredentialBroker.Infrastructure.Persistence.Readers;

using AgentPlatform.CredentialBroker.Application.Interfaces;
using AgentPlatform.CredentialBroker.Application.Models;

using Microsoft.EntityFrameworkCore;

/// <summary>Reads intake cycles and mailbox jobs for the probe lease.</summary>
public sealed class EfProbeIntakeReader : IProbeIntakeReader
{
    private readonly CredentialBrokerDbContext _db;

    /// <summary>Creates the reader.</summary>
    /// <param name="db">The Broker's context (its connection reads the platform database).</param>
    public EfProbeIntakeReader(CredentialBrokerDbContext db) => _db = db;

    /// <inheritdoc/>
    public async Task<ProbeIntakeSnapshot?> FindCycleAsync(Guid cycleId)
    {
        var rows = await _db.Database.SqlQuery<Row>($@"
SELECT c.IntakeCycleId AS OwnerId, c.TenantId AS TenantId, c.Status AS Status, c.StartedAt AS CreatedAt, i.Status AS IntakeStatus,
       r.Status AS RevisionStatus, CAST(CASE WHEN cn.ActiveRevisionId = r.RevisionId THEN 1 ELSE 0 END AS BIT) AS RevisionIsActivePointer,
       CAST(CASE WHEN cn.ArchivedAt IS NULL THEN 0 ELSE 1 END AS BIT) AS ConnectionArchived,
       r.CredentialTargetType AS TargetType, r.CredentialScopeName AS ScopeName, d.Protocol AS Protocol, d.ServerName AS ServerName, d.Port AS ServerPort, r.RevisionId AS RevisionId,
       CAST(cn.ConnectionId AS UNIQUEIDENTIFIER) AS ConnectionId, CAST(i.ProjectId AS UNIQUEIDENTIFIER) AS ProjectId,
       CAST(NULL AS NVARCHAR(20)) AS JobKind, CAST(NULL AS NVARCHAR(253)) AS SmtpServer, CAST(NULL AS INT) AS SmtpPort
FROM intake.IntakeCycles c
JOIN intake.Intakes i ON i.TenantId = c.TenantId AND i.IntakeId = c.IntakeId
JOIN connectors.Connections cn ON cn.TenantId = i.TenantId AND cn.ConnectionId = i.ConnectionId
JOIN connectors.ConnectionRevisions r ON r.ConnectionId = cn.ConnectionId AND r.RevisionId = cn.ActiveRevisionId
LEFT JOIN connectors.MailboxConnectionDetails d ON d.TenantId = cn.TenantId AND d.ConnectionId = cn.ConnectionId AND d.RevisionId = r.RevisionId
WHERE c.IntakeCycleId = {cycleId}").ToListAsync().ConfigureAwait(false);
        return Map(rows.FirstOrDefault());
    }

    /// <inheritdoc/>
    public async Task<ProbeIntakeSnapshot?> FindMailboxJobAsync(Guid jobId)
    {
        var rows = await _db.Database.SqlQuery<Row>($@"
SELECT j.JobId AS OwnerId, j.TenantId AS TenantId, j.Status AS Status, j.RequestedAt AS CreatedAt, CAST(NULL AS NVARCHAR(20)) AS IntakeStatus,
       r.Status AS RevisionStatus, CAST(CASE WHEN cn.ActiveRevisionId = r.RevisionId THEN 1 ELSE 0 END AS BIT) AS RevisionIsActivePointer,
       CAST(CASE WHEN cn.ArchivedAt IS NULL THEN 0 ELSE 1 END AS BIT) AS ConnectionArchived,
       r.CredentialTargetType AS TargetType, r.CredentialScopeName AS ScopeName, j.Protocol AS Protocol, j.ServerName AS ServerName, j.Port AS ServerPort, r.RevisionId AS RevisionId,
       CAST(NULL AS UNIQUEIDENTIFIER) AS ConnectionId, CAST(NULL AS UNIQUEIDENTIFIER) AS ProjectId,
       j.Kind AS JobKind, j.SmtpServer AS SmtpServer, j.SmtpPort AS SmtpPort
FROM intake.MailboxJobs j
JOIN connectors.Connections cn ON cn.TenantId = j.TenantId AND cn.ConnectionId = j.ConnectionId
JOIN connectors.ConnectionRevisions r ON r.ConnectionId = j.ConnectionId AND r.RevisionId = j.RevisionId AND r.TenantId = j.TenantId
WHERE j.JobId = {jobId}").ToListAsync().ConfigureAwait(false);
        return Map(rows.FirstOrDefault());
    }

    /// <summary>Maps a row (UTC times).</summary>
    private static ProbeIntakeSnapshot? Map(Row? row) => row is null
        ? null
        : new ProbeIntakeSnapshot(
            row.OwnerId, row.TenantId, row.Status, new DateTimeOffset(DateTime.SpecifyKind(row.CreatedAt, DateTimeKind.Utc)), row.IntakeStatus, row.RevisionStatus,
            row.RevisionIsActivePointer, row.ConnectionArchived, row.TargetType, row.ScopeName, row.Protocol, row.ServerName, row.ServerPort, row.RevisionId, row.ConnectionId, row.ProjectId,
            row.JobKind, row.SmtpServer, row.SmtpPort);

    /// <summary>The query row.</summary>
    private sealed class Row
    {
        public Guid OwnerId { get; set; }

        public Guid TenantId { get; set; }

        public string Status { get; set; } = string.Empty;

        public DateTime CreatedAt { get; set; }

        public string? IntakeStatus { get; set; }

        public string RevisionStatus { get; set; } = string.Empty;

        public bool RevisionIsActivePointer { get; set; }

        public bool ConnectionArchived { get; set; }

        public string? TargetType { get; set; }

        public string? ScopeName { get; set; }

        public string? Protocol { get; set; }

        public string? ServerName { get; set; }

        public int? ServerPort { get; set; }

        public Guid? RevisionId { get; set; }

        public Guid? ConnectionId { get; set; }

        public Guid? ProjectId { get; set; }

        public string? JobKind { get; set; }

        public string? SmtpServer { get; set; }

        public int? SmtpPort { get; set; }
    }
}
