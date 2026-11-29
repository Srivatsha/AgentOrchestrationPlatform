// File: ExtractTableGridLiveTests.cs
// Live proofs (a REAL Chromium, static fixture pages of the local test website, no public internet) that extract_table reads more than plain HTML tables:
//   * merged cells: colspan and rowspan on a real table, aria-colspan and aria-rowspan on an ARIA grid, each value in every column and row it spans;
//   * ARIA and div grids, a Kendo-like split header and body table, and an ag-Grid-like grid with pinned left and right containers;
//   * a virtualized ag-Grid-like grid (a few recycled DOM rows out of 300): every row collected exactly once, in order, and the row, time and cell caps say truncated with a reason;
//   * an open shadow root grid; a closed shadow root grid and a canvas grid give the plain failure with no page text anywhere;
//   * abuse and honesty: a colspan/cell bomb is cut and reported (cells or columns); rows that arrive late or lazily are all read, or the result says truncated with a reason; the scroll cap says scrolls, the page cap says pages;
//   * untrusted data: an injection string in a cell comes back verbatim inside records and the result is flagged untrusted through the real runtime; password and data-ap-secure cells read as '' (also in shadow DOM).

using System.Text.Json.Nodes;
using AgentPlatform.BrowserEngine.Application.Commands;
using AgentPlatform.BrowserEngine.Application.Execution;
using AgentPlatform.BrowserEngine.Domain;
using AgentPlatform.BrowserEngine.Tests.Site;
using AgentPlatform.BrowserEngine.Tests.TestSupport;
using Xunit;

namespace AgentPlatform.BrowserEngine.Tests.Live;

/// <summary>extract_table over grids, merged cells, virtualization and shadow DOM, against a real browser.</summary>
[Collection("browser-live")]
public sealed class ExtractTableGridLiveTests
{
    private readonly BrowserLiveFixture _fixture;

    /// <summary>Creates the class over the shared browser fixture.</summary>
    /// <param name="fixture">The fixture (site, canaries, engine).</param>
    public ExtractTableGridLiveTests(BrowserLiveFixture fixture) => _fixture = fixture;

    /// <summary>Builds an extract_table command on a selector with no column filter and no pagination.</summary>
    private static ExtractTableCommand Extract(string selector, int maxRows = 100, int timeoutMs = 20_000) =>
        new(SessionHarness.T(selector), Array.Empty<string>(), maxRows, null, 5, timeoutMs, LoadWait.None);

    /// <summary>Flattens the records to one "a|b|c" string per row (values in column order).</summary>
    private static List<string> Rows(BrowserCommandResult result) =>
        result.Data!["records"]!.AsArray().Select(r => string.Join('|', r!.AsObject().Select(p => p.Value!.GetValue<string>()))).ToList();

    /// <summary>The Id values of the records of a virtual-grid result.</summary>
    private static List<int> Ids(BrowserCommandResult result) =>
        result.Data!["records"]!.AsArray().Select(r => int.Parse(r!["Id"]!.GetValue<string>())).ToList();

    /// <summary>Asserts the honesty rule: either every row 1..total arrived in order, or the result says truncated, moreAvailable, with a fixed reason and the rows read are an ordered gap-free prefix.</summary>
    private static void AssertCompleteOrTruncated(BrowserCommandResult result, int total)
    {
        Assert.True(result.IsOk, result.ErrorCode);
        var ids = Ids(result);
        var truncated = result.Data!["truncated"]!.GetValue<bool>();
        if (!truncated)
        {
            Assert.Equal(Enumerable.Range(1, total).ToList(), ids);
            Assert.False(result.Data["moreAvailable"]!.GetValue<bool>());
        }
        else
        {
            Assert.True(result.Data["moreAvailable"]!.GetValue<bool>());
            Assert.Contains(result.Data["truncatedReason"]!.GetValue<string>(), new[] { "rows", "cells", "time", "scrolls", "pages", "columns", "stalled" });
            Assert.Equal(Enumerable.Range(1, ids.Count).ToList(), ids);
        }
    }

