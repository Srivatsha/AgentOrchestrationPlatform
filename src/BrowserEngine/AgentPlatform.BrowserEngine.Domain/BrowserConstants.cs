// File: BrowserConstants.cs
// Names the Browser engine shares across layers (build-browser-engine; threat model section 7.6): the catalog connector type, the engine type the connector
// definitions use, and the operation keys. Exactly the 24 operations of AvailableOperationKeys have a runtime; the 10 of PlannedOperationKeys stay Planned and
// are refused at tool save, publish, promotion and run (BE-C50). Pure data: no behaviour that depends on a browser.

namespace AgentPlatform.BrowserEngine.Domain;

/// <summary>Names and operation key sets of the Browser engine.</summary>
public static class BrowserConstants
{
    /// <summary>The catalog connector type of the browser operations (connectors.ConnectorRegistry, migration 0044).</summary>
    public const string ConnectorType = "BrowserAutomation";

    /// <summary>The engine type of a browser connector definition and its connections (the engine, not the catalog connector type).</summary>
    public const string EngineType = "Browser";

    /// <summary>The credential target type a Browser connection's secure text uses (part 2).</summary>
    public const string CredentialTargetType = "Browser";

    /// <summary>The 24 operations that have a runtime (threat model 7.6), in catalog sort order.</summary>
    public static readonly IReadOnlyList<string> AvailableOperationKeys = new[]
    {
        "open_browser", "navigate_to_url", "go_back", "go_forward", "refresh_page", "close_tab", "get_page_url", "handle_dialog", "upload_file", "wait_for_page_load",
        "click", "type_into", "set_text", "hover", "set_checked", "select_item", "send_hotkey", "scroll",
        "get_text", "get_attribute", "extract_table", "element_exists", "wait_for_element", "take_screenshot",
    };

    /// <summary>The 10 operations that stay Planned (threat model 7.6): high-risk, vision or window operations, and the three element-set operations awaiting a read-back review.</summary>
    public static readonly IReadOnlyList<string> PlannedOperationKeys = new[]
    {
        "inject_javascript", "set_browser_data", "get_browser_data", "block_user_input", "drag_and_drop", "ocr_text", "window_operation", "set_focus", "find_elements", "for_each_element",
    };

    private static readonly HashSet<string> Available = new(AvailableOperationKeys, StringComparer.Ordinal);

    /// <summary>Tells whether an operation key is one of the 24 that have a runtime (ordinal, untrimmed, case sensitive).</summary>
    /// <param name="operationKey">The effective operation key.</param>
    /// <returns>True for exactly the 24 keys.</returns>
    public static bool HasRuntime(string? operationKey) => operationKey is not null && Available.Contains(operationKey);
}
