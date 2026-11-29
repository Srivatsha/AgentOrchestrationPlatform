// File: BrowserCrashPolicy.cs
// Browser crash retry (owner decision 2026-11-26). When a browser is lost under a live session (BROWSER_SESSION_LOST as a platform fault) the Browser engine closes whatever is left
// and does nothing else; the agent step's own retry policy (MaxAttempts, BackoffSeconds) decides whether to run again, and each retry opens a fresh browser and signs in again.
// This file holds the two pure decisions the agent step makes inside its activity (no orchestration step changed):
//   * BrowserSubmitClassifier: did this attempt already "submit something"? A step that acted on a page with a state-changing operation may have changed the other system, so
//     running it again could do it twice.
//   * BrowserCrashPolicy: the author's opt-in (RetryAfterBrowserCrash) and the outcome of a crash: Transient (the node retry policy retries it) or Validation (never retried).
// Sign-in clicks count as submits. That is the deliberate safe default: the platform cannot tell a sign-in click from a "Pay" click, so the author opts in when the step is safe to repeat.

using System.Globalization;
using AgentPlatform.AgentRunner.Domain.Enums;

namespace AgentPlatform.AgentRunner.Application.Models;

/// <summary>Decides, from the browser operations an attempt tried, whether the step may already have submitted something.</summary>
public static class BrowserSubmitClassifier
{
    /// <summary>
    /// The browser operations that change state on a page beyond typing and navigation, so a step that tried one may already have submitted: click, send_hotkey (Enter submits a form),
    /// upload_file, handle_dialog (accepting a confirm), set_checked and select_item. Everything else is non-submitting: open_browser, navigate_to_url, go_back, go_forward,
    /// refresh_page, close_tab, get_page_url, wait_for_page_load, type_into and set_text (typing into a field), hover, scroll, get_text, get_attribute, extract_table,
    /// element_exists, wait_for_element and take_screenshot.
    /// </summary>
    public static readonly IReadOnlySet<string> SubmittingOperations = new HashSet<string>(StringComparer.Ordinal)
    {
        "click", "send_hotkey", "upload_file", "handle_dialog", "set_checked", "select_item",
    };

    /// <summary>
    /// The browser operations that are deliberately NOT state-changing: the 18 that have a runtime (open_browser, navigate_to_url, go_back, go_forward, refresh_page, close_tab, get_page_url,
    /// wait_for_page_load, type_into, set_text, hover, scroll, get_text, get_attribute, extract_table, element_exists, wait_for_element, take_screenshot) and the 10 that are still Planned and
    /// have no runtime (get_browser_data, window_operation, set_focus, drag_and_drop, find_elements, for_each_element, ocr_text, inject_javascript, set_browser_data, block_user_input).
    /// The Planned ones are classified now so that the day one gets a runtime it does not silently default to non-submitting: drag_and_drop, inject_javascript and set_browser_data are
    /// listed here only because they cannot run yet, and whoever gives them a runtime MUST move them to <see cref="SubmittingOperations"/> (a test requires every catalog operation to be in exactly one list).
    /// </summary>
    public static readonly IReadOnlySet<string> NonSubmittingOperations = new HashSet<string>(StringComparer.Ordinal)
    {
        "open_browser", "navigate_to_url", "go_back", "go_forward", "refresh_page", "close_tab", "get_page_url", "wait_for_page_load",
        "type_into", "set_text", "hover", "scroll",
        "get_text", "get_attribute", "extract_table", "element_exists", "wait_for_element", "take_screenshot",
        "get_browser_data", "window_operation", "set_focus", "drag_and_drop", "find_elements", "for_each_element", "ocr_text", "inject_javascript", "set_browser_data", "block_user_input",
    };

    /// <summary>Tells whether one operation key is state-changing.</summary>
    /// <param name="operationKey">The browser operation key (for example "click"), or null.</param>
    /// <returns>True for a member of <see cref="SubmittingOperations"/>.</returns>
    public static bool IsSubmitting(string? operationKey) => operationKey is not null && SubmittingOperations.Contains(operationKey);

    /// <summary>Tells whether any operation the attempt tried is state-changing.</summary>
    /// <param name="operationKeys">The operation key of every browser tool call the attempt ran or tried (refused calls, where nothing was done, must be left out by the caller).</param>
    /// <returns>True when at least one is submitting.</returns>
    /// <remarks>Steps: scan the keys and stop at the first member of <see cref="SubmittingOperations"/>; an empty list is false.</remarks>
    public static bool AttemptSubmits(IEnumerable<string?> operationKeys) => operationKeys.Any(IsSubmitting);
}

