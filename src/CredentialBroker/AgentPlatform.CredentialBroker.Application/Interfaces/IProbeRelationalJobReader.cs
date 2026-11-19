// File: IProbeRelationalJobReader.cs
// The Broker's read-only port onto a relational Test or Introspection job and its revision (connectors.RelationalIntrospectionJobs, connectors.ConnectionRevisions,
// connectors.RelationalConnectionDetails; build-connection-wizard W31). The relational probe lease is derived entirely from what this returns, never from the request.

namespace AgentPlatform.CredentialBroker.Application.Interfaces;

using AgentPlatform.CredentialBroker.Application.Models;

/// <summary>Reads a relational job, its revision's credential pointer and its revision's server details.</summary>
public interface IProbeRelationalJobReader
{
    /// <summary>Finds a job by id, whatever its tenant (the caller compares the tenant and treats a mismatch exactly like a miss).</summary>
    /// <param name="jobId">The job id.</param>
    /// <returns>The snapshot, or null when no such job exists.</returns>
    Task<ProbeRelationalJobSnapshot?> FindAsync(Guid jobId);
}
