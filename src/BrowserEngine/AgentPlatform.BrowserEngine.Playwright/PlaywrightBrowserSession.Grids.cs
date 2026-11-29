// File: PlaywrightBrowserSession.Grids.cs
// extract_table of PlaywrightBrowserSession: reads HTML tables, ARIA and div grids (ag-Grid and Kendo markup included), merged cells, virtualized grids and open shadow DOM.
//   * One constant script (GridScripts) reads a snapshot of the rows now in the DOM; another scrolls the grid's viewport. Neither carries page text or caller text; both take numbers only.
//   * A virtualized grid is read by scrolling its viewport step by step and collecting the new rows of every snapshot (GridRowSet de-duplicates by row key, else by overlap).
//   * Nothing is silent: when the row cap, the cell cap, the time budget, the scroll step cap or the page cap stops the read, the result says moreAvailable, truncated and a fixed truncatedReason.
//   * Values are untrusted page data: they only travel inside "records". A grid that cannot be read (closed shadow root, canvas, nothing grid-like) answers the plain ACTION_FAILED code with no page text.

using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using AgentPlatform.BrowserEngine.Application.Commands;
using AgentPlatform.BrowserEngine.Domain;
using Microsoft.Playwright;

namespace AgentPlatform.BrowserEngine.Playwright;

internal sealed partial class PlaywrightBrowserSession
{
    /// <summary>The wait after each scroll step for the grid to redraw, in milliseconds.</summary>
    private const int GridSettleMilliseconds = 80;

    /// <summary>Scroll steps without a new row after which a virtualized read stops (the grid has nothing more to give).</summary>
    private const int GridStaleSteps = 3;

    /// <summary>One snapshot answered by the snapshot script.</summary>
    private sealed record GridSnapshot(bool Ok, bool IsGrid, bool Shadow, List<string> Headers, List<GridRow> Rows, string Stop);

    /// <summary>One table page or grid as collected (headers, rows once each, counts and why it stopped).</summary>
    private sealed record GridPage(string Source, List<string> Headers, IReadOnlyList<GridRow> Rows, int Cells, string? Capped);

