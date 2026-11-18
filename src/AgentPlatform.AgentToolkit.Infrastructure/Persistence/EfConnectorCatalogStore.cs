// File: EfConnectorCatalogStore.cs
// (Amended for build-connector-operations-catalog: UpsertAsync now also writes EngineType, Source, the operations and their
// SchemaVersion, in one transaction, for a runtime connector registering itself at start. It never deletes and never rewrites
// a row whose Source is not 'Builtin'.)
// The real IConnectorCatalogStore implementation against AgentToolkitDbContext. The one subtle
// requirement here (flagged during pre-start review): connectors.ConnectorRegistry.ConnectorType
// already carries a UNIQUE constraint, and build-data-model-migrations' own dev seed already
// inserted a placeholder row with ConnectorType = "HttpApi" for other Tier 2 chunks' FK needs -
// UpsertAsync must update that existing row in place, never attempt a blind INSERT that would
// throw a unique-constraint violation the moment this component's own real HttpApi connector
// tries to register itself.

using AgentPlatform.AgentToolkit.Application.Dtos;
using AgentPlatform.AgentToolkit.Application.Interfaces;
using AgentPlatform.AgentToolkit.Domain.Entities;
using AgentPlatform.AgentToolkit.Domain.Enums;
using AgentPlatform.AgentToolkit.Infrastructure.Persistence.Records;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.AgentToolkit.Infrastructure.Persistence;

/// <summary>EF Core-backed <see cref="IConnectorCatalogStore"/> implementation.</summary>
public sealed class EfConnectorCatalogStore : IConnectorCatalogStore
{
    /// <summary>The Source value of every row this store writes (a runtime connector that registered itself).</summary>
    private const string BuiltinSource = "Builtin";

    private readonly AgentToolkitDbContext _dbContext;
    private readonly ILogger<EfConnectorCatalogStore>? _logger;

    /// <summary>Constructs the store with its DbContext.</summary>
    /// <param name="dbContext">The connectors-schema-scoped EF Core context.</param>
    /// <param name="logger">Optional logger (NLog behind ILogger); tests may omit it.</param>
    public EfConnectorCatalogStore(AgentToolkitDbContext dbContext, ILogger<EfConnectorCatalogStore>? logger = null)
    {
        _dbContext = dbContext;
        _logger = logger;
    }

    /// <summary>
    /// Registers a connector definition: inserts the registry row, its platform features and its operations, or converges the
    /// existing Builtin row to the definition. Never deletes.
    /// </summary>
    /// <param name="definition">The validated connector definition to persist.</param>
    /// <param name="ct">Cancellation for the database round-trip.</param>
    /// <returns>What the registration did.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="definition"/> is null.</exception>
    /// <remarks>
    /// Steps:
    /// 1. Run <see cref="UpsertOnceAsync"/>. Two hosts can start together and both see the row missing; the loser's insert
    ///    hits the UNIQUE key (SQL error 2627 or 2601). That one error is retried once from a clean change tracker, so the
    ///    second pass finds the winner's row and converges it, and two simultaneous Runner starts both succeed.
    /// 2. Any other failure propagates to the caller (the startup registration logs it and applies its retry policy).
    /// </remarks>
    public async Task<ConnectorRegistrationResult> UpsertAsync(ConnectorDefinition definition, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(definition);

        try
        {
            return await UpsertOnceAsync(definition, ct).ConfigureAwait(false);
        }
        catch (DbUpdateException ex) when (ex.InnerException is SqlException { Number: 2627 or 2601 })
        {
            _dbContext.ChangeTracker.Clear();
            return await UpsertOnceAsync(definition, ct).ConfigureAwait(false);
        }
    }

