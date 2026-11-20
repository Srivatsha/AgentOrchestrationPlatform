// File: ConnectorOperationRule.cs
// Pure rules about which connector operation a tool version names (build-connector-operations-catalog).
//   * A NULL ConnectorOperationKey means the connector's default operation. This is ONE documented rule: only HttpApi has a
//     default ("request"), kept so every tool version saved before migration 0044 keeps working unchanged. Whether that
//     operation exists and can run is NOT a constant: it is read from connectors.ConnectorOperations like any other operation.
//     (A catalog flag for "default operation" was considered and rejected as a schema change for a single legacy case; a new
//     connector's tools name their operation explicitly.)
//   * Availability is enforced by the platform, from catalog DATA, not by the database. Two signals, two codes:
//       - OPERATION_NOT_AVAILABLE: the tool's operation exists but its Status is not Available (it is Planned: described only).
//       - CONNECTOR_NOT_AVAILABLE: the connector's registry row exists but the connector has NO Available operation at all
//         (no runtime registered it). This is the more specific, connector-wide refusal and wins when both apply.
//     Both are refused at draft save, publish, promotion and run, always with the same machine-readable codes.
//   * "Has a runtime" (HasRuntime) is true for exactly these ordinal pairs: HttpApi request, HttpApi definition, the three Relational operations, the 24 BrowserAutomation
//     operations (build-browser-engine), and (build-pdf-document-reading)
//     Documents read_document. The toolkit.http node still runs only HttpApi request (IsLegacyRequest); read_document runs through the Runner's
//     tool binding (agent tools and the tool.run step) and needs no credential.

namespace AgentPlatform.AgentCatalog.Domain.Rules;

/// <summary>Defaults and codes for the connector operation a tool version names.</summary>
public static class ConnectorOperationRule
{
    /// <summary>The error code returned wherever an operation that is not Available is refused.</summary>
    public const string NotAvailableCode = "OPERATION_NOT_AVAILABLE";

    /// <summary>The error code returned wherever a connector with no Available operation is refused.</summary>
    public const string ConnectorNotAvailableCode = "CONNECTOR_NOT_AVAILABLE";

    /// <summary>The catalog Status text of an operation that has a runtime.</summary>
    public const string AvailableStatus = "Available";

    /// <summary>The catalog Status text of an operation that is described only.</summary>
    public const string PlannedStatus = "Planned";

    /// <summary>The connector type that has a default operation.</summary>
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

    /// <summary>The key of the HttpApi operation that runs a published connector definition (build-connector-framework, D5).</summary>
    public const string HttpApiDefinitionOperationKey = "definition";

    /// <summary>The machine-readable code a run path returns for a definition-backed tool whose engine path is not wired in this host.</summary>
    public const string DefinitionRuntimeUnavailableCode = "DEFINITION_RUNTIME_UNAVAILABLE";

    /// <summary>
    /// The ONE rule for "has a runtime today": exactly the HttpApi connector's <c>request</c> and <c>definition</c> operations do,
    /// and the Documents connector's <c>read_document</c> operation.
    /// Run paths (ToolkitActionNodeExecutor, ToolkitInvokerAdapter, PinnedToolBinding) and promotion all call this. Which of the two
    /// runs is decided by <see cref="IsLegacyRequest"/> and <see cref="IsDefinition"/>, and for a tool by its three definition columns.
    /// </summary>
    /// <param name="connectorType">The connector type exactly as stored (not trimmed or case-folded).</param>
    /// <param name="effectiveOperationKey">The effective key from <see cref="EffectiveOperationKey"/> (not trimmed or case-folded).</param>
    /// <returns>True only for the exact, ordinal pair HttpApi + request.</returns>
    /// <remarks>
    /// The SQL catalog collation is case-insensitive, so a catalog lookup reports Available for variants such as "httpapi",
    /// "Request" or " request ". Those must not run or promote, so this comparison is deliberately ordinal and untrimmed.
    /// </remarks>
    public static bool HasRuntime(string? connectorType, string? effectiveOperationKey) =>
        IsLegacyRequest(connectorType, effectiveOperationKey) || IsDefinition(connectorType, effectiveOperationKey) || IsReadDocument(connectorType, effectiveOperationKey)
        || IsRelational(connectorType, effectiveOperationKey) || IsBrowser(connectorType, effectiveOperationKey);

    /// <summary>The connector type of the browser operations (build-browser-engine).</summary>
    public const string BrowserConnectorType = "BrowserAutomation";

    private static readonly HashSet<string> BrowserOperationKeys = new(StringComparer.Ordinal)
    {
        "open_browser", "navigate_to_url", "go_back", "go_forward", "refresh_page", "close_tab", "get_page_url", "handle_dialog", "upload_file", "wait_for_page_load",
        "click", "type_into", "set_text", "hover", "set_checked", "select_item", "send_hotkey", "scroll",
        "get_text", "get_attribute", "extract_table", "element_exists", "wait_for_element", "take_screenshot",
    };

    /// <summary>True only for the exact, ordinal pairs BrowserAutomation + one of the 24 browser operations that have a runtime (build-browser-engine, BE-C50): no prefix, no wildcard, no trimming or case folding. The other ten BrowserAutomation operations stay Planned and have no runtime.</summary>
    /// <param name="connectorType">The connector type exactly as stored.</param>
    /// <param name="effectiveOperationKey">The effective key, not trimmed or case-folded.</param>
    /// <returns>True for the 24 Available browser operations.</returns>
    public static bool IsBrowser(string? connectorType, string? effectiveOperationKey) =>
        string.Equals(connectorType, BrowserConnectorType, StringComparison.Ordinal) && effectiveOperationKey is not null && BrowserOperationKeys.Contains(effectiveOperationKey);

