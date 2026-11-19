// File: IRelationalConnectionDetailsReader.cs
// Reads the typed details of a connection REVISION (threat model R27, R28, R29, E1). The details live in a new table keyed (TenantId, ConnectionId,
// RevisionId) and frozen with the revision; the implementation (Data Dev, with the migration) filters by tenant in SQL, so a foreign tenant's
// connection, a missing connection and a revision without details are all the SAME null (R27). It never returns a password, user or key: the
// ConnectionDetails type has no such field.

using AgentPlatform.RelationalEngine.Domain;

namespace AgentPlatform.RelationalEngine.Application.Details;

/// <summary>Reads connection details by tenant, connection and revision.</summary>
public interface IRelationalConnectionDetailsReader
{
    /// <summary>Finds the details of one revision of one connection in one tenant.</summary>
    /// <param name="tenantId">The caller's tenant (from the run context or the job row).</param>
    /// <param name="connectionId">The connection.</param>
    /// <param name="revisionId">The revision (the ACTIVE one for a run call).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The details, or null for a foreign, missing or detail-less connection (indistinguishable).</returns>
    Task<ConnectionDetails?> FindAsync(Guid tenantId, Guid connectionId, Guid revisionId, CancellationToken cancellationToken);
}