    /// <summary>One attempt at the registration, inside one short database transaction.</summary>
    /// <param name="definition">The definition to register.</param>
    /// <param name="ct">Cancellation for the database round-trips.</param>
    /// <returns>What the attempt did.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Open one transaction. Nothing outside the database is called inside it.
    /// 2. Look up the registry row by ConnectorType (the real UNIQUE key) with its platform features. If it exists and its
    ///    Source is not 'Builtin' (a migration seeded it, or a tenant definition owns it), commit nothing and return
    ///    SkippedNotBuiltin: a runtime never rewrites a row it does not own.
    /// 3. Insert the registry row (Source 'Builtin', TenantId NULL, EngineType from the definition) or update DisplayName,
    ///    Version and EngineType in place, keeping its ConnectorId. Replace the platform feature set. Save: the parent row is
    ///    written before any operation (the lock order the migration documents).
    /// 4. Load the connector's existing operations. For each declared operation: insert it (SchemaVersion 1, Source 'Builtin'),
    ///    or, when the existing row is Builtin, copy the descriptive fields and Status and bump SchemaVersion by exactly 1 when
    ///    the input schema or the output schema differs as JSON (the operation binding lives inside the input schema as
    ///    x-operationConfigSchema, so a binding change is a schema change). A row with another Source is left alone.
    /// 5. A Builtin operation the definition no longer declares is counted, logged at Warning and demoted to Planned (N3, C51); the row
    ///    is never deleted (tool versions may reference it).
    /// 6. Save and commit. When nothing differed, EF writes nothing and the outcome is Unchanged.
    /// </remarks>
    private async Task<ConnectorRegistrationResult> UpsertOnceAsync(ConnectorDefinition definition, CancellationToken ct)
    {
        await using var transaction = await _dbContext.Database.BeginTransactionAsync(ct).ConfigureAwait(false);

        var existing = await _dbContext.ConnectorRegistry
            .Include(c => c.Capabilities)
            .SingleOrDefaultAsync(c => c.ConnectorType == definition.ConnectorType, ct)
            .ConfigureAwait(false);

        if (existing is not null && !string.Equals(existing.Source, BuiltinSource, StringComparison.Ordinal))
        {
            _logger?.LogWarning(
                "Connector {ConnectorType} is owned by source {Source}; the runtime registration left it unchanged.",
                definition.ConnectorType, existing.Source);
            return new ConnectorRegistrationResult(ConnectorRegistrationOutcome.SkippedNotBuiltin);
        }

        var desiredCapabilities = definition.Capabilities.Select(CapabilityToString).ToHashSet(StringComparer.Ordinal);
        var inserted = existing is null;

        if (existing is null)
        {
            _dbContext.ConnectorRegistry.Add(new ConnectorRegistryRecord
            {
                ConnectorId = Guid.NewGuid(),
                ConnectorType = definition.ConnectorType,
                DisplayName = definition.DisplayName,
                Version = definition.Version,
                EngineType = definition.EngineType,
                Source = BuiltinSource,
                TenantId = null,
                Capabilities = desiredCapabilities
                    .Select(cap => new ConnectorCapabilityRecord { Capability = cap })
                    .ToList()
            });
        }
        else
        {
            existing.DisplayName = definition.DisplayName;
            existing.Version = definition.Version;
            existing.EngineType = definition.EngineType;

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

        var registryChanged = inserted || _dbContext.ChangeTracker.HasChanges();
        await _dbContext.SaveChangesAsync(ct).ConfigureAwait(false);

        var records = await _dbContext.ConnectorOperations
            .Where(o => o.ConnectorType == definition.ConnectorType)
            .ToListAsync(ct)
            .ConfigureAwait(false);
        var byKey = records.ToDictionary(o => o.OperationKey, StringComparer.Ordinal);

        int operationsInserted = 0, operationsUpdated = 0, bumps = 0, notDeclared = 0;
        foreach (var operation in definition.Operations)
        {
            if (!byKey.TryGetValue(operation.OperationKey, out var record))
            {
                _dbContext.ConnectorOperations.Add(new ConnectorOperationRecord
                {
                    OperationId = Guid.NewGuid(),
                    ConnectorType = operation.ConnectorType,
                    OperationKey = operation.OperationKey,
                    DisplayName = operation.DisplayName,
                    Category = operation.Category,
                    Description = operation.Description,
                    InputSchema = operation.InputSchemaJson,
                    OutputSchema = operation.OutputSchemaJson,
                    SideEffect = operation.SideEffect.ToString(),
                    CredentialScopeHint = operation.CredentialScopeHint,
                    Risk = operation.Risk.ToString(),
                    Status = operation.Status.ToString(),
                    MinConnectorVersion = operation.MinConnectorVersion,
                    SortOrder = operation.SortOrder,
                    IsInternal = operation.IsInternal,
                    SchemaVersion = 1,
                    Source = BuiltinSource
                });
                operationsInserted++;
                continue;
            }

            if (!string.Equals(record.Source, BuiltinSource, StringComparison.Ordinal))
            {
                continue;
            }

            var schemaChanged = !JsonEquivalent(record.InputSchema, operation.InputSchemaJson)
                || !JsonEquivalent(record.OutputSchema, operation.OutputSchemaJson);
            if (schemaChanged)
            {
                record.InputSchema = operation.InputSchemaJson;
                record.OutputSchema = operation.OutputSchemaJson;
                record.SchemaVersion += 1;
                bumps++;
            }

            record.DisplayName = operation.DisplayName;
            record.Category = operation.Category;
            record.Description = operation.Description;
            record.SideEffect = operation.SideEffect.ToString();
            record.CredentialScopeHint = operation.CredentialScopeHint;
            record.Risk = operation.Risk.ToString();
            record.Status = operation.Status.ToString();
            record.MinConnectorVersion = operation.MinConnectorVersion;
            record.SortOrder = operation.SortOrder;
            record.IsInternal = operation.IsInternal;
            if (_dbContext.Entry(record).State == EntityState.Modified)
            {
                operationsUpdated++;
            }
        }

        var declared = definition.Operations.Select(o => o.OperationKey).ToHashSet(StringComparer.Ordinal);
        foreach (var record in records.Where(r => !declared.Contains(r.OperationKey)
                     && string.Equals(r.Source, BuiltinSource, StringComparison.Ordinal)))
        {
            notDeclared++;
            // N3 (build-connector-framework, C51): an operation the embedded manifest no longer declares is demoted to Planned, never deleted
            // (tool versions may reference the row), so a run on it is refused OPERATION_NOT_AVAILABLE instead of still running.
            var wasAvailable = !string.Equals(record.Status, "Planned", StringComparison.Ordinal);
            record.Status = "Planned";
            _logger?.LogWarning(
                "Operation {OperationKey} of connector {ConnectorType} is in the catalog but no longer declared by its definition; demoted to Planned (was available: {WasAvailable}), row kept.",
                record.OperationKey, record.ConnectorType, wasAvailable);
        }

        var operationsChanged = _dbContext.ChangeTracker.HasChanges();
        await _dbContext.SaveChangesAsync(ct).ConfigureAwait(false);
        await transaction.CommitAsync(ct).ConfigureAwait(false);

        var outcome = inserted
            ? ConnectorRegistrationOutcome.Inserted
            : (registryChanged || operationsChanged ? ConnectorRegistrationOutcome.Updated : ConnectorRegistrationOutcome.Unchanged);
        return new ConnectorRegistrationResult(outcome, operationsInserted, operationsUpdated, bumps, notDeclared);
    }

    /// <summary>Compares two JSON texts by value, ignoring whitespace and property order.</summary>
    /// <param name="stored">The text stored in the database.</param>
    /// <param name="declared">The text the definition declares.</param>
    /// <returns>True when both parse and are deeply equal; false when they differ or the stored text is not valid JSON.</returns>
    private static bool JsonEquivalent(string stored, string declared)
    {
        try
        {
            return JsonNode.DeepEquals(JsonNode.Parse(stored), JsonNode.Parse(declared));
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>Reads every registered connector with its capabilities.</summary>
    /// <param name="ct">Cancellation for the database round-trip.</param>
    /// <returns>Every registered <see cref="ConnectorDefinition"/>.</returns>
    public async Task<IReadOnlyCollection<ConnectorDefinition>> GetAllAsync(CancellationToken ct)
    {
        var records = await _dbContext.ConnectorRegistry
            .Include(c => c.Capabilities)
            .AsNoTracking()
            .Where(c => c.TenantId == null) // platform built-ins only (fail closed); see the TenantId note on ListSummariesAsync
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
            .SingleOrDefaultAsync(c => c.ConnectorType == connectorType && c.TenantId == null, ct) // platform built-ins only (fail closed)
            .ConfigureAwait(false);

        return record is null ? null : ToDomain(record);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 0. Tenant scope: only platform built-in rows (TenantId IS NULL) are read, so a row owned by a tenant is never listed. This
    ///    fails closed. A later tenant-custom connector will read TenantId IS NULL OR TenantId = the caller's tenant, taking the
    ///    tenant from the authenticated principal, never from a request parameter.
    /// 1. Read the registry rows with their platform-feature (capability) rows.
    /// 2. Read the Status of every non-internal operation (one grouped query, no per-connector round-trips).
    /// 3. Combine into one summary per connector with total, available and planned counts, ordered by display name.
    /// </remarks>
    public async Task<IReadOnlyList<ConnectorCatalogSummary>> ListSummariesAsync(CancellationToken ct)
    {
        var connectors = await _dbContext.ConnectorRegistry
            .Include(c => c.Capabilities)
            .AsNoTracking()
            .Where(c => c.TenantId == null)
            .OrderBy(c => c.DisplayName)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        var counts = await _dbContext.ConnectorOperations
            .AsNoTracking()
            .Where(o => !o.IsInternal && _dbContext.ConnectorRegistry.Any(c => c.ConnectorType == o.ConnectorType && c.TenantId == null))
            .GroupBy(o => new { o.ConnectorType, o.Status })
            .Select(g => new { g.Key.ConnectorType, g.Key.Status, Count = g.Count() })
            .ToListAsync(ct)
            .ConfigureAwait(false);

        return connectors.Select(c =>
        {
            var mine = counts.Where(x => x.ConnectorType == c.ConnectorType).ToList();
            var available = mine.Where(x => x.Status == nameof(ConnectorOperationStatus.Available)).Sum(x => x.Count);
            var planned = mine.Where(x => x.Status == nameof(ConnectorOperationStatus.Planned)).Sum(x => x.Count);
            return new ConnectorCatalogSummary(
                c.ConnectorType, c.DisplayName, c.Version,
                c.Capabilities.Select(cap => cap.Capability).OrderBy(x => x, StringComparer.Ordinal).ToArray(),
                available + planned, available, planned, c.EngineType, c.Source);
        }).ToArray();
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. An unregistered connector type, or one owned by a tenant (TenantId not NULL), returns null (the endpoint answers 404). Platform
    ///    built-ins only, failing closed; a later tenant-custom connector will use TenantId IS NULL OR TenantId = the principal's tenant.
    /// 1b. Internal operations (IsInternal, for example the HttpApi 'definition' engine entry) are never returned.
    /// 2. Apply the filters in SQL: exact category, exact status, and a LIKE search over key, name, category and description
    ///    with the user text escaped so %, _ and [ match literally. Every value is a parameter; nothing is concatenated into SQL.
    /// 3. Order by SortOrder then key and map the text columns to the Domain enums.
    /// </remarks>
    public async Task<IReadOnlyList<ConnectorOperation>?> GetOperationsAsync(string connectorType, ConnectorOperationFilter filter, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(filter);
        var exists = await _dbContext.ConnectorRegistry.AsNoTracking().AnyAsync(c => c.ConnectorType == connectorType && c.TenantId == null, ct).ConfigureAwait(false);
        if (!exists)
        {
            return null;
        }

        var query = _dbContext.ConnectorOperations.AsNoTracking().Where(o => o.ConnectorType == connectorType && !o.IsInternal);
        if (filter.Category is { } category)
        {
            query = query.Where(o => o.Category == category);
        }

        if (filter.Status is { } status)
        {
            var statusText = status.ToString();
            query = query.Where(o => o.Status == statusText);
        }

        if (filter.Search is { } search)
        {
            var pattern = "%" + EscapeLike(search) + "%";
            query = query.Where(o =>
                EF.Functions.Like(o.OperationKey, pattern, "\\") ||
                EF.Functions.Like(o.DisplayName, pattern, "\\") ||
                EF.Functions.Like(o.Category, pattern, "\\") ||
                EF.Functions.Like(o.Description, pattern, "\\"));
        }

        var rows = await query.OrderBy(o => o.SortOrder).ThenBy(o => o.OperationKey).ToListAsync(ct).ConfigureAwait(false);
        return rows.Select(o => new ConnectorOperation(
            o.ConnectorType, o.OperationKey, o.DisplayName, o.Category, o.Description, o.InputSchema, o.OutputSchema,
            Enum.Parse<ConnectorOperationSideEffect>(o.SideEffect), o.CredentialScopeHint,
            Enum.Parse<ConnectorOperationRisk>(o.Risk), Enum.Parse<ConnectorOperationStatus>(o.Status),
            o.MinConnectorVersion, o.SortOrder, o.IsInternal)).ToArray();
    }

    /// <summary>Escapes the LIKE wildcards in user text, using backslash as the escape character.</summary>
    /// <param name="text">The raw search text.</param>
    /// <returns>Text that LIKE matches literally.</returns>
    private static string EscapeLike(string text) =>
        text.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("%", "\\%", StringComparison.Ordinal)
            .Replace("_", "\\_", StringComparison.Ordinal)
            .Replace("[", "\\[", StringComparison.Ordinal);

    /// <summary>Maps a persisted record (and its capability rows) back into a validated Domain entity.</summary>
    /// <param name="record">The EF Core-materialized registry row.</param>
    /// <returns>The equivalent <see cref="ConnectorDefinition"/>.</returns>
    private static ConnectorDefinition ToDomain(ConnectorRegistryRecord record)
    {
        var capabilities = record.Capabilities
            .Select(c => Enum.Parse<ConnectorCapabilityKind>(c.Capability))
            .ToArray();
        return new ConnectorDefinition(record.ConnectorType, record.DisplayName, record.Version, capabilities, record.EngineType);
    }

    /// <summary>Converts a <see cref="ConnectorCapabilityKind"/> to the exact string form the DB column stores.</summary>
    /// <param name="capability">The capability enum value.</param>
    /// <returns>The string form (the enum's own name, matching the DB comment's documented value set).</returns>
    private static string CapabilityToString(ConnectorCapabilityKind capability) => capability.ToString();
}
