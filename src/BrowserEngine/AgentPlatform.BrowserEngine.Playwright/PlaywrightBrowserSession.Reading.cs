// File: PlaywrightBrowserSession.Reading.cs
// The reading operations of PlaywrightBrowserSession (get text, get attribute, element exists, wait for element, extract table, take screenshot).
//   * Everything read from the page is untrusted data: this class returns it plainly and the runtime shaper marks the whole result untrusted (BE-C51).
//   * Text values are cut at 32,768 characters with a truncated flag (BE-C44).
//   * Read-back guard (BE-C33, started here and completed in part 2): the value or text of an input of type password is never returned; get_attribute naming value or
//     defaultValue on such an input is refused READ_BACK_REFUSED before any secure typing has happened.
//   * extract_table reads a table in the page with one constant script (header detection: a thead row, or a first row of th cells), keeps the requested columns, and can
//     follow a "next" control for several pages. It collects at most maxRows + 1 rows (the extra one only proves truncation) and stops at the page cap and the time budget.
//   * take_screenshot returns the image bytes (checked by magic number, capped at 16 MiB) for the runtime to store; it never stores anything itself.

using System.Diagnostics;
using System.Text.Json.Nodes;
using AgentPlatform.BrowserEngine.Application.Commands;
using AgentPlatform.BrowserEngine.Domain;
using Microsoft.Playwright;

namespace AgentPlatform.BrowserEngine.Playwright;

internal sealed partial class PlaywrightBrowserSession
{
    /// <summary>True for an input element of type password; a constant script.</summary>
    private const string IsPasswordScript = "el => el instanceof HTMLInputElement && el.type === 'password'";

    /// <summary>Reads the header row and body rows of a table (or the first table inside the target); a constant script, no argument.</summary>
    private const string ReadTableScript =
        "table => { const clean = s => (s ?? '').replace(/\\s+/g, ' ').trim().slice(0, 1000); " +
        "const t = table.tagName === 'TABLE' ? table : table.querySelector('table'); if (!t) return { ok: false }; " +
        "const rows = Array.from(t.rows); if (rows.length === 0) return { ok: true, headers: [], rows: [] }; " +
        "let headerRow = null; if (t.tHead && t.tHead.rows.length > 0) headerRow = t.tHead.rows[t.tHead.rows.length - 1]; " +
        "else if (rows[0].cells.length > 0 && Array.from(rows[0].cells).every(c => c.tagName === 'TH')) headerRow = rows[0]; " +
        "const headers = headerRow ? Array.from(headerRow.cells).map(c => clean(c.innerText)) : []; " +
        "const body = rows.filter(r => r !== headerRow && !(t.tHead && t.tHead.contains(r)) && !(t.tFoot && t.tFoot.contains(r))); " +
        "const isSecret = c => !!c.querySelector('input[type=password]'); " +
        "return { ok: true, headers, rows: body.map(r => Array.from(r.cells).map(c => isSecret(c) ? '' : clean(c.innerText))) }; }";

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
        if (await IsPasswordAsync(locator, command.TimeoutMs).ConfigureAwait(false))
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
            if (await IsPasswordAsync(locator, command.TimeoutMs).ConfigureAwait(false))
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

    /// <summary>Reads a table into rows, following the next control for more pages.</summary>
    /// <remarks>
    /// Steps:
    /// 1. Settle the page; read the table with the constant script, one page at a time.
    /// 2. Add rows (header detection, column filter) until maxRows + 1 are collected.
    /// 3. Follow the next control while it exists and is enabled, until the page cap, the time budget or no change in the first row.
    /// 4. Apply the page-URL check; return the records and whether more were available.
    /// </remarks>
    private async Task<BrowserCommandResult> ExtractTableAsync(ExtractTableCommand command, long refusalsBefore)
    {
        var page = await CurrentPageAsync().ConfigureAwait(false);
        await SettleAsync(page, command.Wait, command.TimeoutMs).ConfigureAwait(false);
        var watch = Stopwatch.StartNew();
        var records = new JsonArray();
        var wanted = command.MaxRows + 1;
        var moreAvailable = false;
        var pages = 0;
        var stoppedEarly = false;
        while (pages < command.MaxPages)
        {
            pages++;
            var table = Locate(page, command.Target);
            var read = await table.EvaluateAsync<System.Text.Json.JsonElement>(ReadTableScript, null, new LocatorEvaluateOptions { Timeout = command.TimeoutMs }).ConfigureAwait(false);
            if (!read.TryGetProperty("ok", out var ok) || !ok.GetBoolean())
            {
                return BrowserCommandResult.Fail(BrowserErrorCodes.ActionFailed);
            }

            var firstRowSignature = AddRows(read, command.Columns, records, wanted, command.Columns.Count);
            if (records.Count >= wanted)
            {
                moreAvailable = true;
                break;
            }

            if (command.NextButton is null)
            {
                break;
            }

            var next = Locate(page, command.NextButton).First;
            if (await next.CountAsync().ConfigureAwait(false) == 0 || !await next.IsEnabledAsync(new LocatorIsEnabledOptions { Timeout = 2000 }).ConfigureAwait(false))
            {
                break;
            }

            if (watch.ElapsedMilliseconds > command.TimeoutMs)
            {
                stoppedEarly = true;
                break;
            }

            await next.ClickAsync(new LocatorClickOptions { Timeout = command.TimeoutMs }).ConfigureAwait(false);
            if (!await WaitForTableChangeAsync(page, command, firstRowSignature).ConfigureAwait(false))
            {
                break;
            }

            if (pages >= command.MaxPages)
            {
                stoppedEarly = true;
            }
        }

        if (await GuardPageUrlAsync(page, refusalsBefore).ConfigureAwait(false) is { } code)
        {
            return BrowserCommandResult.Fail(code);
        }

        return BrowserCommandResult.Ok(new JsonObject { ["records"] = records, ["moreAvailable"] = moreAvailable || stoppedEarly, ["pages"] = pages });
    }

