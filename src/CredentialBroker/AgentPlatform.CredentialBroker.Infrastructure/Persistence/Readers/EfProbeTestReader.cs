// File: EfProbeTestReader.cs
// The real IProbeTestReader: one parameterised, read-only query joining connectors.ConnectionTests to its connection revision (the credential pointer lives
// on the revision). Raw SQL through EF Core's SqlQuery (the Broker's narrow context maps only the tables it owns or reads for policy); the test id is a
// SQL parameter, never concatenated. The Broker never writes either table.

namespace AgentPlatform.CredentialBroker.Infrastructure.Persistence.Readers;

using AgentPlatform.CredentialBroker.Application.Interfaces;
using AgentPlatform.CredentialBroker.Application.Models;

using Microsoft.EntityFrameworkCore;

/// <summary>Reads a connection test and its revision's credential pointer.</summary>
public sealed class EfProbeTestReader : IProbeTestReader
{
    private readonly CredentialBrokerDbContext _db;

    /// <summary>Creates the reader.</summary>
    /// <param name="db">The Broker's DbContext.</param>
    public EfProbeTestReader(CredentialBrokerDbContext db)
    {
        _db = db;
    }

    /// <summary>The shape of the query's one row (column aliases are the property names).</summary>
    private sealed class Row
    {
        public Guid TestId { get; set; }

        public Guid TenantId { get; set; }

        public string Status { get; set; } = string.Empty;

        public string RevisionStatus { get; set; } = string.Empty;

        public string? TargetType { get; set; }

        public string? ScopeName { get; set; }

        public string Kind { get; set; } = "Reachability";

        public string? RequestMethod { get; set; }

        public string? RevisionBaseUrl { get; set; }

        public Guid? RevisionId { get; set; }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps: select the test joined to its revision on (ConnectionId, RevisionId) by the test id parameter, with the row's own kind and method and the revision's own base URL
    /// (the destination the host policy decides on: never anything from the request); map the first row or return null.
    /// </remarks>
    public async Task<ProbeTestSnapshot?> FindAsync(Guid testId)
    {
        var rows = await _db.Database.SqlQuery<Row>($@"
SELECT t.TestId AS TestId, t.TenantId AS TenantId, t.Status AS Status, r.Status AS RevisionStatus, r.CredentialTargetType AS TargetType, r.CredentialScopeName AS ScopeName,
       t.Kind AS Kind, t.RequestMethod AS RequestMethod, r.BaseUrl AS RevisionBaseUrl, t.RevisionId AS RevisionId
FROM connectors.ConnectionTests t
JOIN connectors.ConnectionRevisions r ON r.ConnectionId = t.ConnectionId AND r.RevisionId = t.RevisionId
WHERE t.TestId = {testId}").ToListAsync().ConfigureAwait(false);
        var row = rows.FirstOrDefault();
        return row is null ? null : new ProbeTestSnapshot(row.TestId, row.TenantId, row.Status, row.RevisionStatus, row.TargetType, row.ScopeName, row.Kind, row.RequestMethod, row.RevisionBaseUrl, row.RevisionId);
    }
}