    /// <summary>Reads a table or grid into rows, following the next control for more pages.</summary>
    /// <remarks>
    /// Steps:
    /// 1. Settle the page; read one table page or grid at a time (scrolling a virtualized grid) within the row, cell, time and scroll caps.
    /// 2. Add records (header names, column filter) until maxRows + 1 are collected (the extra one only proves truncation).
    /// 3. Follow the next control while it exists and is enabled, until the page cap, the cell cap, the time budget or no change in the first row.
    /// 4. Apply the page-URL check; return records, moreAvailable, pages, source, truncated and (when truncated) truncatedReason.
    /// </remarks>
    private async Task<BrowserCommandResult> ExtractTableAsync(ExtractTableCommand command, long refusalsBefore)
    {
        var page = await CurrentPageAsync().ConfigureAwait(false);
        await SettleAsync(page, command.Wait, command.TimeoutMs).ConfigureAwait(false);
        var watch = Stopwatch.StartNew();
        var records = new JsonArray();
        var wanted = command.MaxRows + 1;
        var cellsRead = 0;
        var pages = 0;
        var source = GridSources.Table;
        string? reason = null;
        while (pages < command.MaxPages)
        {
            pages++;
            var read = await ReadGridPageAsync(page, command, wanted - records.Count, BrowserLimits.MaxCellsPerCall - cellsRead, watch).ConfigureAwait(false);
            if (read is null)
            {
                return BrowserCommandResult.Fail(BrowserErrorCodes.ActionFailed);
            }

            source = GridSources.Stronger(source, read.Source);
            cellsRead += read.Cells;
            AddRecords(read, command.Columns, records, wanted);
            var signature = read.Rows.Count > 0 ? string.Join('|', read.Rows[0].Cells) : string.Empty;
            if (records.Count >= wanted)
            {
                reason = GridTruncation.Rows;
                break;
            }

            if (read.Capped is not null)
            {
                reason = read.Capped;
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

            if (cellsRead >= BrowserLimits.MaxCellsPerCall)
            {
                reason = GridTruncation.Cells;
                break;
            }

            if (watch.ElapsedMilliseconds > command.TimeoutMs)
            {
                reason = GridTruncation.Time;
                break;
            }

            await next.ClickAsync(new LocatorClickOptions { Timeout = command.TimeoutMs }).ConfigureAwait(false);
            if (!await WaitForTableChangeAsync(page, command, signature).ConfigureAwait(false))
            {
                break;
            }

            if (pages >= command.MaxPages)
            {
                reason = GridTruncation.Pages;
            }
        }

        if (await GuardPageUrlAsync(page, refusalsBefore).ConfigureAwait(false) is { } code)
        {
            return BrowserCommandResult.Fail(code);
        }

        var data = new JsonObject
        {
            ["records"] = records,
            ["moreAvailable"] = reason is not null,
            ["pages"] = pages,
            ["source"] = source,
            ["truncated"] = reason is not null,
        };
        if (reason is not null)
        {
            data["truncatedReason"] = reason;
        }

        return BrowserCommandResult.Ok(data);
    }

    /// <summary>Reads one table page or grid, scrolling a virtualized grid to collect every row.</summary>
    /// <param name="page">The page.</param>
    /// <param name="command">The command.</param>
    /// <param name="rowLimit">The most rows to collect from this page (the sentinel count minus the records already held).</param>
    /// <param name="cellLimit">The most cells to read (the per-call cap minus the cells already read).</param>
    /// <param name="watch">The command's clock (its budget is the command timeout).</param>
    /// <returns>The collected page, or null when the target cannot be read as a table or grid.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Scroll the viewport to the top (a real table has none) and read the first snapshot.
    /// 2. When the target is a grid with a scrollable viewport and no cap has stopped the read: scroll one step, read a snapshot, add the new rows.
    /// 3. Stop at the end of the scroll, after three steps without a new row, or at a cap: rows, cells, time (the command budget) or scrolls (the step cap).
    /// 4. The source is virtual-grid when a scroll step revealed new rows, else shadow, aria-grid or table.
    /// </remarks>
    private static async Task<GridPage?> ReadGridPageAsync(IPage page, ExtractTableCommand command, int rowLimit, int cellLimit, Stopwatch watch)
    {
        var target = Locate(page, command.Target);
        var top = await ScrollGridAsync(target, 0, command.TimeoutMs).ConfigureAwait(false);
        var first = await SnapshotAsync(target, rowLimit, cellLimit, command.TimeoutMs).ConfigureAwait(false);
        if (first is null)
        {
            return null;
        }

        var set = new GridRowSet(rowLimit, cellLimit);
        set.Add(first.Rows);
        var capped = set.Capped ?? (first.Stop.Length > 0 ? first.Stop : null);
        var scrolledNew = false;
        if (capped is null && first.IsGrid && top.Has)
        {
            var steps = 0;
            var stale = 0;
            while (true)
            {
                if (watch.ElapsedMilliseconds > command.TimeoutMs)
                {
                    capped = GridTruncation.Time;
                    break;
                }

                if (steps >= BrowserLimits.MaxGridScrollSteps)
                {
                    capped = GridTruncation.Scrolls;
                    break;
                }

                var step = await ScrollGridAsync(target, 1, command.TimeoutMs).ConfigureAwait(false);
                steps++;
                if (!step.Moved)
                {
                    break;
                }

                var snapshot = await SnapshotAsync(target, rowLimit, cellLimit, command.TimeoutMs).ConfigureAwait(false);
                if (snapshot is null)
                {
                    break;
                }

                var added = set.Add(snapshot.Rows);
                scrolledNew |= added > 0;
                capped = set.Capped ?? (snapshot.Stop.Length > 0 && added == 0 ? snapshot.Stop : null);
                if (capped is not null)
                {
                    break;
                }

                stale = added == 0 ? stale + 1 : 0;
                if (stale >= GridStaleSteps || (step.AtEnd && added == 0))
                {
                    break;
                }
            }
        }

        var source = scrolledNew ? GridSources.VirtualGrid : first.Shadow ? GridSources.Shadow : first.IsGrid ? GridSources.AriaGrid : GridSources.Table;
        return new GridPage(source, first.Headers, set.Ordered(), set.Cells, capped);
    }

    /// <summary>Runs the snapshot script on the target and parses the answer.</summary>
    /// <param name="target">The target locator.</param>
    /// <param name="rowLimit">The row limit passed to the script.</param>
    /// <param name="cellLimit">The cell limit passed to the script.</param>
    /// <param name="timeoutMs">The evaluation timeout.</param>
    /// <returns>The snapshot, or null when the script found no readable table or grid.</returns>
    private static async Task<GridSnapshot?> SnapshotAsync(ILocator target, int rowLimit, int cellLimit, int timeoutMs)
    {
        var read = await target.EvaluateAsync<JsonElement>(GridScripts.SnapshotScript, new { rowLimit, cellLimit }, new LocatorEvaluateOptions { Timeout = timeoutMs }).ConfigureAwait(false);
        if (!read.TryGetProperty("ok", out var ok) || ok.ValueKind != JsonValueKind.True)
        {
            return null;
        }

        var headers = read.GetProperty("headers").EnumerateArray().Select(h => h.GetString() ?? string.Empty).ToList();
        var rows = read.GetProperty("rows").EnumerateArray().Select(r => new GridRow(
            r.GetProperty("k").ValueKind == JsonValueKind.String ? r.GetProperty("k").GetString() : null,
            r.GetProperty("c").EnumerateArray().Select(c => c.GetString() ?? string.Empty).ToArray())).ToList();
        return new GridSnapshot(true, read.GetProperty("kind").GetString() == "grid", read.GetProperty("shadow").GetBoolean(), headers, rows, read.GetProperty("stop").GetString() ?? string.Empty);
    }

    /// <summary>Runs the scroll script on the target.</summary>
    /// <param name="target">The target locator.</param>
    /// <param name="mode">0 scrolls to the top, 1 scrolls down one step.</param>
    /// <param name="timeoutMs">The evaluation timeout.</param>
    /// <returns>Whether a scroll viewport exists, whether it moved and whether it is at the end.</returns>
    private static async Task<(bool Has, bool Moved, bool AtEnd)> ScrollGridAsync(ILocator target, int mode, int timeoutMs)
    {
        var read = await target.EvaluateAsync<JsonElement>(GridScripts.ScrollScript, new { mode, settleMs = GridSettleMilliseconds }, new LocatorEvaluateOptions { Timeout = timeoutMs }).ConfigureAwait(false);
        var has = read.TryGetProperty("has", out var h) && h.ValueKind == JsonValueKind.True;
        return (has, has && read.GetProperty("moved").GetBoolean(), has && read.GetProperty("atEnd").GetBoolean());
    }

    /// <summary>Adds the rows of one collected page to the records.</summary>
    /// <remarks>
    /// Steps:
    /// 1. Name the columns from the header cells and choose the kept columns (name or 1-based position).
    /// 2. Append one object per row until the wanted count.
    /// </remarks>
    private static void AddRecords(GridPage read, IReadOnlyList<string> columns, JsonArray records, int wanted)
    {
        var width = Math.Max(read.Headers.Count, read.Rows.Count == 0 ? 0 : read.Rows.Max(r => r.Cells.Length));
        var names = GridColumns.Names(read.Headers, width);
        var keep = GridColumns.Keep(names, columns, width);
        foreach (var row in read.Rows)
        {
            if (records.Count >= wanted)
            {
                break;
            }

            records.Add(GridColumns.Record(names, keep, row.Cells));
        }
    }

    /// <summary>After a click on the next control, waits (up to 10 s) for the first row to change; false means the page did not change.</summary>
    /// <remarks>
    /// Steps:
    /// 1. Scroll a grid back to the top, then read one snapshot (one row) of the target.
    /// 2. The page changed when the first row differs from the previous page's first row; a table being replaced is retried.
    /// </remarks>
    private async Task<bool> WaitForTableChangeAsync(IPage page, ExtractTableCommand command, string previousSignature)
    {
        var deadline = DateTime.UtcNow.AddSeconds(Math.Min(10, command.TimeoutMs / 1000 + 1));
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                var target = Locate(page, command.Target);
                await ScrollGridAsync(target, 0, 2000).ConfigureAwait(false);
                var snapshot = await SnapshotAsync(target, 1, 1000, 2000).ConfigureAwait(false);
                if (snapshot is not null && snapshot.Rows.Count > 0 && string.Join('|', snapshot.Rows[0].Cells) != previousSignature)
                {
                    return true;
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
}
