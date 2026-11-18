// File: SqlRoutingRouteStore.cs
// The SQL implementation of IRoutingRouteStore over llm.Routes and llm.RouteChainEntries. A save replaces a
// route's WHOLE ordered chain inside one transaction (delete the old entries, insert the new ones with
// ordinals 1..n), so a reader never sees a half-written chain. Every query filters by explicit TenantId;
// a route of another tenant is indistinguishable from a missing one.

using AgentPlatform.LlmGateway.Application.Interfaces;
using AgentPlatform.LlmGateway.Application.Models;
using AgentPlatform.LlmGateway.Domain.Exceptions;

using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace AgentPlatform.LlmGateway.Infrastructure.Persistence;

/// <summary>Reads and writes a tenant's routes.</summary>
public sealed class SqlRoutingRouteStore : IRoutingRouteStore
{
    private readonly IDbContextFactory<LlmSettingsDbContext> _factory;
    private readonly TimeProvider _time;

    /// <summary>Creates the store.</summary>
    /// <param name="factory">Creates short-lived contexts.</param>
    /// <param name="time">The clock.</param>
    public SqlRoutingRouteStore(IDbContextFactory<LlmSettingsDbContext> factory, TimeProvider time)
    {
        _factory = factory;
        _time = time;
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<RouteDefinition>> ListAsync(Guid tenantId, CancellationToken ct)
    {
        await using var db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var routes = await db.Routes.AsNoTracking().Include(r => r.Entries)
            .Where(r => r.TenantId == tenantId)
            .OrderBy(r => r.RouteKind).ThenBy(r => r.RouteKey)
            .ToListAsync(ct).ConfigureAwait(false);
        return routes.Select(ToDefinition).ToList();
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. In one transaction, load the tenant's route of that kind and key.
    /// 2. Replace mode requires it to exist; create mode requires it not to.
    /// 3. Remove the old entries and insert the new chain with ordinals 1..n; stamp the time and actor.
    /// 4. A unique violation from a concurrent create is reported as RouteAlreadyExistsException.
    /// </remarks>
    public async Task<RouteDefinition> SaveAsync(Guid tenantId, string routeKind, string routeKey, IReadOnlyList<RouteChainEntryInput> chain, Guid actorUserId, RouteSaveMode mode, CancellationToken ct)
    {
        await using var db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        await using var transaction = await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false);

        var route = await db.Routes.Include(r => r.Entries)
            .SingleOrDefaultAsync(r => r.TenantId == tenantId && r.RouteKind == routeKind && r.RouteKey == routeKey, ct).ConfigureAwait(false);

        if (route is null && mode == RouteSaveMode.ReplaceExisting)
        {
            throw new RouteNotFoundException(routeKind, routeKey);
        }

        if (route is not null && mode == RouteSaveMode.CreateNew)
        {
            throw new RouteAlreadyExistsException(routeKind, routeKey);
        }

        if (route is null)
        {
            route = new RouteRecord { RouteId = Guid.NewGuid(), TenantId = tenantId, RouteKind = routeKind, RouteKey = routeKey };
            db.Routes.Add(route);
        }
        else
        {
            db.RouteChainEntries.RemoveRange(route.Entries);
            route.Entries.Clear();
            // The old rows must be deleted before rows with the same (RouteId, Ordinal) keys are inserted.
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }

        route.UpdatedAt = _time.GetUtcNow().UtcDateTime;
        route.UpdatedByUserId = actorUserId;
        for (var i = 0; i < chain.Count; i++)
        {
            var input = chain[i];
            route.Entries.Add(new RouteChainEntryRecord
            {
                RouteId = route.RouteId,
                Ordinal = i + 1,
                ProviderId = input.ProviderId,
                ModelId = input.ModelId.Trim(),
                ContextWindowTokens = input.ContextWindowTokens,
                InputPricePer1KUsd = input.InputPricePer1KUsd,
                OutputPricePer1KUsd = input.OutputPricePer1KUsd,
                Enabled = input.Enabled
            });
        }

        try
        {
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            await transaction.CommitAsync(ct).ConfigureAwait(false);
        }
        catch (DbUpdateException ex) when (ex.InnerException is SqlException { Number: 2627 or 2601 })
        {
            throw new RouteAlreadyExistsException(routeKind, routeKey);
        }

        return ToDefinition(route);
    }

    /// <inheritdoc/>
    public async Task<bool> DeleteAsync(Guid tenantId, string routeKind, string routeKey, CancellationToken ct)
    {
        await using var db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var route = await db.Routes.SingleOrDefaultAsync(r => r.TenantId == tenantId && r.RouteKind == routeKind && r.RouteKey == routeKey, ct).ConfigureAwait(false);
        if (route is null)
        {
            return false;
        }

        db.Routes.Remove(route);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return true;
    }

    /// <summary>Maps a record to the admin-facing definition, chain in ordinal order.</summary>
    private static RouteDefinition ToDefinition(RouteRecord route) =>
        new(
            route.RouteKind,
            route.RouteKey,
            DateTime.SpecifyKind(route.UpdatedAt, DateTimeKind.Utc),
            route.UpdatedByUserId,
            route.Entries.OrderBy(e => e.Ordinal)
                .Select(e => new RouteChainEntryInput(e.ProviderId, e.ModelId, e.ContextWindowTokens, e.InputPricePer1KUsd, e.OutputPricePer1KUsd, e.Enabled))
                .ToList());
}
