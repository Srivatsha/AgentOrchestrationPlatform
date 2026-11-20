// File: PlaywrightBrowserSession.Elements.cs
// The element operations of PlaywrightBrowserSession (click, type into, set text, hover, set checked, select item, send hotkey, scroll) and the target resolution.
//   * Targets are resolved from the parsed grammar (BrowserTarget), never from a raw string: CSS, text, role and accessible name, or test id, inside zero to four iframes.
//     Locators are STRICT: a target that matches more than one element fails TARGET_NOT_UNIQUE.
//   * Every command ends with the load wait and page-URL check of BE-C12 (a click that navigates to a refused host is OUTBOUND_BLOCKED).
//   * A click can open a dialog, which blocks the page until handled; the click is raced against the dialog signal so the step returns and a later handle_dialog can
//     answer it.
//   * type_into types LITERAL text only (secure text is part 2): ClearField fills, otherwise the text is typed key by key after the existing value.

using System.Text.Json.Nodes;
using AgentPlatform.BrowserEngine.Application.Commands;
using AgentPlatform.BrowserEngine.Domain;
using Microsoft.Playwright;

namespace AgentPlatform.BrowserEngine.Playwright;

internal sealed partial class PlaywrightBrowserSession
{
    /// <summary>The script that scrolls an element; a constant, the amounts arrive as arguments.</summary>
    private const string ScrollElementScript = "(el, a) => { el.scrollBy(a.x, a.y); }";

    /// <summary>Builds the strict locator of a parsed target on a page.</summary>
    /// <param name="page">The page.</param>
    /// <param name="target">The parsed target.</param>
    /// <returns>The locator (frames entered outermost first).</returns>
    /// <remarks>
    /// Steps:
    /// 1. Enter each iframe of the chain, outermost first.
    /// 2. Build the locator for the target kind (CSS, text, role with name, test id) on the page or the innermost frame.
    /// </remarks>
    private static ILocator Locate(IPage page, BrowserTarget target)
    {
        IFrameLocator? frame = null;
        foreach (var css in target.FrameChain)
        {
            frame = frame is null ? page.FrameLocator(css) : frame.FrameLocator(css);
        }

        switch (target.Kind)
        {
            case TargetKind.Text:
                return frame is null ? page.GetByText(target.Value) : frame.GetByText(target.Value);
            case TargetKind.TestId:
                return frame is null ? page.GetByTestId(target.Value) : frame.GetByTestId(target.Value);
            case TargetKind.Role:
                _ = Enum.TryParse<AriaRole>(target.Value, true, out var role);
                return frame is null
                    ? page.GetByRole(role, target.RoleName is null ? null : new PageGetByRoleOptions { Name = target.RoleName })
                    : frame.GetByRole(role, target.RoleName is null ? null : new FrameLocatorGetByRoleOptions { Name = target.RoleName });
            default:
                return frame is null ? page.Locator(target.Value) : frame.Locator(target.Value);
        }
    }

    /// <summary>Clicks an element (single or double, button, modifiers).</summary>
    /// <remarks>
    /// Steps:
    /// 1. Resolve the strict locator and the button and modifiers.
    /// 2. Start a single or double click and race it against a dialog opening.
    /// 3. Otherwise settle the page and apply the page-URL check.
    /// </remarks>
    private async Task<BrowserCommandResult> ClickAsync(ClickCommand command, long refusalsBefore)
    {
        var page = await CurrentPageAsync().ConfigureAwait(false);
        var locator = Locate(page, command.Target);
        var modifiers = command.Modifiers.Select(m => Enum.Parse<KeyboardModifier>(m, true)).ToArray();
        var button = Enum.Parse<MouseButton>(command.Button, true);
        Task action = command.Double
            ? locator.DblClickAsync(new LocatorDblClickOptions { Button = button, Modifiers = modifiers, Timeout = command.TimeoutMs })
            : locator.ClickAsync(new LocatorClickOptions { Button = button, Modifiers = modifiers, Timeout = command.TimeoutMs });
        if (await RaceDialogAsync(action).ConfigureAwait(false))
        {
            return BrowserCommandResult.Ok(new JsonObject { ["succeeded"] = true, ["dialogOpened"] = true });
        }

        if (await AfterActionAsync(page, command.Wait, command.TimeoutMs, refusalsBefore).ConfigureAwait(false) is { } code)
        {
            return BrowserCommandResult.Fail(code);
        }

        return BrowserCommandResult.Ok(new JsonObject { ["succeeded"] = true, ["outcomeVerified"] = command.Wait == LoadWait.Complete });
    }

