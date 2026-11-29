// File: PlaywrightBrowserSession.Reading.cs
// The reading operations of PlaywrightBrowserSession (get text, get attribute, element exists, wait for element, extract table, take screenshot).
//   * Everything read from the page is untrusted data: this class returns it plainly and the runtime shaper marks the whole result untrusted (BE-C51).
//   * Text values are cut at 32,768 characters with a truncated flag (BE-C44).
//   * Read-back guard (BE-C33, started here and completed in part 2): the value or text of an input of type password is never returned; get_attribute naming value or
//     defaultValue on such an input is refused READ_BACK_REFUSED before any secure typing has happened.
//   * extract_table lives in PlaywrightBrowserSession.Grids.cs (tables, ARIA and div grids, merged cells, virtualized grids, open shadow DOM).
//   * take_screenshot returns the image bytes (checked by magic number, capped at 16 MiB) for the runtime to store; it never stores anything itself.

using System.Diagnostics;
using System.Text.Json.Nodes;
using AgentPlatform.BrowserEngine.Application.Commands;
using AgentPlatform.BrowserEngine.Domain;
using Microsoft.Playwright;

namespace AgentPlatform.BrowserEngine.Playwright;

internal sealed partial class PlaywrightBrowserSession
{
    /// <summary>Reads an element's text (inner text when hidden text is ignored, else text content).</summary>
    /// <remarks>
    /// Steps:
    /// 1. Settle the page; refuse a password input (READ_BACK_REFUSED).
    /// 2. Read inner text or text content; cut at 32,768 characters with a truncated flag.
    /// </remarks>
    private async Task<BrowserCommandResult> GetTextAsync(GetTextCommand command)
    {
        var page = await CurrentPageAsync().ConfigureAwait(false);
        await SettleAsync(page, command.Wait, command.TimeoutMs).ConfigureAwait(false);
        var locator = Locate(page, command.Target);
        if (await IsSecureTargetAsync(locator, command.TimeoutMs).ConfigureAwait(false))
        {
            return BrowserCommandResult.Fail(BrowserErrorCodes.ReadBackRefused);
        }

        var text = command.IgnoreHidden
            ? await locator.InnerTextAsync(new LocatorInnerTextOptions { Timeout = command.TimeoutMs }).ConfigureAwait(false)
            : await locator.TextContentAsync(new LocatorTextContentOptions { Timeout = command.TimeoutMs }).ConfigureAwait(false);
        text ??= string.Empty;
        var truncated = text.Length > BrowserLimits.MaxTextCharacters;
        return BrowserCommandResult.Ok(new JsonObject { ["text"] = truncated ? text[..BrowserLimits.MaxTextCharacters] : text, ["truncated"] = truncated });
    }

    /// <summary>Reads one attribute; the value of a password input is refused.</summary>
    /// <remarks>
    /// Steps:
    /// 1. Settle the page.
    /// 2. Refuse value and defaultValue of a password input (READ_BACK_REFUSED).
    /// 3. Read the attribute; cut at 32,768 characters with a truncated flag.
    /// </remarks>
    private async Task<BrowserCommandResult> GetAttributeAsync(GetAttributeCommand command)
    {
        var page = await CurrentPageAsync().ConfigureAwait(false);
        await SettleAsync(page, command.Wait, command.TimeoutMs).ConfigureAwait(false);
        var locator = Locate(page, command.Target);
        if (command.Attribute.Equals("value", StringComparison.OrdinalIgnoreCase) || command.Attribute.Equals("defaultValue", StringComparison.OrdinalIgnoreCase))
        {
            if (await IsSecureTargetAsync(locator, command.TimeoutMs).ConfigureAwait(false))
            {
                return BrowserCommandResult.Fail(BrowserErrorCodes.ReadBackRefused);
            }
        }

        var value = await locator.GetAttributeAsync(command.Attribute, new LocatorGetAttributeOptions { Timeout = command.TimeoutMs }).ConfigureAwait(false);
        var truncated = value is not null && value.Length > BrowserLimits.MaxTextCharacters;
        return BrowserCommandResult.Ok(new JsonObject { ["value"] = value is null ? null : truncated ? value[..BrowserLimits.MaxTextCharacters] : value, ["truncated"] = truncated });
    }

