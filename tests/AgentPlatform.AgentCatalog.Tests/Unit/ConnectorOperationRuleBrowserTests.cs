// File: ConnectorOperationRuleBrowserTests.cs
// BE-C50: the "has a runtime" rule after build-browser-engine. HasRuntime is true for the exact, ordinal pair BrowserAutomation plus each of the 24 operations of threat model
// section 7.6, and for nothing else: the other ten BrowserAutomation operations (inject_javascript, set_browser_data, get_browser_data, block_user_input, drag_and_drop,
// ocr_text, window_operation, set_focus, find_elements, for_each_element) stay without a runtime, no prefix or wildcard matches, and a case or whitespace variant never matches.

using AgentPlatform.AgentCatalog.Domain.Rules;
using Xunit;

namespace AgentPlatform.AgentCatalog.Tests.Unit;

/// <summary>The browser pairs of the runtime rule.</summary>
public sealed class ConnectorOperationRuleBrowserTests
{
    private static readonly string[] Available =
    {
        "open_browser", "navigate_to_url", "go_back", "go_forward", "refresh_page", "close_tab", "get_page_url", "handle_dialog", "upload_file", "wait_for_page_load",
        "click", "type_into", "set_text", "hover", "set_checked", "select_item", "send_hotkey", "scroll",
        "get_text", "get_attribute", "extract_table", "element_exists", "wait_for_element", "take_screenshot",
    };

    private static readonly string[] Planned =
    {
        "inject_javascript", "set_browser_data", "get_browser_data", "block_user_input", "drag_and_drop", "ocr_text", "window_operation", "set_focus", "find_elements", "for_each_element",
    };

    /// <summary>All 34 catalog keys with the expected answer: 24 true, 10 false.</summary>
    [Fact]
    public void BrowserRuntimePairsExact()
    {
        Assert.Equal(34, Available.Length + Planned.Length);
        Assert.All(Available, key => Assert.True(ConnectorOperationRule.HasRuntime("BrowserAutomation", key), key));
        Assert.All(Planned, key => Assert.False(ConnectorOperationRule.HasRuntime("BrowserAutomation", key), key));
    }

    /// <summary>The pair is exact: another connector with the same key, a variant of either name, a prefix and a wildcard do not have a runtime.</summary>
    [Theory]
    [InlineData("HttpApi", "click")]
    [InlineData("Slack", "open_browser")]
    [InlineData("browserautomation", "click")]
    [InlineData("BrowserAutomation ", "click")]
    [InlineData("BrowserAutomation", "Click")]
    [InlineData("BrowserAutomation", " click")]
    [InlineData("BrowserAutomation", "click ")]
    [InlineData("BrowserAutomation", "cli")]
    [InlineData("BrowserAutomation", "click*")]
    [InlineData("BrowserAutomation", "*")]
    [InlineData("BrowserAutomation", "")]
    [InlineData("BrowserAutomation", null)]
    [InlineData(null, "click")]
    public void NoVariantHasARuntime(string? connectorType, string? key)
    {
        Assert.False(ConnectorOperationRule.HasRuntime(connectorType, key));
        Assert.False(ConnectorOperationRule.IsBrowser(connectorType, key));
    }
}