/// <summary>What the agent step does with a browser crash: its error category and plain message.</summary>
/// <param name="Category">Transient (the node retry policy retries) or Validation (never retried).</param>
/// <param name="Message">The plain step error shown on the Run page. Fixed text and two numbers: no URL, selector, page text or secret.</param>
public sealed record BrowserCrashDecision(NodeErrorCategory Category, string Message);

/// <summary>The opt-in and the decision for a browser crash.</summary>
public static class BrowserCrashPolicy
{
    /// <summary>The node property that lets the author allow a retry after a crash for a step that already submitted (true or false; absent means false).</summary>
    public const string RetryAfterBrowserCrashKey = "RetryAfterBrowserCrash";

    /// <summary>Reads the opt-in from a node's properties.</summary>
    /// <param name="properties">The node's property bag.</param>
    /// <returns>True only when the key is "true" (any case); false when absent or empty.</returns>
    /// <exception cref="InvalidOperationException">The value is neither true nor false: surfaced as a Validation failure, because a typo would otherwise silently mean "do not retry".</exception>
    /// <remarks>Steps: absent or blank is false; "true" or "false" (trimmed, any case) is that value; anything else throws naming the key and echoing the value (cut to 40 characters; it is an author-typed flag, never a secret).</remarks>
    public static bool ReadOptIn(IReadOnlyDictionary<string, string> properties)
    {
        if (!properties.TryGetValue(RetryAfterBrowserCrashKey, out var raw) || string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        if (bool.TryParse(raw.Trim(), out var value))
        {
            return value;
        }

        throw new InvalidOperationException($"Property '{RetryAfterBrowserCrashKey}' must be true or false, but was '{(raw.Length > 40 ? raw[..40] + "..." : raw)}'.");
    }

    /// <summary>The sentence added to the last-attempt message when the attempt had already submitted.</summary>
    public const string SubmittedWarning = " The step had already acted, so it may have submitted something already.";

    /// <summary>Decides the outcome of a browser crash.</summary>
    /// <param name="attempt">The failing attempt number (1 for the first); a value below 1 counts as 1.</param>
    /// <param name="maxAttempts">How many attempts the node's retry policy allows in total; a value below 1 counts as 1.</param>
    /// <param name="submitted">Whether the attempt already tried a state-changing operation (<see cref="BrowserSubmitClassifier"/>).</param>
    /// <param name="optedIn">The author's <see cref="RetryAfterBrowserCrashKey"/> choice.</param>
    /// <returns>The category and plain message.</returns>
    /// <remarks>
    /// Steps:
    /// 1. The last attempt (attempt at or above the maximum) ends the step Transient with "Browser crashed. No attempts left (M of M)."; nothing could retry it anyway. When the attempt had already
    ///    submitted, the same text is followed by <see cref="SubmittedWarning"/> so the person reading the Run page still sees that something may have been submitted.
    /// 2. A step that submitted and was not opted in ends Validation (never retried) with the plain "may have submitted already" message that says how to allow a retry.
    /// 3. Otherwise Transient with "Browser crashed, retrying (attempt N of M)." where N is the next attempt; the node retry policy runs it again with a fresh browser and a fresh sign-in.
    /// </remarks>
    public static BrowserCrashDecision Decide(int attempt, int maxAttempts, bool submitted, bool optedIn)
    {
        var current = Math.Max(1, attempt);
        var max = Math.Max(1, maxAttempts);
        if (current >= max)
        {
            var lastText = string.Create(CultureInfo.InvariantCulture, $"Browser crashed. No attempts left ({max} of {max}).");
            return new BrowserCrashDecision(NodeErrorCategory.Transient, submitted ? lastText + SubmittedWarning : lastText);
        }

        if (submitted && !optedIn)
        {
            return new BrowserCrashDecision(
                NodeErrorCategory.Validation,
                "The browser crashed after this step had already acted, so it was not retried: it may have submitted something already. To allow a retry, turn on Retry after browser crash on the step.");
        }

        return new BrowserCrashDecision(NodeErrorCategory.Transient, string.Create(CultureInfo.InvariantCulture, $"Browser crashed, retrying (attempt {current + 1} of {max})."));
    }
}