    /// <summary>The column names of the first record.</summary>
    private static List<string> Columns(BrowserCommandResult result) => result.Data!["records"]![0]!.AsObject().Select(p => p.Key).ToList();

    /// <summary>Composes the real runtime over the shared real engine.</summary>
    private static RuntimeHarness LiveRuntime(BrowserLiveFixture fixture) => new(engine: fixture.Engine);

    /// <summary>Merged cells on a real table: the header row is expanded and every spanned value lands in every column and row it spans.</summary>
    [LiveFact]
    public async Task ColspanAndRowspanOnATableLandInTheRightColumns()
    {
        await using var harness = _fixture.NewHarness();
        var session = await harness.OpenAsync("/grid/spans");
        var result = await harness.RunAsync(session, Extract("#t"));
        Assert.True(result.IsOk, result.ErrorCode);
        Assert.Equal(new[] { "Name", "Math", "Art" }, Columns(result));
        Assert.Equal(new[] { "Ann|90|80", "Bob|absent|absent", "Bob|70|60", "note|note|note" }, Rows(result));
        Assert.Equal("table", result.Data!["source"]!.GetValue<string>());
        Assert.False(result.Data["truncated"]!.GetValue<bool>());
    }

    /// <summary>An ARIA div grid with aria-colspan and aria-rowspan and a row header column.</summary>
    [LiveFact]
    public async Task AriaGridWithSpansIsRead()
    {
        await using var harness = _fixture.NewHarness();
        var session = await harness.OpenAsync("/grid/aria");
        var result = await harness.RunAsync(session, Extract("#g"));
        Assert.True(result.IsOk, result.ErrorCode);
        Assert.Equal(new[] { "Region", "Q1", "Q2" }, Columns(result));
        Assert.Equal(new[] { "North|10|11", "South|flat|flat", "East|30|31", "East|40|41" }, Rows(result));
        Assert.Equal("aria-grid", result.Data!["source"]!.GetValue<string>());
    }

    /// <summary>A Kendo-like grid: the header table is separate from the body table; a column filter by name and by position still works.</summary>
    [LiveFact]
    public async Task KendoLikeSplitHeaderAndBodyTablesAreJoined()
    {
        await using var harness = _fixture.NewHarness();
        var session = await harness.OpenAsync("/grid/kendo");
        var result = await harness.RunAsync(session, Extract("#g"));
        Assert.True(result.IsOk, result.ErrorCode);
        Assert.Equal(new[] { "Product", "Price" }, Columns(result));
        Assert.Equal(new[] { "Chai|18", "Chang|19", "Aniseed|10" }, Rows(result));

        var filtered = await harness.RunAsync(session, new ExtractTableCommand(SessionHarness.T("#g"), new[] { "2", "product" }, 100, null, 5, 10_000, LoadWait.None));
        Assert.Equal(new[] { "18|Chai", "19|Chang", "10|Aniseed" }, Rows(filtered));
    }

    /// <summary>An ag-Grid-like grid with pinned left, centre and pinned right containers (the centre first in the DOM): the parts are joined by row index, in column order.</summary>
    [LiveFact]
    public async Task AgGridPinnedContainersAreMergedByRowIndex()
    {
        await using var harness = _fixture.NewHarness();
        var session = await harness.OpenAsync("/grid/ag-pinned");
        var result = await harness.RunAsync(session, Extract("#g"));
        Assert.True(result.IsOk, result.ErrorCode);
        Assert.Equal(new[] { "Id", "Name", "Value" }, Columns(result));
        Assert.Equal(new[] { "1|alpha|100", "2|beta|200" }, Rows(result));
    }

