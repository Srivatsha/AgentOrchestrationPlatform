// File: SqlCapabilityCatalogReader.cs
// ICapabilityCatalogReader over ref.CapabilityCodes and ref.CapabilityOperations (build-capabilities-17a, owner decision 2026-12-02: the capability list is data). It reads the whole
// list in ONE round trip (two result sets, no per-capability query) and keeps it in a per-process cache that is refreshed on a short interval, so a request never pays an N+1 and a
// change to the tables shows up within the interval. Reference data only: no tenant filter is needed and none of it is tenant data. The only thing code adds is "has a run-time adapter"
// (CapabilityRegistry.HasAdapter) and the connector type of that adapter; a row with no adapter is returned flagged not available. If the read fails, the exception is thrown and
// nothing is served from a stale list longer than the interval, so callers fail closed.

using AgentPlatform.AgentCatalog.Application.Models;
using AgentPlatform.AgentCatalog.Domain.Rules;

namespace AgentPlatform.AgentCatalog.Infrastructure.Persistence;

/// <summary>Reads the capability list from the database with a short per-process cache.</summary>
public sealed class SqlCapabilityCatalogReader : ICapabilityCatalogReader
{
    /// <summary>How long a loaded list is served before the next request reloads it.</summary>
    public static readonly TimeSpan DefaultRefreshInterval = TimeSpan.FromSeconds(60);

    private readonly string _connectionString;
    private readonly TimeSpan _refreshInterval;
    private readonly TimeProvider _clock;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private CapabilityCatalog? _cached;
    private DateTimeOffset _loadedAt;

    /// <summary>Creates the reader.</summary>
    /// <param name="connectionString">The platform database.</param>
    /// <param name="refreshInterval">How long a loaded list is served; null uses <see cref="DefaultRefreshInterval"/>.</param>
    /// <param name="clock">The clock (tests pass a fake); null uses the system clock.</param>
    public SqlCapabilityCatalogReader(string connectionString, TimeSpan? refreshInterval = null, TimeProvider? clock = null)
    {
        _connectionString = connectionString;
        _refreshInterval = refreshInterval ?? DefaultRefreshInterval;
        _clock = clock ?? TimeProvider.System;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Serve the cached list while it is younger than the refresh interval.
    /// 2. Otherwise take the gate (one reload at a time), check again, and load both tables in one batch.
    /// 3. Keep the new list and the load time; a failed load throws and leaves the old cache to expire.
    /// </remarks>
    public async Task<CapabilityCatalog> GetAsync(CancellationToken cancellationToken)
    {
        if (_cached is { } fresh && _clock.GetUtcNow() - _loadedAt < _refreshInterval)
        {
            return fresh;
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_cached is { } again && _clock.GetUtcNow() - _loadedAt < _refreshInterval)
            {
                return again;
            }

            var loaded = await LoadAsync(cancellationToken).ConfigureAwait(false);
            _cached = loaded;
            _loadedAt = _clock.GetUtcNow();
            return loaded;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Loads the capability list from both tables in one round trip.</summary>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The list in display order (SortOrder, then key); operations in SortOrder, then key.</returns>
    /// <remarks>
    /// Steps:
    /// 1. One batch with two SELECTs (codes, then operations), both ordered.
    /// 2. Group the operations by capability key in memory.
    /// 3. Build each type with the adapter facts from code (HasAdapter, connector type).
    /// </remarks>
    private async Task<CapabilityCatalog> LoadAsync(CancellationToken cancellationToken)
    {
        await using var connection = await SqlCatalogSupport.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        await using var command = SqlCatalogSupport.Command(
            connection, null,
            @"SELECT CapabilityKey, DisplayName, Description, RequiresConnection, EngineType, SupportsSecureText
              FROM ref.CapabilityCodes ORDER BY SortOrder, CapabilityKey;
              SELECT CapabilityKey, OperationKey, DisplayName, Description, IsWrite, IsEnabled
              FROM ref.CapabilityOperations ORDER BY SortOrder, OperationKey;");
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

        var codes = new List<(string Key, string Name, string Description, bool RequiresConnection, string? Engine, bool SecureText)>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            codes.Add((reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetBoolean(3), reader.IsDBNull(4) ? null : reader.GetString(4), reader.GetBoolean(5)));
        }

        var operations = new Dictionary<string, List<CapabilityOperation>>(StringComparer.Ordinal);
        await reader.NextResultAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var key = reader.GetString(0);
            if (!operations.TryGetValue(key, out var list))
            {
                operations[key] = list = new List<CapabilityOperation>();
            }

            list.Add(new CapabilityOperation(reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetBoolean(4), reader.GetBoolean(5)));
        }

        var types = codes.Select(c => new CapabilityType(
            c.Key, c.Name, c.Description, c.RequiresConnection, c.Engine,
            CapabilityRegistry.ConnectorTypeFor(c.Key), c.SecureText, CapabilityRegistry.HasAdapter(c.Key),
            operations.TryGetValue(c.Key, out var ops) ? ops : new List<CapabilityOperation>())).ToArray();
        return new CapabilityCatalog(types);
    }
}
