// File: EfServicePrincipalReader.cs
// The real IServicePrincipalReader over tenancy.ServiceAccounts and tenancy.ServiceAccountPermissions (migration 0040). It mirrors what the
// identity component's service-principal checks do for the Platform API (an ACTIVE account, matched by client id exactly, holding the code), with
// no second source of truth: the same two tables decide what the Runner may do at the Platform API and at the Broker. Fails closed: a database
// error answers false (and is logged), it never throws into the authorization pipeline.

namespace AgentPlatform.CredentialBroker.Infrastructure.Persistence.Readers;

using AgentPlatform.CredentialBroker.Application.Interfaces;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

/// <summary>Answers service-account permission questions from the real tenancy tables.</summary>
public sealed class EfServicePrincipalReader : IServicePrincipalReader
{
    private readonly CredentialBrokerDbContext _db;
    private readonly ILogger<EfServicePrincipalReader> _logger;

    /// <summary>Creates the reader.</summary>
    /// <param name="db">The Broker's narrow DbContext.</param>
    /// <param name="logger">Logs a failed lookup (exception type only).</param>
    public EfServicePrincipalReader(CredentialBrokerDbContext db, ILogger<EfServicePrincipalReader> logger)
    {
        _db = db;
        _logger = logger;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Refuse a blank client id or permission code (Unknown).
    /// 2. Find the account with that client id (the database collation is case-insensitive, so the match is re-checked exactly): none is Unknown, an inactive one is Inactive.
    /// 3. An active account holds the permission or not (Granted or PermissionMissing). Any exception answers Unknown.
    /// </remarks>
    public async Task<ServiceAccountStanding> GetStandingAsync(string clientId, string permissionCode, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(clientId) || string.IsNullOrWhiteSpace(permissionCode))
        {
            return new ServiceAccountStanding(ServiceAccountStatus.Unknown, null);
        }

        try
        {
            var accounts = await _db.ServiceAccounts.AsNoTracking()
                .Where(a => a.ClientId == clientId)
                .Select(a => new { a.ServiceAccountId, a.ClientId, a.IsActive })
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);

            var account = accounts.FirstOrDefault(a => string.Equals(a.ClientId, clientId, StringComparison.Ordinal));
            if (account is null)
            {
                return new ServiceAccountStanding(ServiceAccountStatus.Unknown, null);
            }

            if (!account.IsActive)
            {
                return new ServiceAccountStanding(ServiceAccountStatus.Inactive, account.ServiceAccountId);
            }

            var holds = await _db.ServiceAccountPermissions.AsNoTracking()
                .AnyAsync(p => p.ServiceAccountId == account.ServiceAccountId && p.PermissionCode == permissionCode, cancellationToken)
                .ConfigureAwait(false);
            return new ServiceAccountStanding(holds ? ServiceAccountStatus.Granted : ServiceAccountStatus.PermissionMissing, account.ServiceAccountId);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "The service account status lookup failed ({FailureType}); answering Unknown.", ex.GetType().Name);
            return new ServiceAccountStanding(ServiceAccountStatus.Unknown, null);
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Refuse a blank client id or permission code.
    /// 2. Find the ACTIVE account with that client id (the database collation is case-insensitive, so the match is re-checked exactly here).
    /// 3. True only when that account holds the permission in tenancy.ServiceAccountPermissions. Any exception answers false.
    /// </remarks>
    public async Task<bool> HoldsPermissionAsync(string clientId, string permissionCode, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(clientId) || string.IsNullOrWhiteSpace(permissionCode))
        {
            return false;
        }

        try
        {
            var accounts = await _db.ServiceAccounts.AsNoTracking()
                .Where(a => a.ClientId == clientId && a.IsActive)
                .Select(a => new { a.ServiceAccountId, a.ClientId })
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);

            var account = accounts.FirstOrDefault(a => string.Equals(a.ClientId, clientId, StringComparison.Ordinal));
            if (account is null)
            {
                return false;
            }

            return await _db.ServiceAccountPermissions.AsNoTracking()
                .AnyAsync(p => p.ServiceAccountId == account.ServiceAccountId && p.PermissionCode == permissionCode, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "The service permission lookup failed ({FailureType}); answering false.", ex.GetType().Name);
            return false;
        }
    }
}
