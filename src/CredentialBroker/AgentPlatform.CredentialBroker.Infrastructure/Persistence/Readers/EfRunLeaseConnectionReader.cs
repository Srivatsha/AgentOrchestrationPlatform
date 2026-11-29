// File: EfRunLeaseConnectionReader.cs
// The real IRunLeaseConnectionReader (build-connection-wizard W9): one parameterised, read-only query over connectors.Connections, its ACTIVE connectors.ConnectionRevisions row
// and (left join) that revision's connectors.RelationalConnectionDetails. The tenant filter is part of the query, so a connection of another tenant is indistinguishable from a
// missing one; an archived connection and one with no Active revision also return nothing. Raw SQL through EF Core's SqlQuery (the Broker's context maps only the tables it
// owns or reads for policy); every value is a SQL parameter. The Broker never writes any of these tables.

namespace AgentPlatform.CredentialBroker.Infrastructure.Persistence.Readers;

using AgentPlatform.CredentialBroker.Application.Interfaces;
using AgentPlatform.CredentialBroker.Application.Models;

using Microsoft.EntityFrameworkCore;

/// <summary>Reads a connection's Active revision for a run lease.</summary>
public sealed class EfRunLeaseConnectionReader : IRunLeaseConnectionReader
{
    private readonly CredentialBrokerDbContext _db;

    /// <summary>Creates the reader.</summary>
    /// <param name="db">The Broker's DbContext.</param>
    public EfRunLeaseConnectionReader(CredentialBrokerDbContext db)
    {
        _db = db;
    }

    /// <summary>The shape of the query's one row (column aliases are the property names).</summary>
    private sealed class Row
    {
        public Guid ConnectionId { get; set; }

        public string? TargetType { get; set; }

        public string? ScopeName { get; set; }

        public string BaseUrl { get; set; } = string.Empty;

        public string? ServerName { get; set; }

        public int? ServerPort { get; set; }

        public Guid? RevisionId { get; set; }

        public string? SmtpServer { get; set; }

        public int? SmtpPort { get; set; }
    }

    /// <inheritdoc/>
    /// <remarks>Steps: select the non-archived connection of the tenant joined to its Active revision (by ActiveRevisionId and Status) and, when present, that revision's relational details; map the first row or return null.</remarks>
    public async Task<RunLeaseConnection?> FindActiveAsync(Guid tenantId, Guid connectionId)
    {
        var rows = await _db.Database.SqlQuery<Row>($@"
SELECT c.ConnectionId AS ConnectionId, r.CredentialTargetType AS TargetType, r.CredentialScopeName AS ScopeName, r.BaseUrl AS BaseUrl,
       COALESCE(d.ServerName, m.ServerName) AS ServerName, COALESCE(d.Port, m.Port) AS ServerPort, r.RevisionId AS RevisionId,
       CASE WHEN m.SendEnabled = 1 THEN m.SmtpServer END AS SmtpServer, CASE WHEN m.SendEnabled = 1 THEN m.SmtpPort END AS SmtpPort
FROM connectors.Connections c
JOIN connectors.ConnectionRevisions r ON r.ConnectionId = c.ConnectionId AND r.RevisionId = c.ActiveRevisionId AND r.Status = N'Active'
LEFT JOIN connectors.RelationalConnectionDetails d ON d.TenantId = c.TenantId AND d.ConnectionId = c.ConnectionId AND d.RevisionId = r.RevisionId
LEFT JOIN connectors.MailboxConnectionDetails m ON m.TenantId = c.TenantId AND m.ConnectionId = c.ConnectionId AND m.RevisionId = r.RevisionId
WHERE c.TenantId = {tenantId} AND c.ConnectionId = {connectionId} AND c.ArchivedAt IS NULL").ToListAsync().ConfigureAwait(false);
        var row = rows.FirstOrDefault();
        return row is null ? null : new RunLeaseConnection(row.ConnectionId, row.TargetType, row.ScopeName, row.BaseUrl, row.ServerName, row.ServerPort, row.RevisionId, row.SmtpServer, row.SmtpPort);
    }
}
