// File: PlaywrightBrowserSession.Commands.cs
// The dispatch and the session operations of PlaywrightBrowserSession (open and navigate, back, forward, refresh, close tab, get URL, handle dialog, wait for page
// load). Every navigation-type command ends with the page-URL check of BE-C12: a page that ended anywhere but about:blank or an outbound-allowed http(s) URL is closed and
// the step fails OUTBOUND_BLOCKED. A navigation that failed while the egress proxy or the route layer refused a request is also OUTBOUND_BLOCKED (the browser cannot tell
// a policy refusal from a network error). Outputs hold only fixed fields; page-derived values (URL, title, dialog message) are marked untrusted by the runtime shaper.

using System.Text.Json.Nodes;
using AgentPlatform.BrowserEngine.Application.Commands;
using AgentPlatform.BrowserEngine.Application.Policy;
using AgentPlatform.BrowserEngine.Domain;
using Microsoft.Playwright;

namespace AgentPlatform.BrowserEngine.Playwright;

internal sealed partial class PlaywrightBrowserSession
{
    /// <summary>Routes a command to its implementation.</summary>
    private async Task<BrowserCommandResult> DispatchAsync(BrowserCommand command, long refusalsBefore, CancellationToken ct)
    {
        switch (command)
        {
            case NavigateCommand navigate:
                return await NavigateAsync(navigate, refusalsBefore).ConfigureAwait(false);
            case HistoryCommand history:
                return await HistoryAsync(history, refusalsBefore).ConfigureAwait(false);
            case CloseTabCommand closeTab:
                return await CloseTabAsync(closeTab).ConfigureAwait(false);
            case GetPageUrlCommand:
                return await GetPageUrlAsync().ConfigureAwait(false);
            case HandleDialogCommand dialog:
                return await HandleDialogAsync(dialog, ct).ConfigureAwait(false);
            case WaitForPageLoadCommand wait:
                return await WaitForPageLoadAsync(wait).ConfigureAwait(false);
            case ClickCommand click:
                return await ClickAsync(click, refusalsBefore).ConfigureAwait(false);
            case SecureTypeCommand secureType:
                return await SecureTypeAsync(secureType, refusalsBefore, ct).ConfigureAwait(false);
            case UploadFilesCommand upload:
                return await UploadAsync(upload, refusalsBefore, ct).ConfigureAwait(false);
            case TypeIntoCommand typeInto:
                return await TypeIntoAsync(typeInto, refusalsBefore).ConfigureAwait(false);
            case SetTextCommand setText:
                return await SetTextAsync(setText, refusalsBefore).ConfigureAwait(false);
            case HoverCommand hover:
                return await HoverAsync(hover, refusalsBefore).ConfigureAwait(false);
            case SetCheckedCommand setChecked:
                return await SetCheckedAsync(setChecked, refusalsBefore).ConfigureAwait(false);
            case SelectItemCommand select:
                return await SelectItemAsync(select, refusalsBefore).ConfigureAwait(false);
            case SendHotkeyCommand hotkey:
                return await SendHotkeyAsync(hotkey, refusalsBefore).ConfigureAwait(false);
            case ScrollCommand scroll:
                return await ScrollAsync(scroll, refusalsBefore).ConfigureAwait(false);
            case GetTextCommand getText:
                return await GetTextAsync(getText).ConfigureAwait(false);
            case GetAttributeCommand getAttribute:
                return await GetAttributeAsync(getAttribute).ConfigureAwait(false);
            case ElementExistsCommand exists:
                return await ElementExistsAsync(exists).ConfigureAwait(false);
            case WaitForElementCommand waitFor:
                return await WaitForElementAsync(waitFor).ConfigureAwait(false);
            case ExtractTableCommand table:
                return await ExtractTableAsync(table, refusalsBefore, ct).ConfigureAwait(false);
            case TakeScreenshotCommand screenshot:
                return await TakeScreenshotAsync(screenshot).ConfigureAwait(false);
            default:
                return BrowserCommandResult.Fail(BrowserErrorCodes.OperationNotAvailable);
        }
    }

