// File: ConnectorOperationRule.cs
// Pure rules about which connector operation a tool version names (build-connector-operations-catalog).
//   * A NULL ConnectorOperationKey means the connector's default operation. Only HttpApi has one ("request"), so every
//     tool version saved before migration 0044 keeps working unchanged.
//   * Status is enforced by the platform, not the database: a Planned operation (described only, no runtime) is refused
//     at draft save, at publish, at promotion and at run, always with the same machine-readable code.

namespace AgentPlatform.AgentCatalog.Domain.Rules;

/// <summary>Defaults and codes for the connector operation a tool version names.</summary>
public static class ConnectorOperationRule
{
    /// <summary>The error code returned wherever a Planned operation is refused.</summary>
    public const string NotAvailableCode = "OPERATION_NOT_AVAILABLE";

    /// <summary>The catalog Status text of an operation that has a runtime.</summary>
    public const string AvailableStatus = "Available";

    /// <summary>The catalog Status text of an operation that is described only.</summary>
    public const string PlannedStatus = "Planned";

    /// <summary>The connector type that has a runtime today.</summary>
    public const string HttpApiConnectorType = "HttpApi";

    /// <summary>The key of the HttpApi default operation.</summary>
    public const string HttpApiDefaultOperationKey = "request";

    /// <summary>Gets the default operation key of a connector, or null when it has none.</summary>
    /// <param name="connectorType">The connector type.</param>
    /// <returns>"request" for HttpApi; null for every other connector type.</returns>
    public static string? DefaultOperationKey(string connectorType) =>
        string.Equals(connectorType, HttpApiConnectorType, StringComparison.Ordinal) ? HttpApiDefaultOperationKey : null;

    /// <summary>Gets the operation key a tool version effectively uses.</summary>
    /// <param name="connectorType">The tool version's connector type.</param>
    /// <param name="storedKey">The stored key; null means the connector's default.</param>
    /// <returns>The stored key, else the connector's default, else null.</returns>
    public static string? EffectiveOperationKey(string connectorType, string? storedKey) =>
        string.IsNullOrWhiteSpace(storedKey) ? DefaultOperationKey(connectorType) : storedKey;

    /// <summary>Gets whether a resolved catalog status means the operation must not be saved, published, promoted or run.</summary>
    /// <param name="operationStatus">The resolved status text, or null when none was resolved.</param>
    /// <returns>True only for Planned.</returns>
    public static bool IsPlanned(string? operationStatus) =>
        string.Equals(operationStatus, PlannedStatus, StringComparison.Ordinal);
}