    /// <summary>Tells whether an element exists now (after the page settles); it does not wait for it to appear.</summary>
    private async Task<BrowserCommandResult> ElementExistsAsync(ElementExistsCommand command)
    {
        var page = await CurrentPageAsync().ConfigureAwait(false);
        await SettleAsync(page, command.Wait, command.TimeoutMs).ConfigureAwait(false);
        var count = await Locate(page, command.Target).CountAsync().ConfigureAwait(false);
        return BrowserCommandResult.Ok(new JsonObject { ["exists"] = count > 0 });
    }

    /// <summary>Waits for an element to appear (visible) or disappear (hidden or gone); a timeout is reported as not reached.</summary>
    private async Task<BrowserCommandResult> WaitForElementAsync(WaitForElementCommand command)
    {
        var page = await CurrentPageAsync().ConfigureAwait(false);
        await SettleAsync(page, command.Wait, command.TimeoutMs).ConfigureAwait(false);
        try
        {
            await Locate(page, command.Target).First.WaitForAsync(new LocatorWaitForOptions
            {
                State = command.Appear ? WaitForSelectorState.Visible : WaitForSelectorState.Hidden,
                Timeout = command.TimeoutMs,
            }).ConfigureAwait(false);
            return BrowserCommandResult.Ok(new JsonObject { ["reached"] = true });
        }
        catch (TimeoutException)
        {
            return BrowserCommandResult.Ok(new JsonObject { ["reached"] = false });
        }
    }

    /// <summary>Takes a screenshot of the page or an element and checks the image header.</summary>
    /// <remarks>
    /// Steps:
    /// 1. Settle the page; capture the page or the target element as png or jpeg.
    /// 2. Check the size cap and the file signature; return the bytes for the runtime to store.
    /// </remarks>
    private async Task<BrowserCommandResult> TakeScreenshotAsync(TakeScreenshotCommand command)
    {
        var page = await CurrentPageAsync().ConfigureAwait(false);
        await SettleAsync(page, command.Wait, command.TimeoutMs).ConfigureAwait(false);
        var type = command.Jpeg ? ScreenshotType.Jpeg : ScreenshotType.Png;
        byte[] bytes;
        List<ILocator> masks;
        try
        {
            masks = await BuildMasksAsync(page).ConfigureAwait(false); // BE-C31: always masked; when the mask cannot be built there is no screenshot
        }
        catch (PlaywrightException)
        {
            return BrowserCommandResult.Fail(BrowserErrorCodes.ScreenshotFailed);
        }

        if (command.Target is null)
        {
            bytes = await page.ScreenshotAsync(new PageScreenshotOptions { FullPage = command.FullPage, Type = type, Timeout = command.TimeoutMs, Mask = masks }).ConfigureAwait(false);
        }
        else
        {
            var locator = Locate(page, command.Target);
            if (await IsSecureTargetAsync(locator, command.TimeoutMs).ConfigureAwait(false))
            {
                return BrowserCommandResult.Fail(BrowserErrorCodes.ReadBackRefused); // BE-C31: a screenshot of a secure element itself is refused
            }

            bytes = await locator.ScreenshotAsync(new LocatorScreenshotOptions { Type = type, Timeout = command.TimeoutMs, Mask = masks }).ConfigureAwait(false);
        }

        if (bytes.Length == 0 || bytes.Length > BrowserLimits.MaxScreenshotBytes || !HasImageMagic(bytes, command.Jpeg))
        {
            return BrowserCommandResult.Fail(BrowserErrorCodes.ScreenshotFailed);
        }

        return BrowserCommandResult.Ok(new JsonObject { ["format"] = command.Jpeg ? "jpeg" : "png", ["bytes"] = bytes.Length }, bytes);
    }

    /// <summary>Checks the file signature of a screenshot (PNG 89 50 4E 47, JPEG FF D8 FF).</summary>
    private static bool HasImageMagic(byte[] bytes, bool jpeg) =>
        jpeg
            ? bytes.Length > 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF
            : bytes.Length > 8 && bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47;
}