    /// <summary>Types literal text into an input.</summary>
    /// <remarks>
    /// Steps:
    /// 1. Click first when asked.
    /// 2. Fill the field when ClearField, else type the literal text key by key.
    /// 3. Settle the page and apply the page-URL check.
    /// </remarks>
    private async Task<BrowserCommandResult> TypeIntoAsync(TypeIntoCommand command, long refusalsBefore)
    {
        var page = await CurrentPageAsync().ConfigureAwait(false);
        var locator = Locate(page, command.Target);
        if (command.ClickBeforeTyping)
        {
            await locator.ClickAsync(new LocatorClickOptions { Timeout = command.TimeoutMs }).ConfigureAwait(false);
        }

        if (command.ClearField)
        {
            await locator.FillAsync(command.Text, new LocatorFillOptions { Timeout = command.TimeoutMs }).ConfigureAwait(false);
        }
        else
        {
            await locator.PressSequentiallyAsync(command.Text, new LocatorPressSequentiallyOptions { Timeout = command.TimeoutMs }).ConfigureAwait(false);
        }

        return await FinishActionAsync(page, command.Wait, command.TimeoutMs, refusalsBefore, new JsonObject { ["succeeded"] = true }).ConfigureAwait(false);
    }

    /// <summary>Sets an input's whole value.</summary>
    private async Task<BrowserCommandResult> SetTextAsync(SetTextCommand command, long refusalsBefore)
    {
        var page = await CurrentPageAsync().ConfigureAwait(false);
        await Locate(page, command.Target).FillAsync(command.Text, new LocatorFillOptions { Timeout = command.TimeoutMs }).ConfigureAwait(false);
        return await FinishActionAsync(page, command.Wait, command.TimeoutMs, refusalsBefore, new JsonObject { ["succeeded"] = true }).ConfigureAwait(false);
    }

    /// <summary>Hovers over an element and stays for the requested time.</summary>
    private async Task<BrowserCommandResult> HoverAsync(HoverCommand command, long refusalsBefore)
    {
        var page = await CurrentPageAsync().ConfigureAwait(false);
        await Locate(page, command.Target).HoverAsync(new LocatorHoverOptions { Timeout = command.TimeoutMs }).ConfigureAwait(false);
        if (command.DurationMs > 0)
        {
            await Task.Delay(command.DurationMs).ConfigureAwait(false);
        }

        return await FinishActionAsync(page, command.Wait, command.TimeoutMs, refusalsBefore, new JsonObject { ["succeeded"] = true }).ConfigureAwait(false);
    }

    /// <summary>Checks or unchecks a checkbox or radio and reports the final state.</summary>
    private async Task<BrowserCommandResult> SetCheckedAsync(SetCheckedCommand command, long refusalsBefore)
    {
        var page = await CurrentPageAsync().ConfigureAwait(false);
        var locator = Locate(page, command.Target);
        await locator.SetCheckedAsync(command.Checked, new LocatorSetCheckedOptions { Timeout = command.TimeoutMs }).ConfigureAwait(false);
        var state = await locator.IsCheckedAsync(new LocatorIsCheckedOptions { Timeout = command.TimeoutMs }).ConfigureAwait(false);
        return await FinishActionAsync(page, command.Wait, command.TimeoutMs, refusalsBefore, new JsonObject { ["succeeded"] = true, ["checked"] = state }).ConfigureAwait(false);
    }

    /// <summary>Selects an item of a select element by label or index.</summary>
    /// <remarks>
    /// Steps:
    /// 1. Select by label, else by index.
    /// 2. Return the selected values (cut to 500 characters each) after settling the page.
    /// </remarks>
    private async Task<BrowserCommandResult> SelectItemAsync(SelectItemCommand command, long refusalsBefore)
    {
        var page = await CurrentPageAsync().ConfigureAwait(false);
        var option = command.Item is not null ? new SelectOptionValue { Label = command.Item } : new SelectOptionValue { Index = command.Index };
        var selected = await Locate(page, command.Target).SelectOptionAsync(option, new LocatorSelectOptionOptions { Timeout = command.TimeoutMs }).ConfigureAwait(false);
        var array = new JsonArray();
        foreach (var value in selected)
        {
            array.Add(Truncate(value, 500));
        }

        return await FinishActionAsync(page, command.Wait, command.TimeoutMs, refusalsBefore, new JsonObject { ["succeeded"] = true, ["selected"] = array }).ConfigureAwait(false);
    }

