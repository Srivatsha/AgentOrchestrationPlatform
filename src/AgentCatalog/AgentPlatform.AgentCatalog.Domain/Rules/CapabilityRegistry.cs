// File: CapabilityRegistry.cs
// build-capabilities-17a. The platform-owned list of capabilities an agent version may declare (decision B, step 17 brief section 1): each has a key, the engine a connection
// must have, the operations it offers with their Read or Write class, and a short plain-language description. The registry is code, so it is reviewed and versioned with the
// platform; the matching rows in ref.CapabilityCodes (migration 0082) carry only the key, the engine type and whether a connection is needed, and a test proves every operation
// key named here exists in connectors.ConnectorOperations and is Available.
//
// Operation keys are the REAL connector operation keys (the same keys a project link's Selected list uses), so 17b's run-time link gate compares like with like:
//   browser: open_browser, navigate_to_url, click (Write), type_into (Write), get_text, extract_table   (ConnectorType BrowserAutomation, engine type Browser)
//   sql:     describe_schema, read_table, query (an approved query, by name)                               (ConnectorType Relational, engine type Relational; read-only)
//   calculate: evaluate, which has NO connection and NO row in connectors.ConnectorOperations: it runs in the merged Expressions engine (run-time exposure is 17b).
// The registry holds no connection, no tenant and no secret.

namespace AgentPlatform.AgentCatalog.Domain.Rules;

/// <summary>One operation of a capability.</summary>
/// <param name="Key">The connector operation key (for calculate, the platform's own key).</param>
/// <param name="IsWrite">True when the operation changes something (click, type_into): the version then needs a second person to publish.</param>
/// <param name="Description">A short plain-language description of the action.</param>
public sealed record CapabilityOperation(string Key, bool IsWrite, string Description);

/// <summary>One capability the platform offers.</summary>
/// <param name="Key">The stable capability key (browser, sql, calculate).</param>
/// <param name="DisplayName">The name shown to people.</param>
/// <param name="Description">What the capability lets an agent do.</param>
/// <param name="ConnectorType">The connectors.ConnectorOperations connector type of its operations, or null for a connection-less capability.</param>
/// <param name="EngineType">The connectors.ConnectorDefinitions.EngineType a connection must have, or null for a connection-less capability.</param>
/// <param name="SupportsSecureText">True when the builder may fix a Credential asset name for typing a login (browser only).</param>
/// <param name="Operations">The operations with their classes.</param>
public sealed record CapabilityType(
    string Key,
    string DisplayName,
    string Description,
    string? ConnectorType,
    string? EngineType,
    bool SupportsSecureText,
    IReadOnlyList<CapabilityOperation> Operations)
{
    /// <summary>True when a declaration must name a connection (and false when it must not).</summary>
    public bool RequiresConnection => ConnectorType is not null;

    /// <summary>Finds an operation by its exact key (ordinal, no trimming or case folding).</summary>
    /// <param name="operationKey">The key.</param>
    /// <returns>The operation, or null when this capability has none by that key.</returns>
    public CapabilityOperation? FindOperation(string operationKey) =>
        Operations.FirstOrDefault(o => string.Equals(o.Key, operationKey, StringComparison.Ordinal));
}

/// <summary>The code registry of capabilities.</summary>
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

    /// <summary>Every capability, in display order.</summary>
    public static IReadOnlyList<CapabilityType> All { get; } = new CapabilityType[]
    {
        new(Browser, "Browser", "Open pages, read text and tables, and (when allowed) click and type on one approved web connection.",
            ConnectorOperationRule.BrowserConnectorType, "Browser", SupportsSecureText: true, new CapabilityOperation[]
            {
                new("open_browser", false, "Open the browser on the connection's start page."),
                new("navigate_to_url", false, "Go to another page the connection allows."),
                new("click", true, "Click an element on the page."),
                new(TypeIntoOperationKey, true, "Type text into a field."),
                new("get_text", false, "Read the text of an element."),
                new("extract_table", false, "Read a table from the page."),
            }),
        new(Sql, "SQL data", "Describe the schema, read tables and run approved queries on one approved database connection. Read-only.",
            "Relational", "Relational", SupportsSecureText: false, new CapabilityOperation[]
            {
                new("describe_schema", false, "List the tables and columns the connection exposes."),
                new("read_table", false, "Read rows from an exposed table."),
                new("query", false, "Run an approved query by its name and description."),
            }),
        new(Calculate, "Calculate", "Evaluate an expression with the platform expression engine. Uses no connection.",
            ConnectorType: null, EngineType: null, SupportsSecureText: false, new CapabilityOperation[]
            {
                new("evaluate", false, "Evaluate an expression."),
            }),
    };

    /// <summary>Finds a capability by its exact key.</summary>
    /// <param name="key">The key (ordinal; no trimming or case folding).</param>
    /// <returns>The capability, or null when the key is not registered.</returns>
    public static CapabilityType? Find(string? key) =>
        key is null ? null : All.FirstOrDefault(c => string.Equals(c.Key, key, StringComparison.Ordinal));

    /// <summary>True when a declaration needs a second person to publish: an allowed operation writes, or secure text is set.</summary>
    /// <param name="capabilityKey">The capability key.</param>
    /// <param name="allowedOperations">The declared operation keys.</param>
    /// <param name="secureTextAssetName">The fixed Credential asset name, or null.</param>
    /// <returns>True when maker-checker applies. An unknown capability or operation counts as needing a checker (fail closed).</returns>
    /// <remarks>
    /// Steps:
    /// 1. Secure text always needs a checker.
    /// 2. An unknown capability needs a checker.
    /// 3. Otherwise any allowed operation that is a Write in the registry, or is not in the registry, needs one.
    /// </remarks>
    public static bool RequiresChecker(string capabilityKey, IEnumerable<string> allowedOperations, string? secureTextAssetName)
    {
        if (!string.IsNullOrWhiteSpace(secureTextAssetName))
        {
            return true;
        }

        var capability = Find(capabilityKey);
        return capability is null || allowedOperations.Any(o => capability.FindOperation(o) is not { IsWrite: false });
    }
}
