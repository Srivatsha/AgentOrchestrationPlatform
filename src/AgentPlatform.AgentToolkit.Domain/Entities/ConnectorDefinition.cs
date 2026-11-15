// File: ConnectorDefinition.cs
// The rich Domain entity behind one row of connectors.ConnectorRegistry plus its associated
// connectors.ConnectorCapabilities rows (data-model-specification.md §4.7/§8.7). Kept separate
// from the Infrastructure EF Core "record" types that map directly to those tables, per the
// Project structure convention: Domain must not know EF Core exists, and a persistence-shaped
// record (nullable navigation collections, no invariants enforced) is not the same thing as a
// type that guarantees its own validity by construction.

using AgentPlatform.AgentToolkit.Domain.Enums;

namespace AgentPlatform.AgentToolkit.Domain.Entities;

/// <summary>
/// A validated catalog entry describing one connector implementation: its unique type key, a
/// human-readable display name, its version, and the capabilities it declares. This is what
/// Studio's node palette ultimately reads (via the catalog store) to know which connector types
/// exist and what optional capabilities (e.g. screenshot capture) each one supports.
/// </summary>
public sealed class ConnectorDefinition
{
    /// <summary>The unique connector type key (e.g. "HttpApi") — matches <see cref="Application.Interfaces.IToolConnector.ConnectorType"/> exactly and the DB's UNIQUE constraint on ConnectorType.</summary>
    public string ConnectorType { get; }

    /// <summary>Human-readable name shown in Studio's node palette (e.g. "Generic HTTP/REST API").</summary>
    public string DisplayName { get; }

    /// <summary>Semantic version string for this connector implementation (e.g. "1.0.0").</summary>
    public string Version { get; }

    /// <summary>The set of optional capabilities this connector implementation actually supports, with no duplicates (shown as "platform features").</summary>
    public IReadOnlyCollection<ConnectorCapabilityKind> Capabilities { get; }

    /// <summary>The code family that runs this connector's operations (for example "HttpApi"); stored in connectors.ConnectorRegistry.EngineType.</summary>
    public string EngineType { get; }

    /// <summary>
    /// The operations this definition declares, each with its input and output schema. Populated for a definition built from a manifest;
    /// empty for a definition read back through <c>IConnectorCatalogStore.GetAllAsync</c> (read operations through GetOperationsAsync).
    /// </summary>
    public IReadOnlyList<ConnectorOperation> Operations { get; }

    /// <summary>
    /// Constructs a validated connector definition. Throws immediately on any invalid input
    /// rather than allowing an incomplete/nonsensical catalog entry to exist in memory.
    /// </summary>
    /// <param name="connectorType">Must be non-empty and at most 100 characters (matches the DB column's NVARCHAR(100) width).</param>
    /// <param name="displayName">Must be non-empty and at most 200 characters (matches DisplayName's NVARCHAR(200) width).</param>
    /// <param name="version">Must be non-empty and at most 50 characters (matches Version's NVARCHAR(50) width).</param>
    /// <param name="capabilities">The distinct capabilities this connector supports; may be empty (e.g. a plain API connector with no screenshot/recording/file-upload ability).</param>
    /// <param name="engineType">The engine family (at most 50 characters). When null the connector type is used, which is what every connector did before engines were named.</param>
    /// <param name="operations">The operations the definition declares, or null for none. Keys must be unique, match <c>^[a-z0-9_]+$</c> and belong to this connector type.</param>
    /// <exception cref="ArgumentException">Thrown when any string argument is null/whitespace or exceeds its column-width limit.</exception>
    /// <remarks>
    /// Steps:
    /// 1. Validate ConnectorType, DisplayName, and Version are each non-empty and within the
    ///    exact width the DB schema enforces — failing fast here means a bad value is rejected
    ///    in Domain, before ever reaching a SQL round-trip that would fail with a less useful
    ///    truncation/constraint error.
    /// 2. De-duplicate the incoming capability list (a HashSet-backed copy) since
    ///    connectors.ConnectorCapabilities' primary key is (ConnectorId, Capability) — a
    ///    duplicate here would otherwise surface only as a DB-level PK violation.
    /// 2b. Validate the operations: each belongs to this connector type, its key matches the catalog's key format, and no key repeats.
    /// 3. Store everything as immutable, read-only state — a ConnectorDefinition never changes
    ///    after construction; a "new version" is a new ConnectorDefinition instance.
    /// </remarks>
    public ConnectorDefinition(
        string connectorType,
        string displayName,
        string version,
        IEnumerable<ConnectorCapabilityKind> capabilities,
        string? engineType = null,
        IEnumerable<ConnectorOperation>? operations = null)
    {
        ConnectorType = ValidateBounded(connectorType, nameof(connectorType), 100);
        DisplayName = ValidateBounded(displayName, nameof(displayName), 200);
        Version = ValidateBounded(version, nameof(version), 50);
        Capabilities = capabilities.Distinct().ToArray();
        EngineType = ValidateBounded(engineType ?? ConnectorType, nameof(engineType), 50);

        var list = (operations ?? Array.Empty<ConnectorOperation>()).ToList();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var operation in list)
        {
            if (!string.Equals(operation.ConnectorType, ConnectorType, StringComparison.Ordinal))
            {
                throw new ArgumentException($"Operation '{operation.OperationKey}' belongs to connector '{operation.ConnectorType}', not '{ConnectorType}'.", nameof(operations));
            }

            if (!IsValidOperationKey(operation.OperationKey))
            {
                throw new ArgumentException($"Operation key '{operation.OperationKey}' must match ^[a-z0-9_]+$ and be at most 100 characters.", nameof(operations));
            }

            if (!seen.Add(operation.OperationKey))
            {
                throw new ArgumentException($"Operation key '{operation.OperationKey}' is declared twice.", nameof(operations));
            }
        }

        Operations = list;
    }

    /// <summary>Gets whether an operation key has the catalog's key format: 1 to 100 characters, lower-case letters, digits and underscores only.</summary>
    /// <param name="key">The candidate key.</param>
    /// <returns>True when the key is acceptable.</returns>
    public static bool IsValidOperationKey(string? key) =>
        !string.IsNullOrEmpty(key) && key.Length <= 100 && key.All(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '_');

    /// <summary>
    /// Convenience check used by callers deciding whether to expose an <c>ISupportsScreenshot</c>
    /// affordance for this connector type without needing to inspect <see cref="Capabilities"/> directly.
    /// </summary>
    /// <returns><c>true</c> if this definition declares <see cref="ConnectorCapabilityKind.Screenshot"/>.</returns>
    public bool SupportsScreenshot() => Capabilities.Contains(ConnectorCapabilityKind.Screenshot);

    /// <summary>Validates a string is non-empty and within a maximum length, returning the trimmed value.</summary>
    /// <param name="value">The raw value to validate.</param>
    /// <param name="paramName">The constructor parameter name, for a useful exception message.</param>
    /// <param name="maxLength">The maximum allowed length, matching the backing DB column's width.</param>
    /// <returns>The trimmed, validated value.</returns>
    /// <exception cref="ArgumentException">Thrown when the value is null/whitespace or exceeds <paramref name="maxLength"/>.</exception>
    private static string ValidateBounded(string value, string paramName, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException($"{paramName} must not be null or empty.", paramName);
        }

        var trimmed = value.Trim();
        if (trimmed.Length > maxLength)
        {
            throw new ArgumentException($"{paramName} must be at most {maxLength} characters (was {trimmed.Length}).", paramName);
        }

        return trimmed;
    }
}
