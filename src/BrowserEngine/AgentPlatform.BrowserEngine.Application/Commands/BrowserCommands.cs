// File: BrowserCommands.cs
// The commands a session executes, one record per operation (build-browser-engine; threat model 7.6). They are the ONLY shape in which an action reaches the
// engine: the argument binder turns validated tool arguments into one of these, so the Playwright adapter never sees raw model JSON, a raw selector string or a
// scheme it has not been told is acceptable. Every element command carries a parsed target, a time budget and a wait-for-page-load setting. Secure text and uploads
// are NOT commands in this release (part 2): the binder refuses them before a command exists.

using System.Text.Json.Nodes;

namespace AgentPlatform.BrowserEngine.Application.Commands;

/// <summary>How long to wait for the page after an action.</summary>
public enum LoadWait
{
    /// <summary>Do not wait.</summary>
    None = 0,

    /// <summary>Wait for DOMContentLoaded.</summary>
    Interactive = 1,

    /// <summary>Wait for the load event.</summary>
    Complete = 2,
}

/// <summary>A command for a session.</summary>
/// <param name="OperationKey">The catalog operation key this command implements.</param>
/// <param name="TimeoutMs">The time budget of the command in milliseconds.</param>
public abstract record BrowserCommand(string OperationKey, int TimeoutMs);

/// <summary>An element command: a target and a wait-for-page-load setting.</summary>
/// <param name="OperationKey">The operation key.</param>
/// <param name="Target">The parsed target.</param>
/// <param name="TimeoutMs">The time budget.</param>
/// <param name="Wait">Wait for the page after the action.</param>
public abstract record ElementCommand(string OperationKey, BrowserTarget Target, int TimeoutMs, LoadWait Wait) : BrowserCommand(OperationKey, TimeoutMs);

/// <summary>Opens the first page of a session or navigates to a URL that already passed the pre-check.</summary>
/// <param name="Url">The checked absolute URL.</param>
/// <param name="Wait">The load state to wait for.</param>
/// <param name="TimeoutMs">The time budget.</param>
/// <param name="Operation">open_browser or navigate_to_url.</param>
public sealed record NavigateCommand(string Url, LoadWait Wait, int TimeoutMs, string Operation = "navigate_to_url") : BrowserCommand(Operation, TimeoutMs);

/// <summary>Back, forward or refresh.</summary>
/// <param name="Operation">go_back, go_forward or refresh_page.</param>
/// <param name="Wait">The load state to wait for.</param>
/// <param name="TimeoutMs">The time budget.</param>
public sealed record HistoryCommand(string Operation, LoadWait Wait, int TimeoutMs) : BrowserCommand(Operation, TimeoutMs);

/// <summary>Closes a tab.</summary>
/// <param name="TabId">The tab id this session handed out, or null for the current tab.</param>
public sealed record CloseTabCommand(string? TabId) : BrowserCommand("close_tab", 10_000);

/// <summary>Reads the current URL and title.</summary>
public sealed record GetPageUrlCommand() : BrowserCommand("get_page_url", 10_000);

/// <summary>Accepts or dismisses the open dialog.</summary>
/// <param name="Accept">True to accept, false to dismiss.</param>
/// <param name="PromptText">Text for a prompt dialog, or null.</param>
/// <param name="TimeoutMs">How long to wait for a dialog to be open.</param>
public sealed record HandleDialogCommand(bool Accept, string? PromptText, int TimeoutMs) : BrowserCommand("handle_dialog", TimeoutMs);

/// <summary>Waits for the page to reach a load state.</summary>
/// <param name="Wait">Interactive or Complete.</param>
/// <param name="TimeoutMs">The time budget.</param>
public sealed record WaitForPageLoadCommand(LoadWait Wait, int TimeoutMs) : BrowserCommand("wait_for_page_load", TimeoutMs);

/// <summary>Clicks an element.</summary>
/// <param name="Target">The target.</param>
/// <param name="Double">True for a double click.</param>
/// <param name="Button">left, right or middle.</param>
/// <param name="Modifiers">Held keys: Alt, Control, Shift, Meta.</param>
/// <param name="TimeoutMs">The time budget.</param>
/// <param name="Wait">Wait for the page after the click.</param>
public sealed record ClickCommand(BrowserTarget Target, bool Double, string Button, IReadOnlyList<string> Modifiers, int TimeoutMs, LoadWait Wait) : ElementCommand("click", Target, TimeoutMs, Wait);