    /// <summary>Goes to a URL that already passed the policy pre-check.</summary>
    /// <remarks>
    /// Steps:
    /// 1. Go to the pre-checked URL and wait for the requested load state.
    /// 2. Apply the page-URL check; a page that ended anywhere unacceptable is closed and the step fails.
    /// 3. Return the final URL and title (untrusted data, marked by the runtime); for the start-page probe (operation probe_start_page) return the final URL and the main document's HTTP status instead, with no title.
    /// </remarks>
    private async Task<BrowserCommandResult> NavigateAsync(NavigateCommand command, long refusalsBefore)
    {
        var page = await CurrentPageAsync().ConfigureAwait(false);
        var response = await page.GotoAsync(command.Url, new PageGotoOptions { WaitUntil = ToWaitUntil(command.Wait), Timeout = command.TimeoutMs }).ConfigureAwait(false);
        if (await GuardPageUrlAsync(page, refusalsBefore).ConfigureAwait(false) is { } code)
        {
            return BrowserCommandResult.Fail(code);
        }

        if (string.Equals(command.Operation, "probe_start_page", StringComparison.Ordinal))
        {
            // The start-page probe of the connection wizard (build-browser-connection-wizard A2): only the main document's status and the final URL (the probe keeps the origin, never a title, path or query).
            return BrowserCommandResult.Ok(new JsonObject { ["succeeded"] = true, ["finalUrl"] = page.Url, ["status"] = response?.Status });
        }

        return BrowserCommandResult.Ok(new JsonObject { ["succeeded"] = true, ["finalUrl"] = page.Url, ["title"] = await SafeTitleAsync(page).ConfigureAwait(false) });
    }

    /// <summary>Back, forward or refresh.</summary>
    /// <remarks>
    /// Steps:
    /// 1. Run back, forward or reload with the requested load state.
    /// 2. Apply the page-URL check and return the final URL.
    /// </remarks>
    private async Task<BrowserCommandResult> HistoryAsync(HistoryCommand command, long refusalsBefore)
    {
        var page = await CurrentPageAsync().ConfigureAwait(false);
        switch (command.Operation)
        {
            case "go_back":
                await page.GoBackAsync(new PageGoBackOptions { WaitUntil = ToWaitUntil(command.Wait), Timeout = command.TimeoutMs }).ConfigureAwait(false);
                break;
            case "go_forward":
                await page.GoForwardAsync(new PageGoForwardOptions { WaitUntil = ToWaitUntil(command.Wait), Timeout = command.TimeoutMs }).ConfigureAwait(false);
                break;
            default:
                await page.ReloadAsync(new PageReloadOptions { WaitUntil = ToWaitUntil(command.Wait), Timeout = command.TimeoutMs }).ConfigureAwait(false);
                break;
        }

        if (await GuardPageUrlAsync(page, refusalsBefore).ConfigureAwait(false) is { } code)
        {
            return BrowserCommandResult.Fail(code);
        }

        return BrowserCommandResult.Ok(new JsonObject { ["succeeded"] = true, ["finalUrl"] = page.Url });
    }

    /// <summary>Closes a tab; closing the last tab leaves a blank one so the session stays usable.</summary>
    /// <remarks>
    /// Steps:
    /// 1. Find the tab by the id this session handed out, or take the current one.
    /// 2. Close it, then make sure a page remains (a blank one when it was the last).
    /// </remarks>
    private async Task<BrowserCommandResult> CloseTabAsync(CloseTabCommand command)
    {
        IPage? target;
        lock (_lock)
        {
            target = command.TabId is null ? _current : _tabIds.FirstOrDefault(p => p.Value == command.TabId).Key;
        }

        if (target is null)
        {
            return BrowserCommandResult.Fail(BrowserErrorCodes.ElementNotFound);
        }

        await target.CloseAsync().ConfigureAwait(false);
        _ = await CurrentPageAsync().ConfigureAwait(false);
        return BrowserCommandResult.Ok(new JsonObject { ["succeeded"] = true, ["tabs"] = PageCount });
    }

    /// <summary>Reads the current URL and title.</summary>
    private async Task<BrowserCommandResult> GetPageUrlAsync()
    {
        var page = await CurrentPageAsync().ConfigureAwait(false);
        return BrowserCommandResult.Ok(new JsonObject { ["url"] = page.Url, ["title"] = await SafeTitleAsync(page).ConfigureAwait(false) });
    }

    /// <summary>Accepts or dismisses the open dialog, waiting for one to open until the time budget ends.</summary>
    /// <remarks>
    /// Steps:
    /// 1. Wait, within the time budget, for a held dialog that nobody has claimed.
    /// 2. No dialog in time: DIALOG_NOT_FOUND.
    /// 3. Read its kind and message, release the slot, then accept (with the prompt text) or dismiss it.
    /// </remarks>
    private async Task<BrowserCommandResult> HandleDialogAsync(HandleDialogCommand command, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(command.TimeoutMs);
        PendingDialog? pending;
        while (true)
        {
            lock (_lock)
            {
                pending = _dialog;
            }

            if (pending is not null && pending.TryTake())
            {
                break;
            }

            if (DateTime.UtcNow >= deadline)
            {
                return BrowserCommandResult.Fail(BrowserErrorCodes.DialogNotFound);
            }

            await Task.WhenAny(_dialogSignal.Task, Task.Delay(50, ct)).ConfigureAwait(false);
            if (_dialogSignal.Task.IsCompleted)
            {
                _dialogSignal = NewSignal();
            }
        }

        var kind = pending.Dialog.Type;
        var message = Truncate(pending.Dialog.Message, 2000);
        lock (_lock)
        {
            if (ReferenceEquals(_dialog, pending))
            {
                _dialog = null;
            }
        }

        if (command.Accept)
        {
            await pending.Dialog.AcceptAsync(command.PromptText).ConfigureAwait(false);
        }
        else
        {
            await pending.Dialog.DismissAsync().ConfigureAwait(false);
        }

        return BrowserCommandResult.Ok(new JsonObject { ["succeeded"] = true, ["dialogKind"] = kind, ["message"] = message });
    }