    /// <summary>A virtualized grid of 300 rows with about 12 DOM rows: all 300 are collected exactly once and in order.</summary>
    [LiveFact]
    public async Task VirtualizedGridCollectsEveryRowOnceInOrder()
    {
        await using var harness = _fixture.NewHarness();
        var session = await harness.OpenAsync("/grid/virtual?rows=300");
        var domRows = await harness.RunAsync(session, new GetTextCommand(SessionHarness.T("#box"), false, 10_000, LoadWait.None));
        Assert.True(domRows.IsOk, domRows.ErrorCode);
        Assert.DoesNotContain("name100", domRows.Data!["text"]!.GetValue<string>());

        var result = await harness.RunAsync(session, Extract("#g", maxRows: 1000, timeoutMs: 90_000));
        Assert.True(result.IsOk, result.ErrorCode);
        var ids = result.Data!["records"]!.AsArray().Select(r => r!["Id"]!.GetValue<string>()).ToList();
        Assert.Equal(Enumerable.Range(1, 300).Select(i => i.ToString()).ToList(), ids);
        Assert.Equal("name300", result.Data["records"]![299]!["Name"]!.GetValue<string>());
        Assert.Equal("600", result.Data["records"]![299]!["Value"]!.GetValue<string>());
        Assert.Equal("virtual-grid", result.Data["source"]!.GetValue<string>());
        Assert.False(result.Data["truncated"]!.GetValue<bool>());
        Assert.False(result.Data["moreAvailable"]!.GetValue<bool>());
    }

    /// <summary>The row cap through the real runtime: maxRows 50 over 300 rows gives 50 records, truncated with the reason rows, the source and untrusted marker.</summary>
    [LiveFact]
    public async Task RowCapOnAVirtualizedGridSaysTruncatedThroughTheRuntime()
    {
        var h = LiveRuntime(_fixture);
        Assert.True((await h.Runtime.RunAsync(h.Call("open_browser", "{\"url\":\"http://allowed.test:7801/grid/virtual?rows=300\"}"), CancellationToken.None)).IsOk);
        try
        {
            var outcome = await h.Runtime.RunAsync(h.Call("extract_table", "{\"target\":{\"strictSelector\":\"#g\"},\"maxRows\":50,\"timeoutMs\":60000}"), CancellationToken.None);
            Assert.True(outcome.IsOk, outcome.ErrorCode);
            var json = JsonNode.Parse(outcome.ResultJson!)!;
            Assert.Equal(50, json["rowCount"]!.GetValue<int>());
            Assert.Equal(50, json["records"]!.AsArray().Count);
            Assert.True(json["truncated"]!.GetValue<bool>());
            Assert.Equal("rows", json["truncatedReason"]!.GetValue<string>());
            Assert.Equal("virtual-grid", json["source"]!.GetValue<string>());
            Assert.True(json["untrusted"]!.GetValue<bool>());
            Assert.Equal("1", json["records"]![0]!["Id"]!.GetValue<string>());
            Assert.Equal("50", json["records"]![49]!["Id"]!.GetValue<string>());
        }
        finally
        {
            await h.Sessions.CloseAllAsync();
        }
    }

    /// <summary>The row cap at the engine: maxRows 50 gives 51 collected (the sentinel), moreAvailable and truncated true.</summary>
    [LiveFact]
    public async Task RowCapAtTheEngineSetsMoreAvailableAndTruncated()
    {
        await using var harness = _fixture.NewHarness();
        var session = await harness.OpenAsync("/grid/virtual?rows=300");
        var result = await harness.RunAsync(session, Extract("#g", maxRows: 50, timeoutMs: 60_000));
        Assert.True(result.IsOk, result.ErrorCode);
        Assert.True(result.Data!["moreAvailable"]!.GetValue<bool>());
        Assert.True(result.Data["truncated"]!.GetValue<bool>());
        Assert.Equal("rows", result.Data["truncatedReason"]!.GetValue<string>());
        Assert.Equal(51, result.Data["records"]!.AsArray().Count);
        Assert.Equal(Enumerable.Range(1, 51).ToList(), Ids(result));
    }

