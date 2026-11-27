// File: EfProbeRelationalJobReader.cs
// The real IProbeRelationalJobReader (build-connection-wizard W31): one parameterised, read-only query joining connectors.RelationalIntrospectionJobs to its connection revision (the credential
// pointer lives on the revision) and, left joined, that revision's connectors.RelationalConnectionDetails (the server and port the host policy decides on). Raw SQL through EF Core's SqlQuery;
// the job id is a SQL parameter, never concatenated. The Broker never writes any of these tables.

namespace AgentPlatform.CredentialBroker.Infrastructure.Persistence.Readers;

using AgentPlatform.CredentialBroker.Application.Interfaces;
using AgentPlatform.CredentialBroker.Application.Models;

using Microsoft.EntityFrameworkCore;

/// <summary>Reads a relational job, its revision's credential pointer and its server details.</summary>
public sealed class EfProbeRelationalJobReader : IProbeRelationalJobReader
{
    private readonly CredentialBrokerDbContext _db;

    /// <summary>Creates the reader.</summary>
    /// <param name="db">The Broker's DbContext.</param>
    public EfProbeRelationalJobReader(CredentialBrokerDbContext db)
    {
        _db = db;
    }

    /// <summary>The shape of the query's one row (column aliases are the property names).</summary>
    private sealed class Row
    {
        public Guid JobId { get; set; }

        public Guid TenantId { get; set; }

        public string Status { get; set; } = string.Empty;

        public string JobKind { get; set; } = string.Empty;

        public string RevisionStatus { get; set; } = string.Empty;

        public string? TargetType { get; set; }

        public string? ScopeName { get; set; }

        public string? ServerName { get; set; }

        public int? ServerPort { get; set; }

        public Guid? RevisionId { get; set; }

        public Guid ConnectionId { get; set; }

        public bool RevisionIsActivePointer { get; set; }

        public bool ConnectionArchived { get; set; }

        public Guid? LinkRevisionId { get; set; }

        public Guid? LinkTenantId { get; set; }

        public Guid? LinkConnectionId { get; set; }

        public string? LinkRevisionStatus { get; set; }

        public bool LinkRemoved { get; set; }

        public string? LinkTargetType { get; set; }

        public string? LinkScopeName { get; set; }

        public Guid? LinkId { get; set; }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps: select the job joined to its revision on (ConnectionId, RevisionId), left joined to that revision's details on the same keys and tenant, to the connection (Active pointer, archived flag)
    /// and, for a LinkLoginCheck job, to its link revision and that revision's link (status, removed flag, the frozen pair), by the job id parameter;
    /// map the first row or return null. The destination is the details' own server and port: nothing comes from the request. Link facts are attached only for the LinkLoginCheck kind.
    /// </remarks>
    public async Task<ProbeRelationalJobSnapshot?> FindAsync(Guid jobId)
    {
        var rows = await _db.Database.SqlQuery<Row>($@"
SELECT j.JobId AS JobId, j.TenantId AS TenantId, j.Status AS Status, j.JobKind AS JobKind, r.Status AS RevisionStatus, r.CredentialTargetType AS TargetType,
       r.CredentialScopeName AS ScopeName, d.ServerName AS ServerName, d.Port AS ServerPort, j.RevisionId AS RevisionId,
       j.ConnectionId AS ConnectionId,
       CAST(CASE WHEN cn.ActiveRevisionId = j.RevisionId THEN 1 ELSE 0 END AS BIT) AS RevisionIsActivePointer,
       CAST(CASE WHEN cn.ArchivedAt IS NULL THEN 0 ELSE 1 END AS BIT) AS ConnectionArchived,
       j.LinkRevisionId AS LinkRevisionId, lr.TenantId AS LinkTenantId, l.ConnectionId AS LinkConnectionId, lr.Status AS LinkRevisionStatus,
       CAST(CASE WHEN l.RemovedAt IS NULL THEN 0 ELSE 1 END AS BIT) AS LinkRemoved,
       lr.CredentialTargetType AS LinkTargetType, lr.CredentialScopeName AS LinkScopeName, lr.LinkId AS LinkId
FROM connectors.RelationalIntrospectionJobs j
JOIN connectors.ConnectionRevisions r ON r.ConnectionId = j.ConnectionId AND r.RevisionId = j.RevisionId
JOIN connectors.Connections cn ON cn.TenantId = j.TenantId AND cn.ConnectionId = j.ConnectionId
LEFT JOIN connectors.RelationalConnectionDetails d ON d.TenantId = j.TenantId AND d.ConnectionId = j.ConnectionId AND d.RevisionId = j.RevisionId
LEFT JOIN connectors.ProjectConnectionLinkRevisions lr ON lr.RevisionId = j.LinkRevisionId
LEFT JOIN connectors.ProjectConnectionLinks l ON l.LinkId = lr.LinkId
WHERE j.JobId = {jobId}").ToListAsync().ConfigureAwait(false);
        var row = rows.FirstOrDefault();
        if (row is null)
        {
            return null;
        }

        var link = string.Equals(row.JobKind, "LinkLoginCheck", StringComparison.Ordinal)
            ? new LinkLoginCheckFacts(row.ConnectionId, row.RevisionIsActivePointer, row.ConnectionArchived, row.LinkRevisionId, row.LinkTenantId, row.LinkConnectionId, row.LinkRevisionStatus, row.LinkRemoved, row.LinkTargetType, row.LinkScopeName, row.LinkId)
            : null;
        return new ProbeRelationalJobSnapshot(row.JobId, row.TenantId, row.Status, row.JobKind, row.RevisionStatus, row.TargetType, row.ScopeName, row.ServerName, row.ServerPort, row.RevisionId, link);
    }
}