    /// <summary>Waits for a load state; a timeout is reported as not reached, not as an error.</summary>
    private async Task<BrowserCommandResult> WaitForPageLoadAsync(WaitForPageLoadCommand command)
    {
        var page = await CurrentPageAsync().ConfigureAwait(false);
        try
        {
            await page.WaitForLoadStateAsync(command.Wait == LoadWait.Interactive ? LoadState.DOMContentLoaded : LoadState.Load, new PageWaitForLoadStateOptions { Timeout = command.TimeoutMs }).ConfigureAwait(false);
            return BrowserCommandResult.Ok(new JsonObject { ["reached"] = true });
        }
        catch (TimeoutException)
        {
            return BrowserCommandResult.Ok(new JsonObject { ["reached"] = false });
        }
    }

    /// <summary>Applies the page-URL check after a navigation-type command (BE-C12).</summary>
    /// <returns>A failure code, or null when the page is acceptable.</returns>
    private async Task<string?> GuardPageUrlAsync(IPage page, long refusalsBefore)
    {
        var url = page.Url;
        if (url.StartsWith("chrome-error:", StringComparison.Ordinal))
        {
            return _observer.RefusedTotal > refusalsBefore ? BrowserErrorCodes.OutboundBlocked : BrowserErrorCodes.NavigationFailed;
        }

        if (BrowserNavigationRules.IsAcceptablePageUrl(url, _request.Policy))
        {
            return null;
        }

        _observer.RecordRefusal(HostOf(url), "PAGE_URL");
        await CloseQuietlyAsync(page).ConfigureAwait(false);
        _ = await CurrentPageAsync().ConfigureAwait(false);
        return BrowserErrorCodes.OutboundBlocked;
    }

    /// <summary>Waits for the page to settle after an action, per the command's setting.</summary>
    private static async Task SettleAsync(IPage page, LoadWait wait, int timeoutMs)
    {
        if (wait == LoadWait.None)
        {
            return;
        }

        await page.WaitForLoadStateAsync(wait == LoadWait.Interactive ? LoadState.DOMContentLoaded : LoadState.Load, new PageWaitForLoadStateOptions { Timeout = timeoutMs }).ConfigureAwait(false);
    }

    /// <summary>Settles the page and applies the page-URL check; shared by every element command that can navigate.</summary>
    private async Task<string?> AfterActionAsync(IPage page, LoadWait wait, int timeoutMs, long refusalsBefore)
    {
        await SettleAsync(page, wait, timeoutMs).ConfigureAwait(false);
        return await GuardPageUrlAsync(page, refusalsBefore).ConfigureAwait(false);
    }

    /// <summary>Maps the wait setting to Playwright's wait-until for a navigation; a navigation always waits for at least the commit.</summary>
    private static WaitUntilState ToWaitUntil(LoadWait wait) => wait switch
    {
        LoadWait.None => WaitUntilState.Commit,
        LoadWait.Interactive => WaitUntilState.DOMContentLoaded,
        _ => WaitUntilState.Load,
    };

    /// <summary>Reads the page title; empty when it cannot be read.</summary>
    private static async Task<string> SafeTitleAsync(IPage page)
    {
        try
        {
            return Truncate(await page.TitleAsync().ConfigureAwait(false), 500);
        }
        catch (PlaywrightException)
        {
            return string.Empty;
        }
    }

    /// <summary>Cuts a text to a maximum length.</summary>
    private static string Truncate(string? text, int max) => text is null ? string.Empty : text.Length <= max ? text : text[..max];

    /// <summary>After a timeout, tells whether the command's target matches nothing (so the code is ELEMENT_NOT_FOUND, not ACTION_TIMEOUT).</summary>
    private async Task<bool?> IsTargetMissingAsync(BrowserCommand command)
    {
        if (command is not ElementCommand element)
        {
            return null;
        }

        try
        {
            var page = await CurrentPageAsync().ConfigureAwait(false);
            return await Locate(page, element.Target).CountAsync().WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false) == 0; // bounded: a hung or dead renderer never answers
        }
        catch (Exception)
        {
            return null;
        }
    }
}