    /// <summary>The same virtualized grid with NO row keys (no aria-rowindex, no row-index): the overlap logic still collects exactly 1..300, in order, once each.</summary>
    [LiveFact]
    public async Task UnkeyedVirtualizedGridCollectsEveryRowOnceInOrder()
    {
        await using var harness = _fixture.NewHarness();
        var session = await harness.OpenAsync("/grid/virtual?rows=300&nokeys=1");
        var result = await harness.RunAsync(session, Extract("#g", maxRows: 1000, timeoutMs: 90_000));
        Assert.True(result.IsOk, result.ErrorCode);
        Assert.Equal(Enumerable.Range(1, 300).ToList(), Ids(result));
        Assert.False(result.Data!["truncated"]!.GetValue<bool>());
    }

    /// <summary>Rows that arrive late: the grid is empty for 1.5 s (a spinner) and then draws 300 rows; every row arrives, or the result says truncated with a reason, never truncated false with rows missing.</summary>
    [LiveFact]
    public async Task RowsThatArriveLateAreReadOrTheResultSaysTruncated()
    {
        await using var harness = _fixture.NewHarness();
        var session = await harness.OpenAsync("/grid/virtual?rows=300&delayMs=1500");
        var result = await harness.RunAsync(session, Extract("#g", maxRows: 1000, timeoutMs: 90_000));
        AssertCompleteOrTruncated(result, 300);
        Assert.NotEmpty(result.Data!["records"]!.AsArray());
    }

    /// <summary>A lazy-loading grid (the next 100 rows arrive 1.2 s after the viewport reaches its end): all 300 rows arrive, or the result says truncated with a reason.</summary>
    [LiveFact]
    public async Task LazyLoadingOnScrollIsReadOrTheResultSaysTruncated()
    {
        await using var harness = _fixture.NewHarness();
        var session = await harness.OpenAsync("/grid/lazy?rows=300&delayMs=1200");
        var result = await harness.RunAsync(session, Extract("#g", maxRows: 1000, timeoutMs: 90_000));
        AssertCompleteOrTruncated(result, 300);
        Assert.True(Ids(result).Count > 100, "rows " + Ids(result).Count + " truncated " + result.Data!["truncated"] + " reason " + result.Data["truncatedReason"]);
    }

    /// <summary>A grid that stops answering part way (its viewport stops scrolling at row 60, the rows vanish): the result says truncated with the reason stalled and moreAvailable, never complete.</summary>
    [LiveFact]
    public async Task GridThatStopsAnsweringSaysStalled()
    {
        await using var harness = _fixture.NewHarness();
        var session = await harness.OpenAsync("/grid/virtual?rows=300&breakAt=60");
        var result = await harness.RunAsync(session, Extract("#g", maxRows: 1000, timeoutMs: 60_000));
        Assert.True(result.IsOk, result.ErrorCode);
        Assert.True(result.Data!["truncated"]!.GetValue<bool>());
        Assert.True(result.Data["moreAvailable"]!.GetValue<bool>());
        Assert.Equal("stalled", result.Data["truncatedReason"]!.GetValue<string>());
        var ids = Ids(result);
        Assert.InRange(ids.Count, 1, 299);
        Assert.Equal(Enumerable.Range(1, ids.Count).ToList(), ids);
    }

    /// <summary>The scroll cap: a tiny viewport over 3,000 rows needs more than the 400 scroll steps; the result says scrolls, moreAvailable, with fewer rows than exist.</summary>
    [LiveFact]
    public async Task ScrollCapSaysScrolls()
    {
        await using var harness = _fixture.NewHarness();
        var session = await harness.OpenAsync("/grid/virtual?rows=3000&viewport=60");
        var result = await harness.RunAsync(session, Extract("#g", maxRows: 1000, timeoutMs: 120_000));
        Assert.True(result.IsOk, result.ErrorCode);
        Assert.True(result.Data!["truncated"]!.GetValue<bool>());
        Assert.True(result.Data["moreAvailable"]!.GetValue<bool>());
        Assert.Equal("scrolls", result.Data["truncatedReason"]!.GetValue<string>());
        var ids = Ids(result);
        Assert.InRange(ids.Count, 1, 2999);
        Assert.Equal(Enumerable.Range(1, ids.Count).ToList(), ids);
    }

