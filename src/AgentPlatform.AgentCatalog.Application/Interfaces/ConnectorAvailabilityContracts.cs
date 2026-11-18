// File: ConnectorAvailabilityContracts.cs
// A read-only port answering "may this connector operation run on this platform?" for callers that hold a
// connector type and an operation key but no tool version: a toolkit.http workflow node at run time (the Runner)
// and at promotion (the Registry), and the harness tool path. It reads the operations catalog
// (connectors.ConnectorOperations) for platform built-in connectors only (TenantId IS NULL, fail closed) and applies
// the one rule in ConnectorOperationRule, so every caller refuses with the same codes as agent tool pins.

using AgentPlatform.AgentCatalog.Domain.Rules;

namespace AgentPlatform.AgentCatalog.Application.Interfaces;

/// <summary>What the operations catalog says about one connector operation.</summary>
/// <param name="ConnectorType">The connector type asked about.</param>
/// <param name="EffectiveOperationKey">The operation key that was judged: the stored key, else the connector's default (HttpApi: request), else null.</param>
/// <param name="OperationStatus">The catalog Status of that operation, or null when it does not resolve (no row, no effective key, or not a platform built-in).</param>
/// <param name="ConnectorHasAvailableOperation">Whether the connector has at least one Available operation. False when it has none or is not a platform built-in.</param>
/// <param name="OperationIsInternal">Whether the catalog flags the operation internal (the HttpApi 'definition' engine entry). Callers of this reader hold no tool pin, so a flagged operation is always a direct pick and is refused with OPERATION_NOT_AVAILABLE.</param>
public sealed record ConnectorAvailability(
    string ConnectorType,
    string? EffectiveOperationKey,
    string? OperationStatus,
    bool ConnectorHasAvailableOperation,
    bool OperationIsInternal = false)
{
    /// <summary>Gets CONNECTOR_NOT_AVAILABLE, OPERATION_NOT_AVAILABLE, or null when the operation may run.</summary>
    public string? RefusalCode => ConnectorOperationRule.RefusalCode(OperationStatus, ConnectorHasAvailableOperation, OperationIsInternal);
}

/// <summary>Reads connector and operation availability from the operations catalog.</summary>
public interface IConnectorAvailabilityReader
{
    /// <summary>Reads the availability of one connector operation.</summary>
    /// <param name="connectorType">The connector type, e.g. HttpApi.</param>
    /// <param name="operationKey">The stored operation key; null or blank means the connector's default (only HttpApi has one).</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The facts; never null. An unknown connector or operation yields a refusing answer, not an exception.</returns>
    /// <exception cref="Exception">The catalog could not be read (database unreachable); callers must fail closed.</exception>
    Task<ConnectorAvailability> GetAsync(string connectorType, string? operationKey, CancellationToken cancellationToken);
}
