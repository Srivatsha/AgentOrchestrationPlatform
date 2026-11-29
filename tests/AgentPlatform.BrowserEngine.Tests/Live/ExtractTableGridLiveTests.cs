// File: ExtractTableGridLiveTests.cs
// Live proofs (a REAL Chromium, static fixture pages of the local test website, no public internet) that extract_table reads more than plain HTML tables:
//   * merged cells: colspan and rowspan on a real table, aria-colspan and aria-rowspan on an ARIA grid, each value in every column and row it spans;
//   * ARIA and div grids, a Kendo-like split header and body table, and an ag-Grid-like grid with pinned left and right containers;
//   * a virtualized ag-Grid-like grid (a few recycled DOM rows out of 300): every row collected exactly once, in order, and the row, time and cell caps say truncated with a reason;
//   * an open shadow root grid; a closed shadow root grid and a canvas grid give the plain failure with no page text anywhere;
//   * untrusted data: an injection string in a cell comes back verbatim inside records and the result is flagged untrusted through the real runtime; password and data-ap-secure cells read as '' (also in shadow DOM).

using System.Text.Json.Nodes;
using AgentPlatform.BrowserEngine.Application.Commands;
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
    }

    /// <summary>The time budget: a short budget stops the scrolling part way, with moreAvailable and the reason time.</summary>
    [LiveFact]
    public async Task TimeBudgetStopsAVirtualizedReadAndSaysSo()
    {
        await using var harness = _fixture.NewHarness();
        var session = await harness.OpenAsync("/grid/virtual?rows=300");
        var result = await harness.RunAsync(session, Extract("#g", maxRows: 1000, timeoutMs: 1_200));
        Assert.True(result.IsOk, result.ErrorCode);
        Assert.True(result.Data!["moreAvailable"]!.GetValue<bool>());
        Assert.True(result.Data["truncated"]!.GetValue<bool>());
        Assert.Equal("time", result.Data["truncatedReason"]!.GetValue<string>());
        var count = result.Data["records"]!.AsArray().Count;
        Assert.InRange(count, 1, 299);
    }

    /// <summary>The cell cap: 500 rows by 250 columns is 125,000 cells; the read stops at the per-call cap with the reason cells, never silently.</summary>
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
        Assert.Equal(BrowserLimits.MaxCellsPerCall / 250, result.Data["records"]!.AsArray().Count);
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

    /// <summary>A closed shadow root grid and a canvas grid cannot be read: the plain failure, and the text they hold appears in no result, error or log line.</summary>
    [LiveFact]
    public async Task ClosedShadowRootAndCanvasGridsGiveThePlainFailure()
    {
        await using var harness = _fixture.NewHarness();
        foreach (var (path, selector) in new[] { ("/grid/closed", "#host"), ("/grid/canvas", "#c") })
        {
            var session = await harness.OpenAsync(path);
            var result = await harness.RunAsync(session, Extract(selector));
            Assert.False(result.IsOk);
            Assert.Equal(BrowserErrorCodes.ActionFailed, result.ErrorCode);
            Assert.Null(result.Data);
            Assert.DoesNotContain(BrowserTestSite.HiddenGridMarker, result.ErrorCode ?? string.Empty);
        }

        Assert.DoesNotContain(BrowserTestSite.HiddenGridMarker, harness.Logs.Text);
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

            var failed = await h.Runtime.RunAsync(h.Call("extract_table", "{\"target\":{\"strictSelector\":\"#nothing-here\"},\"timeoutMs\":1500}"), CancellationToken.None);
            Assert.DoesNotContain(BrowserTestSite.InjectionText, failed.ErrorCode ?? string.Empty);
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
