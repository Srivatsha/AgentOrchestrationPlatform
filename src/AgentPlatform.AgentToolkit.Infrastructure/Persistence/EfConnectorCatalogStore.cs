// File: EfConnectorCatalogStore.cs
// The real IConnectorCatalogStore implementation against AgentToolkitDbContext. The one subtle
// requirement here (flagged during pre-start review): connectors.ConnectorRegistry.ConnectorType
// already carries a UNIQUE constraint, and build-data-model-migrations' own dev seed already
// inserted a placeholder row with ConnectorType = "HttpApi" for other Tier 2 chunks' FK needs -
// UpsertAsync must update that existing row in place, never attempt a blind INSERT that would
// throw a unique-constraint violation the moment this component's own real HttpApi connector
// tries to register itself.

using AgentPlatform.AgentToolkit.Application.Interfaces;
using AgentPlatform.AgentToolkit.Domain.Entities;
using AgentPlatform.AgentToolkit.Domain.Enums;
using AgentPlatform.AgentToolkit.Infrastructure.Persistence.Records;
using Microsoft.EntityFrameworkCore;

namespace AgentPlatform.AgentToolkit.Infrastructure.Persistence;

/// <summary>EF Core-backed <see cref="IConnectorCatalogStore"/> implementation.</summary>
public sealed class EfConnectorCatalogStore : IConnectorCatalogStore
{
    private readonly AgentToolkitDbContext _dbContext;

    /// <summary>Constructs the store with its DbContext.</summary>
    /// <param name="dbContext">The connectors-schema-scoped EF Core context.</param>
    public EfConnectorCatalogStore(AgentToolkitDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    /// <summary>
    /// Inserts a new catalog row, or updates the existing one, for the given connector type.
    /// </summary>
    /// <param name="definition">The validated connector definition to persist.</param>
    /// <param name="ct">Cancellation for the database round-trip.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="definition"/> is null.</exception>
    /// <remarks>
    /// Steps:
    /// 1. Look up an existing row by ConnectorType (the DB's real UNIQUE key) with its
    ///    capability rows eagerly loaded — never by ConnectorId, since a fresh
    ///    <see cref="ConnectorDefinition"/> built at process startup has no prior identity to
    ///    match against.
    /// 2. If found, update DisplayName/Version in place and replace the capability set (remove
    ///    rows no longer declared, add newly declared ones) rather than deleting and
    ///    re-inserting the parent row — this preserves the existing ConnectorId, which other
    ///    Tier 2 chunks may already hold a foreign key to.
    /// 3. If not found, insert a brand-new row (and its capability rows) with a fresh
    ///    ConnectorId.
    /// 4. Save changes in one round-trip.
    /// </remarks>
    public async Task UpsertAsync(ConnectorDefinition definition, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(definition);

        var existing = await _dbContext.ConnectorRegistry
            .Include(c => c.Capabilities)
            .SingleOrDefaultAsync(c => c.ConnectorType == definition.ConnectorType, ct)
            .ConfigureAwait(false);

        var desiredCapabilities = definition.Capabilities.Select(CapabilityToString).ToHashSet(StringComparer.Ordinal);

        if (existing is null)
        {
            var record = new ConnectorRegistryRecord
            {
                ConnectorId = Guid.NewGuid(),
                ConnectorType = definition.ConnectorType,
                DisplayName = definition.DisplayName,
                Version = definition.Version,
                Capabilities = desiredCapabilities
                    .Select(cap => new ConnectorCapabilityRecord { Capability = cap })
                    .ToList()
            };
            _dbContext.ConnectorRegistry.Add(record);
        }
        else
        {
            existing.DisplayName = definition.DisplayName;
            existing.Version = definition.Version;

            var currentCapabilities = existing.Capabilities.Select(c => c.Capability).ToHashSet(StringComparer.Ordinal);
            var toRemove = existing.Capabilities.Where(c => !desiredCapabilities.Contains(c.Capability)).ToList();
            foreach (var remove in toRemove)
            {
                existing.Capabilities.Remove(remove);
                _dbContext.ConnectorCapabilities.Remove(remove);
            }

            foreach (var toAdd in desiredCapabilities.Where(cap => !currentCapabilities.Contains(cap)))
            {
                existing.Capabilities.Add(new ConnectorCapabilityRecord { ConnectorId = existing.ConnectorId, Capability = toAdd });
            }
        }

        await _dbContext.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Reads every registered connector with its capabilities.</summary>
    /// <param name="ct">Cancellation for the database round-trip.</param>
    /// <returns>Every registered <see cref="ConnectorDefinition"/>.</returns>
    public async Task<IReadOnlyCollection<ConnectorDefinition>> GetAllAsync(CancellationToken ct)
    {
        var records = await _dbContext.ConnectorRegistry
            .Include(c => c.Capabilities)
            .AsNoTracking()
            .ToListAsync(ct)
            .ConfigureAwait(false);

        return records.Select(ToDomain).ToArray();
    }

    /// <summary>Reads one connector's catalog entry by its type key, if registered.</summary>
    /// <param name="connectorType">The connector type key to look up.</param>
    /// <param name="ct">Cancellation for the database round-trip.</param>
    /// <returns>The matching <see cref="ConnectorDefinition"/>, or <c>null</c> if not registered.</returns>
    public async Task<ConnectorDefinition?> GetByTypeAsync(string connectorType, CancellationToken ct)
    {
        var record = await _dbContext.ConnectorRegistry
            .Include(c => c.Capabilities)
            .AsNoTracking()
            .SingleOrDefaultAsync(c => c.ConnectorType == connectorType, ct)
            .ConfigureAwait(false);

        return record is null ? null : ToDomain(record);
    }

    /// <summary>Maps a persisted record (and its capability rows) back into a validated Domain entity.</summary>
    /// <param name="record">The EF Core-materialized registry row.</param>
    /// <returns>The equivalent <see cref="ConnectorDefinition"/>.</returns>
    private static ConnectorDefinition ToDomain(ConnectorRegistryRecord record)
    {
        var capabilities = record.Capabilities
            .Select(c => Enum.Parse<ConnectorCapabilityKind>(c.Capability))
            .ToArray();
        return new ConnectorDefinition(record.ConnectorType, record.DisplayName, record.Version, capabilities);
    }

    /// <summary>Converts a <see cref="ConnectorCapabilityKind"/> to the exact string form the DB column stores.</summary>
    /// <param name="capability">The capability enum value.</param>
    /// <returns>The string form (the enum's own name, matching the DB comment's documented value set).</returns>
    private static string CapabilityToString(ConnectorCapabilityKind capability) => capability.ToString();
}
