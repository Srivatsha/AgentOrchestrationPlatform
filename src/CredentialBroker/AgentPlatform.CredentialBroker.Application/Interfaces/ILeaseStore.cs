// File: ILeaseStore.cs
// The port onto security.CredentialLeases (build-connector-credentials): the Broker's own record of every credential it issued. The record is written
// BEFORE a lease is returned, so no issued credential is ever unrevocable; revoke loads it by LeaseId; the reaper lists what is still outstanding
// past its expiry. Implemented by an EF store over the real table.

namespace AgentPlatform.CredentialBroker.Application.Interfaces;

using AgentPlatform.CredentialBroker.Application.Models;

/// <summary>Persists and reads the Broker's lease records.</summary>
public interface ILeaseStore
{
    /// <summary>Inserts a new lease record. Throws when the write fails; the caller then issues nothing.</summary>
    /// <param name="record">The record to store (no secret value).</param>
    Task AddAsync(LeaseRecord record);

    /// <summary>Loads a record by its lease id.</summary>
    /// <param name="leaseId">The lease id.</param>
    /// <returns>The record, or null when no such lease exists.</returns>
    Task<LeaseRecord?> FindAsync(Guid leaseId);

    /// <summary>Sets RevokedAt on a record that has none yet. Idempotent: an already-revoked record keeps its earlier timestamp.</summary>
    /// <param name="leaseId">The lease id.</param>
    /// <param name="revokedAt">When the revocation happened.</param>
    Task MarkRevokedAsync(Guid leaseId, DateTimeOffset revokedAt);

    /// <summary>
    /// Lists records that are past their expiry, not yet revoked and not backed off (NextReapAt null or at or before the cut-off), fewest failed attempts first and
    /// then oldest expiry, so a record whose revoke keeps failing cannot starve newer expired leases (CC-F05).
    /// </summary>
    /// <param name="expiredBefore">The cut-off: records with ExpiresAt at or before this are listed.</param>
    /// <param name="batchSize">The largest number of records to return.</param>
    /// <returns>Up to <paramref name="batchSize"/> outstanding expired records.</returns>
    Task<IReadOnlyList<LeaseRecord>> ListExpiredUnrevokedAsync(DateTimeOffset expiredBefore, int batchSize);

    /// <summary>Records one failed reap of a still-outstanding record: increments ReapAttempts and sets NextReapAt (CC-F05).</summary>
    /// <param name="leaseId">The lease id.</param>
    /// <param name="nextAttemptAt">The earliest time the reaper may try again.</param>
    Task RecordReapFailureAsync(Guid leaseId, DateTimeOffset nextAttemptAt);

    /// <summary>True when an unrevoked probe lease exists for the connection test (one outstanding probe lease per test).</summary>
    /// <param name="connectionTestId">The connection test.</param>
    /// <returns>True when a probe lease with no RevokedAt exists for the test.</returns>
    Task<bool> HasOutstandingProbeLeaseAsync(Guid connectionTestId);

    /// <summary>True when an unrevoked probe lease exists for the relational job (one outstanding lease per job; W31).</summary>
    /// <param name="relationalJobId">The relational job.</param>
    /// <returns>True when a lease with no RevokedAt exists for the job.</returns>
    Task<bool> HasOutstandingRelationalJobLeaseAsync(Guid relationalJobId);

    /// <summary>True when an unrevoked lease exists for the email intake cycle or mailbox job (build-email-intake EI-C05: one open lease per owner).</summary>
    /// <param name="ownerId">The cycle or job id.</param>
    /// <param name="isMailboxJob">True for a mailbox job, false for a cycle.</param>
    /// <returns>True when one is outstanding.</returns>
    Task<bool> HasOutstandingIntakeLeaseAsync(Guid ownerId, bool isMailboxJob);

    /// <summary>Counts the probe leases issued to a tenant at or after the window start (revoked or not): the per-hour probe cap and quota input. Connection tests,
    /// relational jobs (except QueryTest jobs, SE-B03) and mailbox jobs count; email intake CYCLE leases and query test leases do not (they have their own caps, EI-R06 and SE-B03).</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="windowStart">The start of the trailing window.</param>
    /// <returns>The number of probe lease records issued in the window.</returns>
    Task<int> CountProbeLeasesAsync(Domain.ValueObjects.TenantId tenantId, DateTimeOffset windowStart);

    /// <summary>Counts the email intake cycle leases issued to a tenant at or after the window start (revoked or not): the input of the intake cap (EI-R06).</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="windowStart">The start of the trailing window.</param>
    /// <returns>The number of intake cycle lease records issued in the window. The default (test doubles) counts none.</returns>
    Task<int> CountIntakeCycleLeasesAsync(Domain.ValueObjects.TenantId tenantId, DateTimeOffset windowStart) => Task.FromResult(0);

    /// <summary>Counts the relational QUERY TEST leases issued to a tenant at or after the window start (revoked or not): the input of the query test cap (SE-B03). A query test lease is a lease of a relational job whose JobKind is QueryTest; it is NOT counted by <see cref="CountProbeLeasesAsync"/>.</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="windowStart">The start of the trailing window.</param>
    /// <returns>The number of query test lease records issued in the window. The default (test doubles) counts none.</returns>
    Task<int> CountQueryTestLeasesAsync(Domain.ValueObjects.TenantId tenantId, DateTimeOffset windowStart) => Task.FromResult(0);

    /// <summary>Counts the LinkLoginCheck leases issued to a tenant at or after the window start (revoked or not): the input of the link login check cap (build-project-connections-b L2). It is NOT counted by <see cref="CountProbeLeasesAsync"/>.</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="windowStart">The start of the trailing window.</param>
    /// <returns>The number of link login check lease records issued in the window. The default (test doubles) counts none.</returns>
    Task<int> CountLinkLoginCheckLeasesAsync(Domain.ValueObjects.TenantId tenantId, DateTimeOffset windowStart) => Task.FromResult(0);
}