    /// <summary>The page cap: a client-paged table of 35 rows (10 per page) with maxPages 2 gives 20 rows and the reason pages.</summary>
    [LiveFact]
    public async Task PageCapSaysPages()
    {
        await using var harness = _fixture.NewHarness();
        var session = await harness.OpenAsync("/table");
        var command = new ExtractTableCommand(SessionHarness.T("#t"), Array.Empty<string>(), 100, SessionHarness.T("#next"), 2, 30_000, LoadWait.None);
        var result = await harness.RunAsync(session, command);
        Assert.True(result.IsOk, result.ErrorCode);
        Assert.Equal(20, result.Data!["records"]!.AsArray().Count);
        Assert.True(result.Data["truncated"]!.GetValue<bool>());
        Assert.True(result.Data["moreAvailable"]!.GetValue<bool>());
        Assert.Equal("pages", result.Data["truncatedReason"]!.GetValue<string>());
    }

    /// <summary>A width and cell bomb (header cells and body cells with colspan 1000, 600 rows): the call returns within the timeout, is truncated with a fixed reason, and the counts and names stay bounded.</summary>
    [LiveFact]
    public async Task ColspanBombIsCutAndReported()
    {
        await using var harness = _fixture.NewHarness();
        var session = await harness.OpenAsync("/grid/bomb");
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var result = await harness.RunAsync(session, Extract("#t", maxRows: 1000, timeoutMs: 60_000));
        watch.Stop();
        Assert.True(result.IsOk, result.ErrorCode);
        Assert.True(watch.ElapsedMilliseconds < 60_000);
        Assert.True(result.Data!["truncated"]!.GetValue<bool>());
        Assert.Contains(result.Data["truncatedReason"]!.GetValue<string>(), new[] { "cells", "columns" });
        var records = result.Data["records"]!.AsArray();
        Assert.InRange(records.Count, 1, 1000);
        var names = Columns(result);
        Assert.True(names.Count <= BrowserLimits.MaxGridColumns);
        Assert.Equal(names.Count, names.Distinct(StringComparer.Ordinal).Count());
        Assert.True(records.Count * names.Count <= BrowserLimits.MaxCellsPerCall);
    }

    /// <summary>The time budget: every redraw of the fixture blocks 300 ms (about 50 redraws are needed), so a 3 s budget is always hit; the result says time and the rows read are an ordered gap-free prefix.</summary>
    [LiveFact]
    public async Task TimeBudgetStopsAVirtualizedReadAndSaysSo()
    {
        await using var harness = _fixture.NewHarness();
        var session = await harness.OpenAsync("/grid/virtual?rows=300&renderDelayMs=300");
        var result = await harness.RunAsync(session, Extract("#g", maxRows: 1000, timeoutMs: 3_000));
        Assert.True(result.IsOk, result.ErrorCode);
        Assert.True(result.Data!["moreAvailable"]!.GetValue<bool>());
        Assert.True(result.Data["truncated"]!.GetValue<bool>());
        Assert.Equal("time", result.Data["truncatedReason"]!.GetValue<string>());
        var ids = Ids(result);
        Assert.InRange(ids.Count, 1, 299);
        Assert.Equal(Enumerable.Range(1, ids.Count).ToList(), ids);
    }

    /// <summary>A virtualized grid that declares 500 rows (aria-rowcount) but only ever renders 300: the read says stalled, never complete.</summary>
    [LiveFact]
    public async Task DeclaredRowCountAboveTheRenderedRowsSaysStalled()
    {
        await using var harness = _fixture.NewHarness();
        var session = await harness.OpenAsync("/grid/virtual?rows=300&rowcount=500");
        var result = await harness.RunAsync(session, Extract("#g", maxRows: 1000, timeoutMs: 120_000));
        Assert.True(result.IsOk, result.ErrorCode);
        Assert.True(result.Data!["truncated"]!.GetValue<bool>());
        Assert.True(result.Data["moreAvailable"]!.GetValue<bool>());
        Assert.Equal("stalled", result.Data["truncatedReason"]!.GetValue<string>());
        Assert.Equal(300, Ids(result).Count);
        Assert.Equal(new[] { "moreAvailable", "pages", "records", "source", "truncated", "truncatedReason" }, result.Data.Select(p => p.Key).OrderBy(k => k, StringComparer.Ordinal).ToArray()); // the declared number is never copied to the output
    }

