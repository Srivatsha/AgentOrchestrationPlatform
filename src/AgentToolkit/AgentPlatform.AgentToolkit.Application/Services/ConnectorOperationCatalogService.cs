// File: ConnectorOperationCatalogService.cs
// IConnectorOperationCatalogService over IConnectorCatalogStore: parses and bounds the filters, then reads.

using AgentPlatform.AgentToolkit.Application.Dtos;
using AgentPlatform.AgentToolkit.Application.Interfaces;
using AgentPlatform.AgentToolkit.Domain.Entities;
using AgentPlatform.AgentToolkit.Domain.Enums;

namespace AgentPlatform.AgentToolkit.Application.Services;

/// <summary>Validates catalog filters and reads the operations catalog through the store.</summary>
public sealed class ConnectorOperationCatalogService : IConnectorOperationCatalogService
{
    /// <summary>The longest search text accepted; longer text is refused rather than sent to the database.</summary>
    public const int MaxSearchLength = 100;

    private readonly IConnectorCatalogStore _store;

    /// <summary>Creates the service.</summary>
    /// <param name="store">The SQL-backed connector catalog store.</param>
    public ConnectorOperationCatalogService(IConnectorCatalogStore store) => _store = store;

    /// <inheritdoc />
    public Task<IReadOnlyList<ConnectorCatalogSummary>> ListConnectorsAsync(CancellationToken ct) => _store.ListSummariesAsync(ct);

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Read the summaries (the catalog holds a handful of connectors, so one read is cheaper than a second query shape).
    /// 2. Return the one whose type matches exactly, or null.
    /// </remarks>
    public async Task<ConnectorCatalogSummary?> GetConnectorAsync(string connectorType, CancellationToken ct)
    {
        var all = await _store.ListSummariesAsync(ct).ConfigureAwait(false);
        return all.FirstOrDefault(c => string.Equals(c.ConnectorType, connectorType, StringComparison.Ordinal));
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Parse the status text to the enum (anything but Available or Planned is an argument error, never passed to SQL).
    /// 2. Bound the search text; blank filters become null.
    /// 3. Ask the store, which returns null for an unknown connector.
    /// </remarks>
    public Task<IReadOnlyList<ConnectorOperation>?> ListOperationsAsync(string connectorType, string? category, string? status, string? search, CancellationToken ct)
    {
        ConnectorOperationStatus? parsedStatus = null;
        if (!string.IsNullOrWhiteSpace(status))
        {
            if (!Enum.TryParse<ConnectorOperationStatus>(status.Trim(), ignoreCase: true, out var value) || !Enum.IsDefined(value))
            {
                throw new ArgumentException("status must be 'Available' or 'Planned'.", nameof(status));
            }

            parsedStatus = value;
        }

        var text = string.IsNullOrWhiteSpace(search) ? null : search.Trim();
        if (text is { Length: > MaxSearchLength })
        {
            throw new ArgumentException($"search must be at most {MaxSearchLength} characters.", nameof(search));
        }

        var cat = string.IsNullOrWhiteSpace(category) ? null : category.Trim();
        return _store.GetOperationsAsync(connectorType, new ConnectorOperationFilter(cat, parsedStatus, text), ct);
    }
}
