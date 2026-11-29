// File: PlaywrightBrowserSession.Grids.cs
// extract_table of PlaywrightBrowserSession: reads HTML tables, ARIA and div grids (ag-Grid and Kendo markup included), merged cells, virtualized grids and open shadow DOM.
//   * One constant script (GridScripts) reads a snapshot of the rows now in the DOM; another scrolls the grid's viewport. Neither carries page text or caller text; both take numbers only.
//   * A virtualized grid is read by scrolling its viewport step by step and collecting the new rows of every snapshot (GridRowSet de-duplicates by row key, else by overlap).
//   * Nothing is silent: when the row cap, the cell cap, the column cap, the time budget, the scroll step cap, the page cap or a stall (the grid stopped giving rows before the end of its scroll) stops the read, the result says moreAvailable, truncated and a fixed truncatedReason.
//   * The scripts run in the page's main world: what they return is re-bounded here (value length, column count, row count, cell count) and their "stop" word is mapped to a fixed set.
//   * Lazy grids: an empty first snapshot, and a scroll step that brings no new rows, are given a bounded patient wait (rows still loading) before the read is judged finished or stalled.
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

    /// <summary>The longest patient wait (rows still loading) at an empty grid or at a scroll step with no new rows, in milliseconds; it always stays inside the command's time budget.</summary>
    private const int GridPatientMilliseconds = 2500;

    /// <summary>The pause between the polls of a patient wait, in milliseconds.</summary>
    private const int GridPollMilliseconds = 150;

    /// <summary>One snapshot answered by the snapshot script.</summary>
    private sealed record GridSnapshot(bool Ok, bool IsGrid, bool Shadow, List<string> Headers, List<GridRow> Rows, string Stop, bool ColumnsDropped, int Declared = -1, int HeaderRows = 0);

    /// <summary>The shortest timeout given to one page call when the command budget is nearly spent, in milliseconds.</summary>
    private const int GridMinimumCallMilliseconds = 250;

    /// <summary>The timeout for the next page call: what is left of the command budget, never below a small floor.</summary>
    /// <param name="command">The command (its timeout is the budget).</param>
    /// <param name="watch">The command's clock.</param>
    /// <returns>The remaining budget in milliseconds, at least the floor.</returns>
    private static int RemainingBudget(ExtractTableCommand command, Stopwatch watch) =>
        (int)Math.Clamp(command.TimeoutMs - watch.ElapsedMilliseconds, GridMinimumCallMilliseconds, int.MaxValue);

    /// <summary>One table page or grid as collected (headers, rows once each, counts and why it stopped).</summary>
    private sealed record GridPage(string Source, List<string> Headers, IReadOnlyList<GridRow> Rows, int Cells, string? Capped, bool ColumnsDropped);

    /// <summary>Reads a table or grid into rows, following the next control for more pages.</summary>
    /// <remarks>
    /// Steps:
    /// 1. Settle the page; read one table page or grid at a time (scrolling a virtualized grid) within the row, cell, time and scroll caps.
    /// 2. Add records (header names, column filter) until maxRows + 1 are collected (the extra one only proves truncation).
    /// 3. Follow the next control while it exists and is enabled, until the page cap, the cell cap, the time budget or no change in the first row.
    /// 4. Apply the page-URL check; return records, moreAvailable, pages, source, truncated and (when truncated) truncatedReason.
    /// A cancelled run stops the read before the next table page or grid read (each read is itself bounded by the time budget).
    /// <param name="command">The extract command.</param>
    /// <param name="refusalsBefore">The refusal count before the command, for the page-URL check.</param>
    /// <param name="ct">The run cancellation token, checked before each page or grid read.</param>
    /// </remarks>
    private async Task<BrowserCommandResult> ExtractTableAsync(ExtractTableCommand command, long refusalsBefore, CancellationToken ct)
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
        var columnsDropped = false;
        while (pages < command.MaxPages)
        {
            ct.ThrowIfCancellationRequested();
            pages++;
            var read = await ReadGridPageAsync(page, command, wanted - records.Count, BrowserLimits.MaxCellsPerCall - cellsRead, watch).ConfigureAwait(false);
            if (read is null)
            {
                return BrowserCommandResult.Fail(BrowserErrorCodes.ActionFailed);
            }

            source = GridSources.Stronger(source, read.Source);
            cellsRead += read.Cells;
            columnsDropped |= read.ColumnsDropped;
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

        reason ??= columnsDropped ? GridTruncation.Columns : null;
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
    /// 1. Scroll the viewport to the top (a real table has none) and read the first snapshot; an empty first snapshot is polled (bounded, inside the time budget) because the rows may still be loading.
    /// 2. When the target is a grid with a scrollable viewport and no cap has stopped the read: scroll one step, read a snapshot, add the new rows.
    /// 3. A step with no new rows while the scroller is still travelling just continues; a step that did not move or reached the end gets a patient wait (poll and re-scroll, bounded) before it counts as stale. At the end of the scroll with nothing new after the wait the read is complete.
    /// 4. Stop at a cap: rows, cells, time (the command budget) or scrolls (the step cap). If the read ends while the scroll has NOT reached its end (stale steps, a vanished viewport, an unreadable snapshot) the reason is stalled, never a silent finish.
    /// 5. Every page call gets the REMAINING command budget as its timeout (floor 250 ms), and a call that times out ends the read with the reason time and the rows already read. The command's cancellation token does not reach this method (the dispatcher that calls it is not ours to change); the budget bounds the read instead.
    /// 6. When nothing else stopped the read and there is no next control, a declared aria-rowcount (untrusted, clamped, minus the header rows seen) above the rows collected says stalled.
    /// 7. The source is virtual-grid when a scroll step revealed new rows, else shadow, aria-grid or table.
    /// </remarks>
    private static async Task<GridPage?> ReadGridPageAsync(IPage page, ExtractTableCommand command, int rowLimit, int cellLimit, Stopwatch watch)
    {
        var target = Locate(page, command.Target);
        var top = await ScrollGridAsync(target, 0, RemainingBudget(command, watch)).ConfigureAwait(false);
        var first = await SnapshotAsync(target, rowLimit, cellLimit, RemainingBudget(command, watch)).ConfigureAwait(false);
        if (first is null)
        {
            return null;
        }

        if (first.Rows.Count == 0)
        {
            var until = Math.Min(watch.ElapsedMilliseconds + GridPatientMilliseconds, command.TimeoutMs);
            while (first.Rows.Count == 0 && watch.ElapsedMilliseconds < until)
            {
                await Task.Delay(GridPollMilliseconds).ConfigureAwait(false);
                first = await SnapshotAsync(target, rowLimit, cellLimit, RemainingBudget(command, watch)).ConfigureAwait(false) ?? first;
            }

            if (first.Rows.Count > 0)
            {
                top = await ScrollGridAsync(target, 0, RemainingBudget(command, watch)).ConfigureAwait(false);
            }
        }

        var set = new GridRowSet(rowLimit, cellLimit);
        set.Add(first.Rows);
        var declared = first.Declared;
        var headerRows = first.HeaderRows;
        var columnsDropped = first.ColumnsDropped;
        var capped = set.Capped ?? GridTruncation.Known(first.Stop);
        var scrolledNew = false;
        if (capped is null && first.IsGrid && top.Has)
        {
            var steps = 0;
            var stale = 0;
            try
            {
                while (true)
                {
                    if (watch.ElapsedMilliseconds >= command.TimeoutMs)
                    {
                        capped = GridTruncation.Time;
                        break;
                    }

                    if (steps >= BrowserLimits.MaxGridScrollSteps)
                    {
                        capped = GridTruncation.Scrolls;
                        break;
                    }

                    var step = await ScrollGridAsync(target, 1, RemainingBudget(command, watch)).ConfigureAwait(false);
                    steps++;
                    if (!step.Has)
                    {
                        capped = GridTruncation.Stalled;
                        break;
                    }

                    var snapshot = await SnapshotAsync(target, rowLimit, cellLimit, RemainingBudget(command, watch)).ConfigureAwait(false);
                    if (snapshot is null)
                    {
                        capped = GridTruncation.Stalled;
                        break;
                    }

                    if (snapshot.Declared >= 0)
                    {
                        declared = snapshot.Declared;
                        headerRows = snapshot.HeaderRows;
                    }

                    columnsDropped |= snapshot.ColumnsDropped;
                    var added = set.Add(snapshot.Rows);
                    var atEnd = step.AtEnd;
                    var timeUp = false;
                    var lost = false;
                    var travelling = step.Moved && !step.AtEnd;
                    if (added == 0 && set.Capped is null && !travelling)
                    {
                        var patient = await WaitForMoreRowsAsync(target, command, set, rowLimit, cellLimit, watch).ConfigureAwait(false);
                        added = patient.Added;
                        atEnd = patient.AtEnd;
                        timeUp = patient.TimeUp;
                        lost = patient.Lost;
                        columnsDropped |= patient.ColumnsDropped;
                    }

                    scrolledNew |= added > 0;
                    capped = set.Capped ?? (added == 0 ? GridTruncation.Known(snapshot.Stop) : null);
                    if (capped is not null)
                    {
                        break;
                    }

                    if (added > 0)
                    {
                        stale = 0;
                        continue;
                    }

                    if (lost)
                    {
                        capped = GridTruncation.Stalled; // the scroll viewport vanished mid-read: rows may remain
                        break;
                    }

                    if (timeUp)
                    {
                        capped = GridTruncation.Time;
                        break;
                    }

                    if (travelling)
                    {
                        continue; // the scroller is still moving towards its end: no new rows YET is not a stall (a lazy grid loads when the end is reached)
                    }

                    stale++;
                    if (atEnd)
                    {
                        break;
                    }

                    if (stale >= GridStaleSteps)
                    {
                        capped = GridTruncation.Stalled;
                        break;
                    }
                }
            }
            catch (TimeoutException)
            {
                capped = GridTruncation.Time; // a page call ran past what was left of the command budget: stop here with the rows already read
            }
        }

        if (capped is null && first.IsGrid && command.NextButton is null && GridDeclaredCount.ExpectsMore(declared, headerRows, set.Count))
        {
            capped = GridTruncation.Stalled; // the grid itself declares more rows than were ever rendered: the read ended early (the declared number is never copied out)
        }

        var source = scrolledNew ?GridSources.VirtualGrid : first.Shadow ? GridSources.Shadow : first.IsGrid ? GridSources.AriaGrid : GridSources.Table;
        return new GridPage(source, first.Headers, set.Ordered(), set.Cells, capped, columnsDropped || set.ColumnsDropped);
    }

    /// <summary>The result of a patient wait.</summary>
    private readonly record struct PatientResult(int Added, bool AtEnd, bool TimeUp, bool ColumnsDropped, bool Lost = false);

    /// <summary>After a scroll step that brought no new rows, polls (re-scroll plus snapshot) for a bounded time for rows that are still loading.</summary>
    /// <param name="target">The grid target.</param>
    /// <param name="command">The command.</param>
    /// <param name="set">The row set being filled.</param>
    /// <param name="rowLimit">The row limit passed to the snapshot script.</param>
    /// <param name="cellLimit">The cell limit passed to the snapshot script.</param>
    /// <param name="watch">The command's clock.</param>
    /// <returns>How many rows were added, whether the scroll is at its end, whether the time budget ran out.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Until the patient limit or the command budget: scroll one step again (this also re-triggers lazy loading) and read a snapshot.
    /// 2. Return as soon as a new row arrived or the scroller moved (the main loop continues); otherwise wait one poll interval.
    /// </remarks>
    private static async Task<PatientResult> WaitForMoreRowsAsync(ILocator target, ExtractTableCommand command, GridRowSet set, int rowLimit, int cellLimit, Stopwatch watch)
    {
        var until = Math.Min(watch.ElapsedMilliseconds + GridPatientMilliseconds, command.TimeoutMs);
        var atEnd = true;
        var dropped = false;
        while (true)
        {
            if (watch.ElapsedMilliseconds >= until)
            {
                return new PatientResult(0, atEnd, watch.ElapsedMilliseconds >= command.TimeoutMs, dropped);
            }

            var step = await ScrollGridAsync(target, 1, RemainingBudget(command, watch)).ConfigureAwait(false);
            if (!step.Has)
            {
                return new PatientResult(0, false, false, dropped, true);
            }

            atEnd = step.AtEnd;
            var snapshot = await SnapshotAsync(target, rowLimit, cellLimit, RemainingBudget(command, watch)).ConfigureAwait(false);
            if (snapshot is not null)
            {
                dropped |= snapshot.ColumnsDropped;
                var added = set.Add(snapshot.Rows);
                if (added > 0 || set.Capped is not null)
                {
                    return new PatientResult(added, atEnd, false, dropped);
                }
            }

            if (step.Moved)
            {
                return new PatientResult(0, atEnd, false, dropped);
            }

            await Task.Delay(GridPollMilliseconds).ConfigureAwait(false);
        }
    }

    /// <summary>Waits for a page call for at most its timeout, even when the page is busy and never answers.</summary>
    /// <param name="call">The page call (Playwright's own timeout only covers finding the element, not a script that the busy page has not started).</param>
    /// <param name="timeoutMs">The longest wait in milliseconds.</param>
    /// <returns>The answer of the call.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Wait for the call or the timer, whichever comes first.
    /// 2. On the timer, stop waiting (the call itself cannot be recalled; the scroll script refuses to scroll once its deadline has passed) and raise a Playwright timeout with a fixed message.
    /// </remarks>
    private static async Task<T> BoundedAsync<T>(Task<T> call, int timeoutMs)
    {
        try
        {
            return await call.WaitAsync(TimeSpan.FromMilliseconds(Math.Max(1, timeoutMs))).ConfigureAwait(false);
        }
        catch (System.TimeoutException)
        {
            _ = call.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted); // observe a late failure of the abandoned call
            throw new TimeoutException("The grid read ran out of its time budget.");
        }
    }

    /// <summary>Runs the snapshot script on the target and parses the answer.</summary>
    /// <param name="target">The target locator.</param>
    /// <param name="rowLimit">The row limit passed to the script.</param>
    /// <param name="cellLimit">The cell limit passed to the script.</param>
    /// <param name="timeoutMs">The evaluation timeout.</param>
    /// <returns>The snapshot, or null when the script found no readable table or grid.</returns>
    private static async Task<GridSnapshot?> SnapshotAsync(ILocator target, int rowLimit, int cellLimit, int timeoutMs)
    {
        var read = await BoundedAsync(target.EvaluateAsync<JsonElement>(GridScripts.SnapshotScript, new { rowLimit, cellLimit, columnLimit = BrowserLimits.MaxGridColumns }, new LocatorEvaluateOptions { Timeout = timeoutMs }), timeoutMs).ConfigureAwait(false);
        if (!read.TryGetProperty("ok", out var ok) || ok.ValueKind != JsonValueKind.True)
        {
            return null;
        }

        // The script ran in the page's main world: bound everything it returned (value length, columns, rows) and map its stop word to the fixed set.
        var dropped = read.TryGetProperty("cut", out var cut) && cut.ValueKind == JsonValueKind.True;
        var headers = new List<string>();
        foreach (var h in read.GetProperty("headers").EnumerateArray())
        {
            if (headers.Count >= BrowserLimits.MaxGridColumns)
            {
                dropped = true;
                break;
            }

            headers.Add(GridUntrusted.Cut(h.ValueKind == JsonValueKind.String ? h.GetString() : null));
        }

        var rows = new List<GridRow>();
        foreach (var r in read.GetProperty("rows").EnumerateArray())
        {
            if (rows.Count >= Math.Max(1, rowLimit))
            {
                break;
            }

            var key = r.TryGetProperty("k", out var k) && k.ValueKind == JsonValueKind.String ? k.GetString() : null;
            var cells = new List<string>();
            foreach (var c in r.GetProperty("c").EnumerateArray())
            {
                if (cells.Count >= BrowserLimits.MaxGridColumns)
                {
                    dropped = true;
                    break;
                }

                cells.Add(GridUntrusted.Cut(c.ValueKind == JsonValueKind.String ? c.GetString() : null));
            }

            rows.Add(new GridRow(key is { Length: > 64 } ? key[..64] : key, cells.ToArray()));
        }

        var stop = GridTruncation.Known(read.TryGetProperty("stop", out var st) && st.ValueKind == JsonValueKind.String ? st.GetString() : null) ?? string.Empty;
        var declared = read.TryGetProperty("declared", out var dc) && dc.ValueKind == JsonValueKind.Number && dc.TryGetDouble(out var dv) ? GridDeclaredCount.Clamp(dv) : -1;
        var headerRows = read.TryGetProperty("headerOffset", out var ho) && ho.ValueKind == JsonValueKind.Number && ho.TryGetInt32(out var hv) ? Math.Clamp(hv, 0, 1000) : 0;
        return new GridSnapshot(true, read.GetProperty("kind").GetString() == "grid", read.GetProperty("shadow").GetBoolean(), headers, rows, stop, dropped, declared, headerRows);
    }

    /// <summary>Runs the scroll script on the target.</summary>
    /// <param name="target">The target locator.</param>
    /// <param name="mode">0 scrolls to the top, 1 scrolls down one step.</param>
    /// <param name="timeoutMs">The evaluation timeout.</param>
    /// <returns>Whether a scroll viewport exists, whether it moved and whether it is at the end.</returns>
    private static async Task<(bool Has, bool Moved, bool AtEnd)> ScrollGridAsync(ILocator target, int mode, int timeoutMs)
    {
        var deadline = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + timeoutMs; // a call that times out here cannot be recalled from a busy page: the script itself refuses to scroll once this moment has passed
        var read = await BoundedAsync(target.EvaluateAsync<JsonElement>(GridScripts.ScrollScript, new { mode, settleMs = GridSettleMilliseconds, deadline }, new LocatorEvaluateOptions { Timeout = timeoutMs }), timeoutMs).ConfigureAwait(false);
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
        var width = Math.Min(BrowserLimits.MaxGridColumns, Math.Max(read.Headers.Count, read.Rows.Count == 0 ? 0 : read.Rows.Max(r => r.Cells.Length)));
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