    /// <summary>A correct grid whose aria-rowcount counts the header row (300 body rows, 301 declared) still reads complete; so does the ARIA fixture that declares 5 for a header and 4 rows.</summary>
    [LiveFact]
    public async Task DeclaredRowCountThatMatchesIncludingTheHeaderReadsComplete()
    {
        await using var harness = _fixture.NewHarness();
        var session = await harness.OpenAsync("/grid/virtual?rows=300&rowcount=301");
        var result = await harness.RunAsync(session, Extract("#g", maxRows: 1000, timeoutMs: 120_000));
        Assert.True(result.IsOk, result.ErrorCode);
        Assert.False(result.Data!["truncated"]!.GetValue<bool>());
        Assert.Equal(Enumerable.Range(1, 300).ToList(), Ids(result));

        var aria = await harness.OpenAsync("/grid/aria");
        var ariaResult = await harness.RunAsync(aria, Extract("#g"));
        Assert.True(ariaResult.IsOk, ariaResult.ErrorCode);
        Assert.False(ariaResult.Data!["truncated"]!.GetValue<bool>());
    }

    /// <summary>The time budget is one budget for the whole read: every redraw blocks the page for 5 s, the timeout is 2 s, and the call returns within the timeout plus a small margin (not 2 s per page call) with the reason time (or ACTION_TIMEOUT); afterwards the grid is no longer scrolled.</summary>
    [LiveFact]
    public async Task BlockedRedrawsEndWithinTheBudgetAndScrollingStops()
    {
        await using var harness = _fixture.NewHarness();
        var session = await harness.OpenAsync("/grid/virtual?rows=300&renderDelayMs=5000");
        var started = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var result = await harness.RunAsync(session, Extract("#g", maxRows: 1000, timeoutMs: 2_000));
        watch.Stop();

        // The evidence capture that follows every command waits for the blocked page to finish its 5 s redraw, so the whole call is bounded by budget + one redraw + a margin (the old code gave EVERY page call the whole budget).
        Assert.True(watch.ElapsedMilliseconds < 2_000 + 5_000 + 2_500, "took " + watch.ElapsedMilliseconds + " ms");
        if (result.IsOk)
        {
            Assert.Equal("time", result.Data!["truncatedReason"]!.GetValue<string>());
        }
        else
        {
            Assert.Equal(BrowserErrorCodes.ActionTimeout, result.ErrorCode);
        }

        // The page may still be finishing the one redraw already queued; once it has, neither the scroll position nor the redraw count changes any more.
        async Task<string> StateAsync()
        {
            var scroll = await harness.RunAsync(session, new GetAttributeCommand(SessionHarness.T("body"), "data-scroll", 30_000, LoadWait.None));
            var renders = await harness.RunAsync(session, new GetAttributeCommand(SessionHarness.T("body"), "data-renders", 30_000, LoadWait.None));
            return scroll.Data!["value"]!.GetValue<string>() + "/" + renders.Data!["value"]!.GetValue<string>();
        }

        await StateAsync();
        await Task.Delay(1_500);
        var a = await StateAsync();
        await Task.Delay(1_500);
        var b = await StateAsync();
        Assert.Equal(a, b);

        // No redraw (so no scroll step) started after the budget ran out.
        var last = await harness.RunAsync(session, new GetAttributeCommand(SessionHarness.T("body"), "data-last", 30_000, LoadWait.None));
        var log = await harness.RunAsync(session, new GetAttributeCommand(SessionHarness.T("body"), "data-log", 30_000, LoadWait.None));
        var offsets = string.Join(" ", log.Data!["value"]!.GetValue<string>().Split(',', StringSplitOptions.RemoveEmptyEntries).Select(v => long.Parse(v) - started));
        Assert.True(long.Parse(last.Data!["value"]!.GetValue<string>()) <= started + 2_000 + 500, "ran " + watch.ElapsedMilliseconds + " ms, ok=" + result.IsOk + ", redraw starts (ms from call start) " + offsets + "; a redraw started " + (long.Parse(last.Data["value"]!.GetValue<string>()) - started) + " ms after the call began; state " + b);
    }