    /// <summary>Sends a keyboard chord, focusing a target first when one is given.</summary>
    /// <remarks>
    /// Steps:
    /// 1. Focus the target when one is given.
    /// 2. Press the chord and race it against a dialog opening.
    /// 3. Settle the page and apply the page-URL check.
    /// </remarks>
    private async Task<BrowserCommandResult> SendHotkeyAsync(SendHotkeyCommand command, long refusalsBefore)
    {
        var page = await CurrentPageAsync().ConfigureAwait(false);
        if (command.Target is not null)
        {
            await Locate(page, command.Target).FocusAsync(new LocatorFocusOptions { Timeout = command.TimeoutMs }).ConfigureAwait(false);
        }

        var press = page.Keyboard.PressAsync(string.Join('+', command.Keys));
        if (await RaceDialogAsync(press).ConfigureAwait(false))
        {
            return BrowserCommandResult.Ok(new JsonObject { ["succeeded"] = true, ["dialogOpened"] = true });
        }

        return await FinishActionAsync(page, command.Wait, command.TimeoutMs, refusalsBefore, new JsonObject { ["succeeded"] = true }).ConfigureAwait(false);
    }

    /// <summary>Scrolls the page by wheel or an element by script.</summary>
    /// <remarks>
    /// Steps:
    /// 1. Turn the direction into a wheel delta.
    /// 2. Scroll the page by wheel, or an element with the constant scroll script.
    /// 3. Settle the page.
    /// </remarks>
    private async Task<BrowserCommandResult> ScrollAsync(ScrollCommand command, long refusalsBefore)
    {
        var page = await CurrentPageAsync().ConfigureAwait(false);
        var dx = command.Direction switch { "left" => -command.AmountPx, "right" => command.AmountPx, _ => 0 };
        var dy = command.Direction switch { "up" => -command.AmountPx, "down" => command.AmountPx, _ => 0 };
        if (command.Target is null)
        {
            await page.Mouse.WheelAsync(dx, dy).ConfigureAwait(false);
        }
        else
        {
            await Locate(page, command.Target).EvaluateAsync(ScrollElementScript, new { x = dx, y = dy }, new LocatorEvaluateOptions { Timeout = command.TimeoutMs }).ConfigureAwait(false);
        }

        return await FinishActionAsync(page, command.Wait, command.TimeoutMs, refusalsBefore, new JsonObject { ["succeeded"] = true }).ConfigureAwait(false);
    }

    /// <summary>Settles the page, applies the page-URL check and wraps the output.</summary>
    private async Task<BrowserCommandResult> FinishActionAsync(IPage page, LoadWait wait, int timeoutMs, long refusalsBefore, JsonObject output)
    {
        if (await AfterActionAsync(page, wait, timeoutMs, refusalsBefore).ConfigureAwait(false) is { } code)
        {
            return BrowserCommandResult.Fail(code);
        }

        return BrowserCommandResult.Ok(output);
    }

    /// <summary>Waits for an action, or for a dialog to open first (which blocks the page until handled).</summary>
    /// <returns>True when a dialog opened before the action finished; the action then finishes in the background and its outcome is ignored.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Make a fresh dialog signal unless a dialog is already held.
    /// 2. Wait for the action or the signal, whichever comes first.
    /// 3. If the signal won, let the action finish in the background and observe its failure.
    /// </remarks>
    private async Task<bool> RaceDialogAsync(Task action)
    {
        Task signal;
        lock (_lock)
        {
            if (_dialog is null)
            {
                _dialogSignal = NewSignal();
            }

            signal = _dialogSignal.Task;
        }

        var first = await Task.WhenAny(action, signal).ConfigureAwait(false);
        if (ReferenceEquals(first, action))
        {
            await action.ConfigureAwait(false);
            return false;
        }

        _ = action.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
        return true;
    }
}
