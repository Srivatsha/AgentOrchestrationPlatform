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
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps: select the job joined to its revision on (ConnectionId, RevisionId) and left joined to that revision's details on the same keys and tenant, by the job id parameter;
    /// map the first row or return null. The destination is the details' own server and port: nothing comes from the request.
    /// </remarks>
    public async Task<ProbeRelationalJobSnapshot?> FindAsync(Guid jobId)
    {
        var rows = await _db.Database.SqlQuery<Row>($@"
SELECT j.JobId AS JobId, j.TenantId AS TenantId, j.Status AS Status, j.JobKind AS JobKind, r.Status AS RevisionStatus, r.CredentialTargetType AS TargetType,
       r.CredentialScopeName AS ScopeName, d.ServerName AS ServerName, d.Port AS ServerPort, j.RevisionId AS RevisionId
FROM connectors.RelationalIntrospectionJobs j
JOIN connectors.ConnectionRevisions r ON r.ConnectionId = j.ConnectionId AND r.RevisionId = j.RevisionId
LEFT JOIN connectors.RelationalConnectionDetails d ON d.TenantId = j.TenantId AND d.ConnectionId = j.ConnectionId AND d.RevisionId = j.RevisionId
WHERE j.JobId = {jobId}").ToListAsync().ConfigureAwait(false);
        var row = rows.FirstOrDefault();
        return row is null ? null : new ProbeRelationalJobSnapshot(row.JobId, row.TenantId, row.Status, row.JobKind, row.RevisionStatus, row.TargetType, row.ScopeName, row.ServerName, row.ServerPort, row.RevisionId);
    }
}
