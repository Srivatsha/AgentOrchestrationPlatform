// File: CapabilityRegistry.cs
// build-capabilities-17a. The shapes of the capability list and the few rules that stay in code (owner decision 2026-12-02: the list itself comes from the database).
//
// DATA (read through ICapabilityCatalogReader, never written here): the capability types, their operations, each operation's Read or Write class, descriptions, enabled flag and whether a
// capability supports secure text live in ref.CapabilityCodes and ref.CapabilityOperations (migrations 0082 and 0083). The seeded operation keys are the REAL connector operation keys (the
// same keys a project link's Selected list uses), so 17b's run-time link gate compares like with like:
//   browser: open_browser, navigate_to_url, click (Write), type_into (Write), get_text, extract_table   (ConnectorType BrowserAutomation, engine type Browser)
//   sql:     describe_schema, read_table, query (an approved query, by name)                               (ConnectorType Relational, engine type Relational; read-only)
//   calculate: evaluate, which has NO connection and NO row in connectors.ConnectorOperations: it runs in the merged Expressions engine (run-time exposure is 17b).
//
// CODE (this file): the set of capability keys that have a run-time adapter (like ConnectorOperationRule.HasRuntime: a database row with no adapter is listed as not available and cannot be
// declared), the connector type each adapter's operations live under (so browser and sql operation keys can be checked against connectors.ConnectorOperations), and the maker-checker
// decision over a loaded capability type. The registry holds no connection, no tenant and no secret.

namespace AgentPlatform.AgentCatalog.Domain.Rules;

/// <summary>One operation of a capability, as read from ref.CapabilityOperations.</summary>
/// <param name="Key">The connector operation key (for calculate, the platform's own key).</param>
/// <param name="DisplayName">The name shown to people.</param>
/// <param name="Description">A short plain-language description of the action.</param>
/// <param name="IsWrite">True when the operation changes something (click, type_into): the version then needs a second person to publish.</param>
/// <param name="IsEnabled">False stops NEW declarations of the operation; published versions that already hold it are unchanged.</param>
public sealed record CapabilityOperation(string Key, string DisplayName, string Description, bool IsWrite, bool IsEnabled = true);

/// <summary>One capability type, as read from ref.CapabilityCodes with its operations.</summary>
/// <param name="Key">The stable capability key (browser, sql, calculate).</param>
/// <param name="DisplayName">The name shown to people.</param>
/// <param name="Description">What the capability lets an agent do.</param>
/// <param name="RequiresConnection">True when a declaration must name a connection (and false when it must not).</param>
/// <param name="EngineType">The connectors.ConnectorDefinitions.EngineType a connection must have, or null for a connection-less capability.</param>
/// <param name="ConnectorType">The connectors.ConnectorOperations connector type of its operations (from the adapter map in code), or null when none.</param>
/// <param name="SupportsSecureText">True when the builder may fix a Credential asset name for typing a login.</param>
/// <param name="IsAvailable">True when the platform has a run-time adapter for this key; a row without one is listed but cannot be declared.</param>
/// <param name="Operations">The operations with their classes, in display order.</param>
public sealed record CapabilityType(
    string Key,
    string DisplayName,
    string Description,
    bool RequiresConnection,
    string? EngineType,
    string? ConnectorType,
    bool SupportsSecureText,
    bool IsAvailable,
    IReadOnlyList<CapabilityOperation> Operations)
{
    /// <summary>Finds an operation by its exact key (ordinal, no trimming or case folding).</summary>
    /// <param name="operationKey">The key.</param>
    /// <returns>The operation, or null when this capability has none by that key.</returns>
    public CapabilityOperation? FindOperation(string operationKey) =>
        Operations.FirstOrDefault(o => string.Equals(o.Key, operationKey, StringComparison.Ordinal));
}

/// <summary>A loaded snapshot of the capability list.</summary>
public sealed class CapabilityCatalog
{
    /// <summary>Creates a snapshot.</summary>
    /// <param name="types">The capability types in display order.</param>
    public CapabilityCatalog(IReadOnlyList<CapabilityType> types) => Types = types;

    /// <summary>Every capability type in display order.</summary>
    public IReadOnlyList<CapabilityType> Types { get; }

    /// <summary>Finds a capability by its exact key.</summary>
    /// <param name="key">The key (ordinal; no trimming or case folding).</param>
    /// <returns>The capability, or null when the key is not in the list.</returns>
    public CapabilityType? Find(string? key) =>
        key is null ? null : Types.FirstOrDefault(c => string.Equals(c.Key, key, StringComparison.Ordinal));
}

/// <summary>The rules about capabilities that stay in code.</summary>
public static class CapabilityRegistry
{
    /// <summary>The key of the browser capability.</summary>
    public const string Browser = "browser";

    /// <summary>The key of the SQL data capability.</summary>
    public const string Sql = "sql";

    /// <summary>The key of the connection-less calculate capability.</summary>
    public const string Calculate = "calculate";

    /// <summary>The browser operation that types text; secure text is only meaningful with it.</summary>
    public const string TypeIntoOperationKey = "type_into";

    /// <summary>The Relational connector type under which the sql capability's operations live in connectors.ConnectorOperations.</summary>
    public const string RelationalConnectorType = "Relational";

    /// <summary>The capability keys that have a run-time adapter, mapped to the connector type their operations live under (null for a connection-less adapter).</summary>
    private static readonly IReadOnlyDictionary<string, string?> Adapters = new Dictionary<string, string?>(StringComparer.Ordinal)
    {
        [Browser] = ConnectorOperationRule.BrowserConnectorType,
        [Sql] = RelationalConnectorType,
        [Calculate] = null,
    };

    /// <summary>The capability keys that have a run-time adapter.</summary>
    public static IReadOnlyCollection<string> AdapterKeys => Adapters.Keys.ToArray();

    /// <summary>True when the platform has a run-time adapter for the capability key.</summary>
    /// <param name="capabilityKey">The key (ordinal).</param>
    /// <returns>True when an adapter exists.</returns>
    public static bool HasAdapter(string? capabilityKey) => capabilityKey is not null && Adapters.ContainsKey(capabilityKey);

    /// <summary>Gets the connectors.ConnectorOperations connector type the key's operations live under.</summary>
    /// <param name="capabilityKey">The key (ordinal).</param>
    /// <returns>The connector type, or null when the capability has no adapter or no connector rows (calculate).</returns>
    public static string? ConnectorTypeFor(string capabilityKey) => Adapters.TryGetValue(capabilityKey, out var type) ? type : null;

    /// <summary>True when a declaration needs a second person to publish: an allowed operation writes, or secure text is set.</summary>
    /// <param name="capability">The capability type loaded from the database, or null when the key is not in the list.</param>
    /// <param name="allowedOperations">The declared operation keys.</param>
    /// <param name="secureTextAssetName">The fixed Credential asset name, or null.</param>
    /// <returns>True when maker-checker applies. An unknown capability or operation counts as needing a checker (fail closed).</returns>
    /// <remarks>
    /// Steps:
    /// 1. Secure text always needs a checker.
    /// 2. An unknown capability needs a checker.
    /// 3. Otherwise any allowed operation that is a Write in the list, or is not in the list, needs one (a disabled operation keeps its class).
    /// </remarks>
    public static bool RequiresChecker(CapabilityType? capability, IEnumerable<string> allowedOperations, string? secureTextAssetName)
    {
        if (!string.IsNullOrWhiteSpace(secureTextAssetName))
        {
            return true;
        }

        return capability is null || allowedOperations.Any(o => capability.FindOperation(o) is not { IsWrite: false });
    }
}