/// <summary>Types literal, non-secret text into an input.</summary>
/// <param name="Target">The target.</param>
/// <param name="Text">The text (never a secret: literal secrets are refused at save, part 2).</param>
/// <param name="ClearField">Empty the field first.</param>
/// <param name="ClickBeforeTyping">Click the field first.</param>
/// <param name="TimeoutMs">The time budget.</param>
/// <param name="Wait">Wait for the page after typing.</param>
public sealed record TypeIntoCommand(BrowserTarget Target, string Text, bool ClearField, bool ClickBeforeTyping, int TimeoutMs, LoadWait Wait) : ElementCommand("type_into", Target, TimeoutMs, Wait);

/// <summary>Sets an input's whole text.</summary>
/// <param name="Target">The target.</param>
/// <param name="Text">The text.</param>
/// <param name="TimeoutMs">The time budget.</param>
/// <param name="Wait">Wait for the page after.</param>
public sealed record SetTextCommand(BrowserTarget Target, string Text, int TimeoutMs, LoadWait Wait) : ElementCommand("set_text", Target, TimeoutMs, Wait);

/// <summary>Hovers over an element.</summary>
/// <param name="Target">The target.</param>
/// <param name="DurationMs">How long to stay, 0 to 10,000.</param>
/// <param name="TimeoutMs">The time budget.</param>
/// <param name="Wait">Wait for the page after.</param>
public sealed record HoverCommand(BrowserTarget Target, int DurationMs, int TimeoutMs, LoadWait Wait) : ElementCommand("hover", Target, TimeoutMs, Wait);

/// <summary>Checks or unchecks a checkbox or radio button.</summary>
/// <param name="Target">The target.</param>
/// <param name="Checked">The desired state.</param>
/// <param name="TimeoutMs">The time budget.</param>
/// <param name="Wait">Wait for the page after.</param>
public sealed record SetCheckedCommand(BrowserTarget Target, bool Checked, int TimeoutMs, LoadWait Wait) : ElementCommand("set_checked", Target, TimeoutMs, Wait);

/// <summary>Selects an item of a select element by label or index.</summary>
/// <param name="Target">The target.</param>
/// <param name="Item">The option label, or null.</param>
/// <param name="Index">The option index, or null.</param>
/// <param name="TimeoutMs">The time budget.</param>
/// <param name="Wait">Wait for the page after.</param>
public sealed record SelectItemCommand(BrowserTarget Target, string? Item, int? Index, int TimeoutMs, LoadWait Wait) : ElementCommand("select_item", Target, TimeoutMs, Wait);

/// <summary>Sends a keyboard shortcut, optionally after focusing a target.</summary>
/// <param name="Keys">The keys in order, joined as one chord (for example Control and s).</param>
/// <param name="Target">The element to focus first, or null for the page.</param>
/// <param name="TimeoutMs">The time budget.</param>
/// <param name="Wait">Wait for the page after.</param>
public sealed record SendHotkeyCommand(IReadOnlyList<string> Keys, BrowserTarget? Target, int TimeoutMs, LoadWait Wait) : BrowserCommand("send_hotkey", TimeoutMs);

/// <summary>Scrolls the page or an element.</summary>
/// <param name="Direction">up, down, left or right.</param>
/// <param name="AmountPx">Pixels to scroll.</param>
/// <param name="Target">The element to scroll, or null for the page.</param>
/// <param name="TimeoutMs">The time budget.</param>
/// <param name="Wait">Wait for the page after.</param>
public sealed record ScrollCommand(string Direction, int AmountPx, BrowserTarget? Target, int TimeoutMs, LoadWait Wait) : BrowserCommand("scroll", TimeoutMs);

