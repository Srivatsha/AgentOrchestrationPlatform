// File: IConnectorRegistrationService.cs
// The use-case port above the raw IConnectorCatalogStore - see ConnectorRegistrationService.cs's
// own header for why this extra layer exists rather than callers hitting the store directly.

using AgentPlatform.AgentToolkit.Domain.Entities;

namespace AgentPlatform.AgentToolkit.Application.Interfaces;

/// <summary>Registers a connector implementation in the catalog, cross-checked against the in-process runtime registry.</summary>
public interface IConnectorRegistrationService
{
    /// <summary>Registers (or updates) one connector's catalog entry.</summary>
    /// <param name="definition">The validated connector definition to register.</param>
    /// <param name="ct">Cancellation for the underlying database round-trip.</param>
    /// <returns>What the registration did to the catalog.</returns>
    /// <exception cref="InvalidOperationException">Thrown when <paramref name="definition"/>'s ConnectorType has no matching runtime registration in <see cref="IConnectorRegistry"/>.</exception>
    Task<Dtos.ConnectorRegistrationResult> RegisterAsync(ConnectorDefinition definition, CancellationToken ct);
}