    /// <summary>True only for the exact, ordinal pairs Relational + query, read_table or describe_schema (build-data-engine-relational: the Runner's relational engine, which needs a pinned definition and connection).</summary>
    /// <param name="connectorType">The connector type exactly as stored.</param>
    /// <param name="effectiveOperationKey">The effective key, not trimmed or case-folded.</param>
    /// <returns>True for the three Relational operations.</returns>
    public static bool IsRelational(string? connectorType, string? effectiveOperationKey) =>
        string.Equals(connectorType, "Relational", StringComparison.Ordinal) && effectiveOperationKey is "query" or "read_table" or "describe_schema";

    /// <summary>The connector type of the built-in document reader (build-pdf-document-reading).</summary>
    public const string DocumentsConnectorType = "Documents";

    /// <summary>The key of the Documents connector's read operation.</summary>
    public const string ReadDocumentOperationKey = "read_document";

    /// <summary>True only for the exact, ordinal pair Documents + read_document (the built-in PDF reader, which runs in the Runner with no credential).</summary>
    /// <param name="connectorType">The connector type exactly as stored.</param>
    /// <param name="effectiveOperationKey">The effective key, not trimmed or case-folded.</param>
    /// <returns>True for Documents + read_document.</returns>
    public static bool IsReadDocument(string? connectorType, string? effectiveOperationKey) =>
        string.Equals(connectorType, DocumentsConnectorType, StringComparison.Ordinal)
        && string.Equals(effectiveOperationKey, ReadDocumentOperationKey, StringComparison.Ordinal);

    /// <summary>True only for the exact, ordinal pair HttpApi + request (the legacy free-URL path, which a definition tool never takes, C25).</summary>
    /// <param name="connectorType">The connector type exactly as stored.</param>
    /// <param name="effectiveOperationKey">The effective key, not trimmed or case-folded.</param>
    /// <returns>True for HttpApi + request.</returns>
    public static bool IsLegacyRequest(string? connectorType, string? effectiveOperationKey) =>
        string.Equals(connectorType, HttpApiConnectorType, StringComparison.Ordinal)
        && string.Equals(effectiveOperationKey, HttpApiDefaultOperationKey, StringComparison.Ordinal);

    /// <summary>True only for the exact, ordinal pair HttpApi + definition (a definition-backed tool; needs its three pin columns).</summary>
    /// <param name="connectorType">The connector type exactly as stored.</param>
    /// <param name="effectiveOperationKey">The effective key, not trimmed or case-folded.</param>
    /// <returns>True for HttpApi + definition.</returns>
    public static bool IsDefinition(string? connectorType, string? effectiveOperationKey) =>
        string.Equals(connectorType, HttpApiConnectorType, StringComparison.Ordinal)
        && string.Equals(effectiveOperationKey, HttpApiDefinitionOperationKey, StringComparison.Ordinal);

    /// <summary>Gets whether a resolved catalog status means the operation is described only (Planned).</summary>
    /// <param name="operationStatus">The resolved status text, or null when none was resolved.</param>
    /// <returns>True only for Planned.</returns>
    public static bool IsPlanned(string? operationStatus) =>
        string.Equals(operationStatus, PlannedStatus, StringComparison.Ordinal);

    /// <summary>Decides whether a tool must be refused because its connector or operation is not Available, and with which code.</summary>
    /// <param name="operationStatus">The catalog Status of the tool's effective operation, or null when it cannot be resolved (no catalog row, or the connector is not a platform built-in).</param>
    /// <param name="connectorHasAvailableOperation">Whether the connector has at least one Available operation. False when it has none or the answer is unknown: this fails closed.</param>
    /// <param name="internalPickedDirectly">True when the operation is flagged internal in the catalog and the caller is not the definition-backed path (a tool with its three pin columns, or the engine itself). Refused as OPERATION_NOT_AVAILABLE.</param>
    /// <returns>CONNECTOR_NOT_AVAILABLE, OPERATION_NOT_AVAILABLE, or null when neither refusal applies.</returns>
    /// <remarks>
    /// Steps:
    /// 1. A connector with no Available operation is refused as a whole (CONNECTOR_NOT_AVAILABLE), whatever the operation's own row says.
    /// 1b. An internal operation picked directly is refused (OPERATION_NOT_AVAILABLE).
    /// 2. Otherwise an operation whose Status is missing (it cannot be resolved) or is not Available is refused (OPERATION_NOT_AVAILABLE).
    ///    Unknown never counts as available. Callers that can tell a missing operation apart (draft save) report "not an operation of
    ///    this connector" before they consult this rule.
    /// </remarks>
    public static string? RefusalCode(string? operationStatus, bool connectorHasAvailableOperation, bool internalPickedDirectly = false)
    {
        if (!connectorHasAvailableOperation)
        {
            return ConnectorNotAvailableCode;
        }

        // An internal engine entry (IsInternal, e.g. HttpApi 'definition') named directly is not a tool author's operation.
        if (internalPickedDirectly)
        {
            return NotAvailableCode;
        }

        return !string.Equals(operationStatus, AvailableStatus, StringComparison.Ordinal)
            ? NotAvailableCode
            : null;
    }
}