/// <summary>Reads an element's text.</summary>
/// <param name="Target">The target.</param>
/// <param name="IgnoreHidden">Skip hidden text (inner text) instead of the whole text content.</param>
/// <param name="TimeoutMs">The time budget.</param>
/// <param name="Wait">Wait for the page first.</param>
public sealed record GetTextCommand(BrowserTarget Target, bool IgnoreHidden, int TimeoutMs, LoadWait Wait) : ElementCommand("get_text", Target, TimeoutMs, Wait);

/// <summary>Reads one attribute of an element.</summary>
/// <param name="Target">The target.</param>
/// <param name="Attribute">The attribute name.</param>
/// <param name="TimeoutMs">The time budget.</param>
/// <param name="Wait">Wait for the page first.</param>
public sealed record GetAttributeCommand(BrowserTarget Target, string Attribute, int TimeoutMs, LoadWait Wait) : ElementCommand("get_attribute", Target, TimeoutMs, Wait);

/// <summary>Tells whether an element exists now (waits up to the timeout for it to appear).</summary>
/// <param name="Target">The target.</param>
/// <param name="TimeoutMs">The time budget.</param>
/// <param name="Wait">Wait for the page first.</param>
public sealed record ElementExistsCommand(BrowserTarget Target, int TimeoutMs, LoadWait Wait) : ElementCommand("element_exists", Target, TimeoutMs, Wait);

/// <summary>Waits for an element to appear or disappear.</summary>
/// <param name="Target">The target.</param>
/// <param name="Appear">True to wait for it to appear, false to disappear.</param>
/// <param name="TimeoutMs">The time budget.</param>
/// <param name="Wait">Wait for the page first.</param>
public sealed record WaitForElementCommand(BrowserTarget Target, bool Appear, int TimeoutMs, LoadWait Wait) : ElementCommand("wait_for_element", Target, TimeoutMs, Wait);

/// <summary>Reads a table into rows.</summary>
/// <param name="Target">The table (or repeating container).</param>
/// <param name="Columns">Column headings to keep, or empty for all.</param>
/// <param name="MaxRows">The most rows wanted (the engine also caps at 1,000).</param>
/// <param name="NextButton">The target of the next-page control, or null for a single page.</param>
/// <param name="MaxPages">The most pages to follow.</param>
/// <param name="TimeoutMs">The time budget of the whole extraction.</param>
/// <param name="Wait">Wait for the page first.</param>
public sealed record ExtractTableCommand(BrowserTarget Target, IReadOnlyList<string> Columns, int MaxRows, BrowserTarget? NextButton, int MaxPages, int TimeoutMs, LoadWait Wait) : ElementCommand("extract_table", Target, TimeoutMs, Wait);

/// <summary>Takes a screenshot of the page or an element.</summary>
/// <param name="Target">The element, or null for the viewport.</param>
/// <param name="FullPage">Capture the full page.</param>
/// <param name="Jpeg">True for jpeg, false for png.</param>
/// <param name="TimeoutMs">The time budget.</param>
/// <param name="Wait">Wait for the page first.</param>
public sealed record TakeScreenshotCommand(BrowserTarget? Target, bool FullPage, bool Jpeg, int TimeoutMs, LoadWait Wait) : BrowserCommand("take_screenshot", TimeoutMs);

/// <summary>What a command produced.</summary>
/// <param name="ErrorCode">A stable code when the command failed, else null.</param>
/// <param name="Data">The output fields (without the untrusted marker; the shaper adds it), else null.</param>
/// <param name="Binary">Binary output (a screenshot image), else null.</param>
public sealed record BrowserCommandResult(string? ErrorCode, JsonObject? Data, byte[]? Binary = null)
{
    /// <summary>True when the command succeeded.</summary>
    public bool IsOk => ErrorCode is null;

    /// <summary>Builds a success.</summary>
    /// <param name="data">The output fields.</param>
    /// <param name="binary">Binary output, or null.</param>
    /// <returns>The result.</returns>
    public static BrowserCommandResult Ok(JsonObject data, byte[]? binary = null) => new(null, data, binary);

    /// <summary>Builds a failure.</summary>
    /// <param name="code">The stable code.</param>
    /// <returns>The result.</returns>
    public static BrowserCommandResult Fail(string code) => new(code, null);
}
