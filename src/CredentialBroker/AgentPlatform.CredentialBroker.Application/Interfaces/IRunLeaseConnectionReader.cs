// File: IRunLeaseConnectionReader.cs
// The Broker's read-only port onto a connection's ACTIVE revision (connectors.Connections, connectors.ConnectionRevisions and, for a relational revision, its
// connectors.RelationalConnectionDetails row), used by the run lease's host binding (build-connection-wizard W9; threat model connection-wizard.md section 5.2).
// The Broker never takes a host, URL or server from a request body: the destination of the credential is derived from what this returns.

namespace AgentPlatform.CredentialBroker.Application.Interfaces;

using AgentPlatform.CredentialBroker.Application.Models;

/// <summary>Reads the Active revision of a connection of ONE tenant.</summary>
public interface IRunLeaseConnectionReader
{
    /// <summary>Finds a connection's Active revision in the given tenant.</summary>
    /// <param name="tenantId">The token's tenant (a connection of any other tenant is the same null).</param>
    /// <param name="connectionId">The connection id named by the lease request.</param>
    /// <returns>The Active revision's credential pair and destination, or null when the connection is unknown, foreign, archived or has no Active revision.</returns>
    Task<RunLeaseConnection?> FindActiveAsync(Guid tenantId, Guid connectionId);
}