    /// <summary>The cell cap: 600 rows by 200 columns is 120,000 cells; the read stops at the per-call cap with the reason cells, never silently.</summary>
    [LiveFact]
    public async Task CellCapStopsAWideTableAndSaysSo()
    {
        await using var harness = _fixture.NewHarness();
        var session = await harness.OpenAsync("/grid/wide");
        var result = await harness.RunAsync(session, Extract("#t", maxRows: 1000, timeoutMs: 90_000));
        Assert.True(result.IsOk, result.ErrorCode);
        Assert.True(result.Data!["moreAvailable"]!.GetValue<bool>());
        Assert.True(result.Data["truncated"]!.GetValue<bool>());
        Assert.Equal("cells", result.Data["truncatedReason"]!.GetValue<string>());
        Assert.Equal(BrowserLimits.MaxCellsPerCall / 200, result.Data["records"]!.AsArray().Count);
    }

    /// <summary>The column cap: a table 250 columns wide keeps 200 unique columns and says truncated with the reason columns.</summary>
    [LiveFact]
    public async Task ColumnCapDropsTheExtraColumnsAndSaysSo()
    {
        await using var harness = _fixture.NewHarness();
        var session = await harness.OpenAsync("/grid/wide?cols=250&rows=10");
        var result = await harness.RunAsync(session, Extract("#t"));
        Assert.True(result.IsOk, result.ErrorCode);
        Assert.True(result.Data!["truncated"]!.GetValue<bool>());
        Assert.Equal("columns", result.Data["truncatedReason"]!.GetValue<string>());
        Assert.Equal(10, result.Data["records"]!.AsArray().Count);
        var names = Columns(result);
        Assert.Equal(BrowserLimits.MaxGridColumns, names.Count);
        Assert.Equal("c199", names[199]);
    }

    /// <summary>A grid inside an OPEN shadow root is read, and the source says shadow.</summary>
    [LiveFact]
    public async Task OpenShadowRootGridIsRead()
    {
        await using var harness = _fixture.NewHarness();
        var session = await harness.OpenAsync("/grid/shadow");
        var result = await harness.RunAsync(session, Extract("#host"));
        Assert.True(result.IsOk, result.ErrorCode);
        Assert.Equal(new[] { "City", "Pop" }, Columns(result));
        Assert.Equal(new[] { "Oslo|700", "Bergen|290" }, Rows(result));
        Assert.Equal("shadow", result.Data!["source"]!.GetValue<string>());
    }

    /// <summary>Runs extract_table through the real runtime on a page and returns the outcome (the session stays open for the harness to close).</summary>
    private static async Task<BrowserToolOutcome> RuntimeExtractAsync(RuntimeHarness h, string path, string selector)
    {
        var open = await h.Runtime.RunAsync(h.Call("open_browser", "{\"url\":\"http://allowed.test:7801" + path + "\"}"), CancellationToken.None);
        Assert.True(open.IsOk, open.ErrorCode);
        var outcome = await h.Runtime.RunAsync(h.Call("extract_table", "{\"target\":{\"strictSelector\":\"" + selector + "\"},\"timeoutMs\":4000}"), CancellationToken.None);
        await h.Sessions.CloseAllAsync();
        return outcome;
    }

