// File: ILeaseReaper.cs
// The port the Broker's hosted sweep calls once per interval: revoke every lease record that is past its expiry and still outstanding.
// See LeaseReaperService for the idempotency and failure rules.

namespace AgentPlatform.CredentialBroker.Application.Interfaces;

/// <summary>Revokes expired, never-revoked leases.</summary>
public interface ILeaseReaper
{
    /// <summary>Runs one sweep.</summary>
    /// <param name="batchSize">The most records this sweep handles.</param>
    /// <param name="cancellationToken">Cancellation (host shutdown).</param>
    /// <returns>How many records were revoked and closed.</returns>
    Task<int> ReapExpiredAsync(int batchSize, CancellationToken cancellationToken = default);
}
