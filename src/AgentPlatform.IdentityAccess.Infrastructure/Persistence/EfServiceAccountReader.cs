// File: EfServiceAccountReader.cs
// EF Core implementation of IServiceAccountReader over tenancy.ServiceAccounts.

namespace AgentPlatform.IdentityAccess.Infrastructure.Persistence;

using Microsoft.EntityFrameworkCore;

using AgentPlatform.IdentityAccess.Application.Interfaces;
using AgentPlatform.IdentityAccess.Application.Models;

/// <summary>Reads registered service accounts.</summary>
public sealed class EfServiceAccountReader : IServiceAccountReader
{
    private readonly IdentityAccessDbContext _db;

    /// <summary>Creates the reader.</summary>
    /// <param name="db">The IdentityAccess context.</param>
    public EfServiceAccountReader(IdentityAccessDbContext db) => _db = db;

    /// <inheritdoc />
    public async Task<ServiceAccount?> FindActiveByClientIdAsync(string clientId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(clientId))
        {
            return null;
        }

        var rows = await _db.ServiceAccounts.AsNoTracking()
            .Where(a => a.ClientId == clientId && a.IsActive)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        // The database collation is case-insensitive; the match here is exact so "Agent-Runner" is not "agent-runner".
        var row = rows.FirstOrDefault(a => string.Equals(a.ClientId, clientId, StringComparison.Ordinal));
        return row is null ? null : new ServiceAccount(row.ServiceAccountId, row.ClientId, row.IsActive);
    }
}
