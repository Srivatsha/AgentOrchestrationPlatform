// File: IServiceAccountReader.cs
// Reads registered service accounts (tenancy.ServiceAccounts). Used by the host to turn a validated service
// token's client id into a service principal, so only a registered, active account can ever act.

namespace AgentPlatform.IdentityAccess.Application.Interfaces;

using AgentPlatform.IdentityAccess.Application.Models;

/// <summary>Looks up registered service accounts.</summary>
public interface IServiceAccountReader
{
    /// <summary>Finds an ACTIVE service account by client id.</summary>
    /// <param name="clientId">The client id from the validated token.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The account, or null when it is unknown or inactive. Never throws for an unknown id.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Match ClientId exactly (case-sensitive ordinal comparison done after the query so the database collation cannot widen the match).
    /// 2. Return null when there is no match or the account is not active.
    /// </remarks>
    Task<ServiceAccount?> FindActiveByClientIdAsync(string clientId, CancellationToken cancellationToken = default);
}
