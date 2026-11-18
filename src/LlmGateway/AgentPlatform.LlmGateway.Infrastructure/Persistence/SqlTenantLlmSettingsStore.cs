// File: SqlTenantLlmSettingsStore.cs
// The SQL implementation of ITenantLlmSettingsStore over llm.TenantSettings. A tenant with no row has every
// switch at its default (RequireProjectKeys false).

using AgentPlatform.LlmGateway.Application.Interfaces;

using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace AgentPlatform.LlmGateway.Infrastructure.Persistence;

/// <summary>Reads and writes llm.TenantSettings.</summary>
public sealed class SqlTenantLlmSettingsStore : ITenantLlmSettingsStore
{
    private readonly IDbContextFactory<LlmSettingsDbContext> _factory;
    private readonly TimeProvider _time;

    /// <summary>Creates the store.</summary>
    /// <param name="factory">Creates short-lived contexts.</param>
    /// <param name="time">The clock.</param>
    public SqlTenantLlmSettingsStore(IDbContextFactory<LlmSettingsDbContext> factory, TimeProvider time)
    {
        _factory = factory;
        _time = time;
    }

    /// <inheritdoc/>
    public async Task<bool> GetRequireProjectKeysAsync(Guid tenantId, CancellationToken ct)
    {
        await using var db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        return await db.TenantSettings.AsNoTracking()
            .Where(s => s.TenantId == tenantId)
            .Select(s => s.RequireProjectKeys)
            .SingleOrDefaultAsync(ct).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Load the tenant's row, or create it.
    /// 2. Set the value, time and actor; save. A concurrent first write (unique violation) retries once as an update.
    /// </remarks>
    public async Task SetRequireProjectKeysAsync(Guid tenantId, bool requireProjectKeys, Guid actorUserId, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            await using var db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);
            var row = await db.TenantSettings.SingleOrDefaultAsync(s => s.TenantId == tenantId, ct).ConfigureAwait(false);
            if (row is null)
            {
                row = new TenantSettingsRecord { TenantId = tenantId };
                db.TenantSettings.Add(row);
            }

            row.RequireProjectKeys = requireProjectKeys;
            row.UpdatedAt = _time.GetUtcNow().UtcDateTime;
            row.UpdatedByUserId = actorUserId;

            try
            {
                await db.SaveChangesAsync(ct).ConfigureAwait(false);
                return;
            }
            catch (DbUpdateException ex) when (attempt == 1 && ex.InnerException is SqlException { Number: 2627 or 2601 })
            {
                // Another writer created the row first; loop and update it.
            }
        }
    }
}