    /// <summary>Adds the rows of one table page to the collection; returns a signature of the first row (for change detection).</summary>
    /// <remarks>
    /// Steps:
    /// 1. Name the columns from the header cells (a fallback name for an empty one, a suffix for a duplicate).
    /// 2. Choose the kept columns by heading or 1-based position.
    /// 3. Append one object per row until the wanted count; return the first row's text as a change signature.
    /// </remarks>
    private static string AddRows(System.Text.Json.JsonElement read, IReadOnlyList<string> columns, JsonArray records, int wanted, int columnFilterCount)
    {
        var headers = read.GetProperty("headers").EnumerateArray().Select(h => h.GetString() ?? string.Empty).ToList();
        var rows = read.GetProperty("rows").EnumerateArray().ToList();
        var width = Math.Max(headers.Count, rows.Count == 0 ? 0 : rows.Max(r => r.GetArrayLength()));
        var names = new List<string>();
        for (var i = 0; i < width; i++)
        {
            var name = i < headers.Count && headers[i].Length > 0 ? headers[i] : "column" + (i + 1);
            var unique = name;
            var suffix = 2;
            while (names.Contains(unique, StringComparer.Ordinal))
            {
                unique = name + "_" + suffix++;
            }

            names.Add(unique);
        }

        var keep = new List<int>();
        if (columnFilterCount == 0)
        {
            keep.AddRange(Enumerable.Range(0, width));
        }
        else
        {
            foreach (var wantedColumn in columns)
            {
                var byName = names.FindIndex(n => n.Equals(wantedColumn, StringComparison.OrdinalIgnoreCase));
                if (byName >= 0)
                {
                    keep.Add(byName);
                }
                else if (int.TryParse(wantedColumn, out var position) && position >= 1 && position <= width)
                {
                    keep.Add(position - 1);
                }
            }
        }

        string signature = string.Empty;
        foreach (var row in rows)
        {
            var cells = row.EnumerateArray().Select(c => c.GetString() ?? string.Empty).ToList();
            if (signature.Length == 0)
            {
                signature = string.Join('|', cells);
            }

            if (records.Count >= wanted)
            {
                break;
            }

            var record = new JsonObject();
            foreach (var index in keep.Distinct())
            {
                record[names[index]] = index < cells.Count ? cells[index] : string.Empty;
            }

            records.Add(record);
        }

        return signature;
    }

    /// <summary>After a click on the next control, waits (up to 10 s) for the table's first row to change; false means the page did not change.</summary>
    private async Task<bool> WaitForTableChangeAsync(IPage page, ExtractTableCommand command, string previousSignature)
    {
        var deadline = DateTime.UtcNow.AddSeconds(Math.Min(10, command.TimeoutMs / 1000 + 1));
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                var read = await Locate(page, command.Target).EvaluateAsync<System.Text.Json.JsonElement>(ReadTableScript, null, new LocatorEvaluateOptions { Timeout = 2000 }).ConfigureAwait(false);
                if (read.TryGetProperty("rows", out var rows) && rows.GetArrayLength() > 0)
                {
                    var signature = string.Join('|', rows[0].EnumerateArray().Select(c => c.GetString() ?? string.Empty));
                    if (signature != previousSignature)
                    {
                        return true;
                    }
                }
            }
            catch (PlaywrightException)
            {
                // the table is being replaced; try again
            }

            await Task.Delay(100).ConfigureAwait(false);
        }

        return false;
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
        if (command.Target is null)
        {
            bytes = await page.ScreenshotAsync(new PageScreenshotOptions { FullPage = command.FullPage, Type = type, Timeout = command.TimeoutMs }).ConfigureAwait(false);
        }
        else
        {
            bytes = await Locate(page, command.Target).ScreenshotAsync(new LocatorScreenshotOptions { Type = type, Timeout = command.TimeoutMs }).ConfigureAwait(false);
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

    /// <summary>Tells whether the target is a password input (its value is never read back).</summary>
    private static async Task<bool> IsPasswordAsync(ILocator locator, int timeoutMs)
    {
        try
        {
            return await locator.EvaluateAsync<bool>(IsPasswordScript, null, new LocatorEvaluateOptions { Timeout = timeoutMs }).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            throw;
        }
        catch (PlaywrightException ex) when (ex.Message.Contains("strict mode violation", StringComparison.OrdinalIgnoreCase))
        {
            throw;
        }
    }
}
