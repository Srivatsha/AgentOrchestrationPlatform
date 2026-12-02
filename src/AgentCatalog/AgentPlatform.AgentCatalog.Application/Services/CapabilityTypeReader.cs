// File: CapabilityTypeReader.cs
// build-capabilities-17a. The read side of the capability list for GET /api/v1/capability-types: keys, names, engines, operations with their Read or Write class, descriptions, whether
// each operation is enabled and whether the platform has a run-time adapter for each capability. The list comes from the database (ref.CapabilityCodes and ref.CapabilityOperations)
// through the cached ICapabilityCatalogReader; it carries no tenant data, so it cannot leak anything about a tenant. The route's own policy (agents.view) still applies.

using AgentPlatform.AgentCatalog.Application.Models;

namespace AgentPlatform.AgentCatalog.Application.Services;

/// <summary>Lists the capability types the platform offers.</summary>
public interface ICapabilityTypeReader
{
    /// <summary>Lists every capability type in display order, including rows that have no adapter yet (flagged not available) and disabled operations (flagged).</summary>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The capability types with their operations.</returns>
    Task<IReadOnlyList<CapabilityTypeInfo>> ListAsync(CancellationToken cancellationToken);
}

/// <summary>Maps the loaded capability list to the read model.</summary>
public sealed class CapabilityTypeReader : ICapabilityTypeReader
{
    private readonly ICapabilityCatalogReader _catalog;

    /// <summary>Creates the reader.</summary>
    /// <param name="catalog">The cached capability list.</param>
    public CapabilityTypeReader(ICapabilityCatalogReader catalog) => _catalog = catalog;

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Load the cached list.
    /// 2. Map each capability, in order, with its operations mapped to Read or Write.
    /// </remarks>
    public async Task<IReadOnlyList<CapabilityTypeInfo>> ListAsync(CancellationToken cancellationToken)
    {
        var catalog = await _catalog.GetAsync(cancellationToken).ConfigureAwait(false);
        return catalog.Types
            .Select(c => new CapabilityTypeInfo(
                c.Key, c.DisplayName, c.Description, c.EngineType, c.RequiresConnection, c.SupportsSecureText, c.IsAvailable,
                c.Operations.Select(o => new CapabilityOperationInfo(o.Key, o.DisplayName, o.IsWrite ? "Write" : "Read", o.Description, o.IsEnabled)).ToArray()))
            .ToArray();
    }
}
