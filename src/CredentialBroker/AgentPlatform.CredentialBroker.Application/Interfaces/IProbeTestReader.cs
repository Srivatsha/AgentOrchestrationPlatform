// File: IProbeTestReader.cs
// The Broker's read-only port onto a connection test and its revision (connectors.ConnectionTests, connectors.ConnectionRevisions). The probe lease is derived
// entirely from what this returns, never from the request.

namespace AgentPlatform.CredentialBroker.Application.Interfaces;

using AgentPlatform.CredentialBroker.Application.Models;

/// <summary>Reads a connection test and the credential pointer of its revision.</summary>
public interface IProbeTestReader
{
    /// <summary>Finds a test by id, whatever its tenant (the caller compares the tenant and treats a mismatch exactly like a miss).</summary>
    /// <param name="testId">The test id.</param>
    /// <returns>The snapshot, or null when no such test exists.</returns>
    Task<ProbeTestSnapshot?> FindAsync(Guid testId);
}
