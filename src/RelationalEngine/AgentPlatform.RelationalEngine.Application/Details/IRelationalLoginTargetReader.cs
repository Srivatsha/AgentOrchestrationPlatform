// File: IRelationalLoginTargetReader.cs
// The Runner's OWN second read of what a relational login would be leased for (WB-F01, threat model connection-wizard.md section 12): the revision state (Draft or Active), the credential
// target type and scope name of the revision, and the server and port of its details. The login source decides the binding rule (the revision's own server and port only) on THIS read for job (probe) leases, before it asks the
// Broker, and compares it with the destination the Broker says it approved. It is a separate read from IRelationalConnectionDetailsReader on purpose: the host decision, the Broker decision and
// the dial must not all rest on one read of rows a Draft author can still change. Tenant-filtered in SQL like the details reader: a foreign, missing or archived connection is the same null.

namespace AgentPlatform.RelationalEngine.Application.Details;

/// <summary>What a login would be leased for: the revision state, its credential pointer and its destination.</summary>
/// <param name="RevisionStatus">Draft or Active (other states are never returned).</param>
/// <param name="TargetType">The revision's credential target type (Relational for a valid relational connection).</param>
/// <param name="ScopeName">The revision's credential scope name, or null when it has none.</param>
/// <param name="Server">The details' server.</param>
/// <param name="Port">The details' port.</param>
public sealed record RelationalLoginTarget(string RevisionStatus, string? TargetType, string? ScopeName, string Server, int Port);

/// <summary>Reads the login target of one revision of one connection in one tenant.</summary>
public interface IRelationalLoginTargetReader
{
    /// <summary>Finds the login target of a revision.</summary>
    /// <param name="tenantId">The job's or run's tenant.</param>
    /// <param name="connectionId">The connection.</param>
    /// <param name="revisionId">The revision.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The target, or null for a foreign, missing, archived or detail-less connection, or a revision that is neither Draft nor Active.</returns>
    Task<RelationalLoginTarget?> FindAsync(Guid tenantId, Guid connectionId, Guid revisionId, CancellationToken cancellationToken);
}