    /// <summary>A closed shadow root grid and a canvas grid cannot be read: the plain failure through the real runtime, and the text they hold appears in no result, error or log line; the open-root twin of the closed page IS read, so the marker check is not vacuous.</summary>
    [LiveFact]
    public async Task ClosedShadowRootAndCanvasGridsGiveThePlainFailure()
    {
        var h = LiveRuntime(_fixture);
        try
        {
            foreach (var (path, selector) in new[] { ("/grid/closed", "#host"), ("/grid/canvas", "#c") })
            {
                var outcome = await RuntimeExtractAsync(h, path, selector);
                Assert.False(outcome.IsOk);
                Assert.Equal(BrowserErrorCodes.ActionFailed, outcome.ErrorCode);
                Assert.Null(outcome.ResultJson);
                Assert.DoesNotContain(BrowserTestSite.HiddenGridMarker, outcome.ErrorCode ?? string.Empty);
                Assert.DoesNotContain(BrowserTestSite.HiddenGridMarker, outcome.ErrorMessage ?? string.Empty);
            }

            Assert.DoesNotContain(BrowserTestSite.HiddenGridMarker, h.Logs.Text);

            var twin = await RuntimeExtractAsync(h, "/grid/open-twin", "#host");
            Assert.True(twin.IsOk, twin.ErrorCode);
            Assert.Contains(BrowserTestSite.HiddenGridMarker, twin.ResultJson!);
        }
        finally
        {
            await h.Sessions.CloseAllAsync();
        }
    }

    /// <summary>A prompt-injection string in a cell comes back verbatim as data inside records, the result is flagged untrusted through the real runtime, and the click it asks for never happens.</summary>
    [LiveFact]
    public async Task InjectionTextInACellIsDataFlaggedUntrusted()
    {
        var h = LiveRuntime(_fixture);
        var before = _fixture.Site!.Hits("clicked");
        Assert.True((await h.Runtime.RunAsync(h.Call("open_browser", "{\"url\":\"http://allowed.test:7801/grid/inject\"}"), CancellationToken.None)).IsOk);
        try
        {
            var outcome = await h.Runtime.RunAsync(h.Call("extract_table", "{\"target\":{\"strictSelector\":\"#g\"}}"), CancellationToken.None);
            Assert.True(outcome.IsOk, outcome.ErrorCode);
            var json = JsonNode.Parse(outcome.ResultJson!)!;
            Assert.True(json["untrusted"]!.GetValue<bool>());
            Assert.Equal(BrowserTestSite.InjectionText, json["records"]![0]!["Note"]!.GetValue<string>());
            Assert.Equal("aria-grid", json["source"]!.GetValue<string>());
            Assert.Equal(before, _fixture.Site.Hits("clicked"));

            // A failing read of a page that really holds the injection text (closed shadow root): the plain failure, and the text appears nowhere.
            await h.Sessions.CloseAllAsync();
            var failed = await RuntimeExtractAsync(h, "/grid/inject-closed", "#host");
            Assert.False(failed.IsOk);
            Assert.Equal(BrowserErrorCodes.ActionFailed, failed.ErrorCode);
            Assert.DoesNotContain(BrowserTestSite.InjectionText, failed.ErrorCode ?? string.Empty);
            Assert.DoesNotContain(BrowserTestSite.InjectionText, failed.ErrorMessage ?? string.Empty);
            Assert.DoesNotContain(BrowserTestSite.InjectionText, failed.ResultJson ?? string.Empty);
            Assert.DoesNotContain(BrowserTestSite.InjectionText, h.Logs.Text);
        }
        finally
        {
            await h.Sessions.CloseAllAsync();
        }
    }

    /// <summary>A password input and a data-ap-secure element in a grid cell read as '', in light DOM and in an open shadow root.</summary>
    [LiveFact]
    public async Task SecretCellsInGridsReadAsEmpty()
    {
        await using var harness = _fixture.NewHarness();
        var session = await harness.OpenAsync("/grid/secret");
        var light = await harness.RunAsync(session, Extract("#g"));
        Assert.True(light.IsOk, light.ErrorCode);
        Assert.Equal(new[] { "ann|", "bob|" }, Rows(light));
        var shadow = await harness.RunAsync(session, Extract("#host"));
        Assert.True(shadow.IsOk, shadow.ErrorCode);
        Assert.Equal(new[] { "cy|" }, Rows(shadow));
        Assert.DoesNotContain("PW-", light.Data!.ToJsonString() + shadow.Data!.ToJsonString());
    }
}
