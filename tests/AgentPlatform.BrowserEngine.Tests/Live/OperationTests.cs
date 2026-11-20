// File: OperationTests.cs
// The 24 operations of the first part, driven through a REAL Chromium against the local test website: session operations (navigate, back, forward, refresh, close tab, get URL,
// handle dialog, wait for page load), element operations (click, type into, set text, hover, set checked, select item, hotkey, scroll), reading (get text, get attribute,
// element exists, wait for element, extract table, take screenshot), every target kind (CSS, text, role and name, test id, same-origin frame, cross-origin frame), strict targets,
// and the fixed error codes (BE-C25: the marker placed in a selector never comes back).

using AgentPlatform.BrowserEngine.Application.Commands;
using AgentPlatform.BrowserEngine.Domain;
using AgentPlatform.BrowserEngine.Tests.TestSupport;
using Xunit;

namespace AgentPlatform.BrowserEngine.Tests.Live;

/// <summary>Proves the operations against the test site.</summary>
[Collection("browser-live")]
public sealed class OperationTests
{
    private readonly BrowserLiveFixture _fixture;

    /// <summary>Creates the test class.</summary>
    /// <param name="fixture">The shared live fixture.</param>
    public OperationTests(BrowserLiveFixture fixture) => _fixture = fixture;

    private static readonly string[] NoModifiers = Array.Empty<string>();

    /// <summary>Builds a left click (or double click) command on a selector.</summary>
    private static ClickCommand Click(string selector, bool dbl = false, LoadWait wait = LoadWait.None) => new(SessionHarness.T(selector), dbl, "Left", NoModifiers, 10_000, wait);

    /// <summary>Builds a get_text command on a selector.</summary>
    private static GetTextCommand Text(string selector) => new(SessionHarness.T(selector), false, 10_000, LoadWait.None);

    /// <summary>Navigation: go to a page, back, forward and refresh, reading the URL each time.</summary>
    [LiveFact]
    public async Task NavigateBackForwardRefreshAndUrl()
    {
        await using var harness = _fixture.NewHarness();
        var session = await harness.OpenAsync("/");
        Assert.True((await harness.RunAsync(session, new NavigateCommand("http://allowed.test:7801/form", LoadWait.Complete, 10_000))).IsOk);
        Assert.EndsWith("/form", (await harness.RunAsync(session, new GetPageUrlCommand())).Data!["url"]!.GetValue<string>());
        Assert.True((await harness.RunAsync(session, new HistoryCommand("go_back", LoadWait.Complete, 10_000))).IsOk);
        Assert.EndsWith(":7801/", (await harness.RunAsync(session, new GetPageUrlCommand())).Data!["url"]!.GetValue<string>());
        Assert.True((await harness.RunAsync(session, new HistoryCommand("go_forward", LoadWait.Complete, 10_000))).IsOk);
        Assert.EndsWith("/form", (await harness.RunAsync(session, new GetPageUrlCommand())).Data!["url"]!.GetValue<string>());
        Assert.True((await harness.RunAsync(session, new HistoryCommand("refresh_page", LoadWait.Complete, 10_000))).IsOk);
        Assert.True((await harness.RunAsync(session, new WaitForPageLoadCommand(LoadWait.Complete, 10_000))).Data!["reached"]!.GetValue<bool>());
    }

    /// <summary>Forms: type into, set text, set checked, select item, click, hover, hotkey, and the values the site received.</summary>
    [LiveFact]
    public async Task FormElementOperations()
    {
        await using var harness = _fixture.NewHarness();
        var session = await harness.OpenAsync("/form");
        Assert.True((await harness.RunAsync(session, new TypeIntoCommand(SessionHarness.T("#name"), "Ada", false, true, 10_000, LoadWait.None))).IsOk);
        Assert.True((await harness.RunAsync(session, new TypeIntoCommand(SessionHarness.T("#name"), " Lovelace", false, false, 10_000, LoadWait.None))).IsOk);
        Assert.True((await harness.RunAsync(session, new SetTextCommand(SessionHarness.T("#notes"), "line one", 10_000, LoadWait.None))).IsOk);
        var check = await harness.RunAsync(session, new SetCheckedCommand(SessionHarness.T("#agree"), true, 10_000, LoadWait.None));
        Assert.True(check.Data!["checked"]!.GetValue<bool>());
        var select = await harness.RunAsync(session, new SelectItemCommand(SessionHarness.T("#color"), "Green", null, 10_000, LoadWait.None));
        Assert.Equal("g", select.Data!["selected"]![0]!.GetValue<string>());
        Assert.True((await harness.RunAsync(session, new HoverCommand(SessionHarness.T("#send"), 50, 10_000, LoadWait.None))).IsOk);
        Assert.True((await harness.RunAsync(session, Click("#send"))).IsOk);
        Assert.True((await harness.RunAsync(session, new WaitForElementCommand(SessionHarness.T("text=sent"), true, 10_000, LoadWait.None))).Data!["reached"]!.GetValue<bool>());
        var submitted = await harness.RunAsync(session, new NavigateCommand("http://allowed.test:7801/api/submitted", LoadWait.Complete, 10_000));
        Assert.True(submitted.IsOk);
        var body = await harness.RunAsync(session, Text("body"));
        var json = body.Data!["text"]!.GetValue<string>();
        Assert.Contains("\"name\":\"Ada Lovelace\"", json);
        Assert.Contains("\"agree\":true", json);
        Assert.Contains("\"color\":\"g\"", json);
        Assert.Contains("line one", json);

        await harness.RunAsync(session, new NavigateCommand("http://allowed.test:7801/form", LoadWait.Complete, 10_000));
        Assert.True((await harness.RunAsync(session, new SendHotkeyCommand(new[] { "Control", "s" }, null, 10_000, LoadWait.None))).IsOk);
        Assert.Equal("hotkey", (await harness.RunAsync(session, Text("#result"))).Data!["text"]!.GetValue<string>());
        Assert.True((await harness.RunAsync(session, new ScrollCommand("down", 300, null, 10_000, LoadWait.None))).IsOk);
        Assert.True((await harness.RunAsync(session, new ScrollCommand("down", 100, SessionHarness.T("#notes"), 10_000, LoadWait.None))).IsOk);
    }

    /// <summary>Double click and counting: a double click sends two click events; a counted button records each click once.</summary>
    [LiveFact]
    public async Task ClickAndDoubleClick()
    {
        await using var harness = _fixture.NewHarness();
        var session = await harness.OpenAsync("/form");
        var before = harness.Site.Hits("clicked");
        Assert.True((await harness.RunAsync(session, Click("#count"))).IsOk);
        Assert.True((await harness.RunAsync(session, Click("#count", dbl: true))).IsOk);
        await Task.Delay(400);
        Assert.Equal(before + 3, harness.Site.Hits("clicked"));
    }

    /// <summary>Targets: CSS, text, role with accessible name, test id, a same-origin frame and a cross-origin frame.</summary>
    [LiveFact]
    public async Task TargetKinds()
    {
        await using var harness = _fixture.NewHarness();
        var session = await harness.OpenAsync("/form");
        Assert.True((await harness.RunAsync(session, new ElementExistsCommand(SessionHarness.T("css=#send"), 5000, LoadWait.None))).Data!["exists"]!.GetValue<bool>());
        Assert.True((await harness.RunAsync(session, new ElementExistsCommand(SessionHarness.T("text=Send"), 5000, LoadWait.None))).Data!["exists"]!.GetValue<bool>());
        Assert.True((await harness.RunAsync(session, new ElementExistsCommand(SessionHarness.T("role=button[name=\"Send\"]"), 5000, LoadWait.None))).Data!["exists"]!.GetValue<bool>());
        Assert.True((await harness.RunAsync(session, new ElementExistsCommand(SessionHarness.T("testid=send-button"), 5000, LoadWait.None))).Data!["exists"]!.GetValue<bool>());
        Assert.False((await harness.RunAsync(session, new ElementExistsCommand(SessionHarness.T("#nothing-here"), 5000, LoadWait.None))).Data!["exists"]!.GetValue<bool>());

        await harness.RunAsync(session, new NavigateCommand("http://allowed.test:7801/frames", LoadWait.Complete, 10_000));
        var same = await harness.RunAsync(session, Text("frame=#same >> #inner-text"));
        Assert.Equal("inner content", same.Data!["text"]!.GetValue<string>());
        var cross = await harness.RunAsync(session, Text("frame=#cross >> #inner-text"));
        Assert.Equal("inner content", cross.Data!["text"]!.GetValue<string>());
        Assert.True((await harness.RunAsync(session, Click("frame=#same >> #inner-btn"))).IsOk);
    }

    /// <summary>Strict targets and fixed codes: more than one match is TARGET_NOT_UNIQUE, none is ELEMENT_NOT_FOUND; the selector text (a marker) never comes back (BE-C25).</summary>
    [LiveFact]
    public async Task ErrorsAreFixedCodesWithNoText()
    {
        await using var harness = _fixture.NewHarness();
        var session = await harness.OpenAsync("/form");
        var many = await harness.RunAsync(session, new GetTextCommand(SessionHarness.T("button"), false, 3000, LoadWait.None));
        Assert.Equal(BrowserErrorCodes.TargetNotUnique, many.ErrorCode);

        const string marker = "BEMARK-NOSUCHELEMENT00000";
        var none = await harness.RunAsync(session, new GetTextCommand(SessionHarness.T("#" + marker), false, 1500, LoadWait.None));
        Assert.Equal(BrowserErrorCodes.ElementNotFound, none.ErrorCode);
        Assert.Null(none.Data);
        Assert.DoesNotContain(marker, harness.Logs.Text);
        Assert.DoesNotContain(marker, none.ErrorCode);

        var click = await harness.RunAsync(session, new ClickCommand(SessionHarness.T("#" + marker), false, "Left", NoModifiers, 1500, LoadWait.None));
        Assert.Equal(BrowserErrorCodes.ElementNotFound, click.ErrorCode);
        var nav = await harness.RunAsync(session, new NavigateCommand("http://allowed.test:7801/slow?" + marker, LoadWait.Complete, 10_000));
        Assert.True(nav.IsOk);
        Assert.DoesNotContain(marker, harness.Logs.Text);
    }

    /// <summary>Reading: text, attribute, wait for element to appear and to disappear, and element exists.</summary>
    [LiveFact]
    public async Task ReadingAndWaiting()
    {
        await using var harness = _fixture.NewHarness();
        var session = await harness.OpenAsync("/slow");
        Assert.False((await harness.RunAsync(session, new ElementExistsCommand(SessionHarness.T("#late"), 1000, LoadWait.None))).Data!["exists"]!.GetValue<bool>());
        var appear = await harness.RunAsync(session, new WaitForElementCommand(SessionHarness.T("#late"), true, 8000, LoadWait.None));
        Assert.True(appear.Data!["reached"]!.GetValue<bool>());
        Assert.Equal("late", (await harness.RunAsync(session, Text("#late"))).Data!["text"]!.GetValue<string>());
        var timedOut = await harness.RunAsync(session, new WaitForElementCommand(SessionHarness.T("#never"), true, 500, LoadWait.None));
        Assert.True(timedOut.IsOk);
        Assert.False(timedOut.Data!["reached"]!.GetValue<bool>());

        await harness.RunAsync(session, new NavigateCommand("http://allowed.test:7801/vanish", LoadWait.Complete, 10_000));
        var gone = await harness.RunAsync(session, new WaitForElementCommand(SessionHarness.T("#temp"), false, 8000, LoadWait.None));
        Assert.True(gone.Data!["reached"]!.GetValue<bool>());

        await harness.RunAsync(session, new NavigateCommand("http://allowed.test:7801/form", LoadWait.Complete, 10_000));
        var attribute = await harness.RunAsync(session, new GetAttributeCommand(SessionHarness.T("#name"), "type", 5000, LoadWait.None));
        Assert.Equal("text", attribute.Data!["value"]!.GetValue<string>());
    }

    /// <summary>Dialogs: a click that opens an alert returns, and handle_dialog accepts it; confirm and prompt carry their answers into the page.</summary>
    [LiveFact]
    public async Task Dialogs()
    {
        await using var harness = _fixture.NewHarness();
        var session = await harness.OpenAsync("/dialogs");
        var alert = await harness.RunAsync(session, Click("#alert"));
        Assert.True(alert.IsOk, alert.ErrorCode);
        var handled = await harness.RunAsync(session, new HandleDialogCommand(true, null, 5000));
        Assert.True(handled.IsOk, handled.ErrorCode);
        Assert.Equal("hello", handled.Data!["message"]!.GetValue<string>());
        Assert.Equal("alert", handled.Data["dialogKind"]!.GetValue<string>());

        await harness.RunAsync(session, Click("#confirm"));
        Assert.True((await harness.RunAsync(session, new HandleDialogCommand(true, null, 5000))).IsOk);
        Assert.Equal("confirm:true", (await harness.RunAsync(session, Text("#r"))).Data!["text"]!.GetValue<string>());

        await harness.RunAsync(session, Click("#prompt"));
        Assert.True((await harness.RunAsync(session, new HandleDialogCommand(true, "Grace", 5000))).IsOk);
        Assert.Equal("prompt:Grace", (await harness.RunAsync(session, Text("#r"))).Data!["text"]!.GetValue<string>());

        var none = await harness.RunAsync(session, new HandleDialogCommand(true, null, 300));
        Assert.Equal(BrowserErrorCodes.DialogNotFound, none.ErrorCode);
    }

    /// <summary>Tabs: a popup to an allowed page is tracked and becomes current; close tab returns to the first.</summary>
    [LiveFact]
    public async Task PopupsAreTrackedAndCloseTab()
    {
        await using var harness = _fixture.NewHarness();
        var session = await harness.OpenAsync("/popup");
        await harness.RunAsync(session, Click("#open-ok"));
        await Task.Delay(800);
        Assert.Equal(2, session.Session.PageCount);
        Assert.EndsWith("/blank", (await harness.RunAsync(session, new GetPageUrlCommand())).Data!["url"]!.GetValue<string>());
        Assert.True((await harness.RunAsync(session, new CloseTabCommand(null))).IsOk);
        Assert.Equal(1, session.Session.PageCount);
        Assert.EndsWith("/popup", (await harness.RunAsync(session, new GetPageUrlCommand())).Data!["url"]!.GetValue<string>());
    }

    /// <summary>BE-C13, BE-C44: a page that opens 25 popups is held at the page cap of 10; the session stays usable.</summary>
    [LiveFact]
    public async Task PopupBombStopsAtThePageCap()
    {
        await using var harness = _fixture.NewHarness();
        var session = await harness.OpenAsync("/popup");
        await harness.RunAsync(session, Click("#open-many"));
        await Task.Delay(3000);
        Assert.InRange(session.Session.PageCount, 1, 10);
        Assert.True((await harness.RunAsync(session, new GetPageUrlCommand())).IsOk);
    }

    /// <summary>Screenshot: a PNG with a valid header comes back as bytes for the runtime to store.</summary>
    [LiveFact]
    public async Task ScreenshotIsAPng()
    {
        await using var harness = _fixture.NewHarness();
        var session = await harness.OpenAsync("/form");
        var shot = await harness.RunAsync(session, new TakeScreenshotCommand(null, false, false, 10_000, LoadWait.Complete));
        Assert.True(shot.IsOk, shot.ErrorCode);
        Assert.Equal(0x89, shot.Binary![0]);
        Assert.Equal((byte)'P', shot.Binary[1]);
        var element = await harness.RunAsync(session, new TakeScreenshotCommand(SessionHarness.T("#send"), false, true, 10_000, LoadWait.None));
        Assert.True(element.IsOk, element.ErrorCode);
        Assert.Equal(0xFF, element.Binary![0]);
    }

    /// <summary>Tables: header detection, a column subset by heading and by position, and pagination by the next control.</summary>
    [LiveFact]
    public async Task ExtractTableWithHeadersColumnsAndPagination()
    {
        await using var harness = _fixture.NewHarness();
        var session = await harness.OpenAsync("/table");
        var single = await harness.RunAsync(session, new ExtractTableCommand(SessionHarness.T("#t"), Array.Empty<string>(), 100, null, 5, 10_000, LoadWait.None));
        Assert.True(single.IsOk, single.ErrorCode);
        var rows = single.Data!["records"]!.AsArray();
        Assert.Equal(10, rows.Count);
        Assert.Equal("1", rows[0]!["Id"]!.GetValue<string>());
        Assert.Equal("name1", rows[0]!["Name"]!.GetValue<string>());

        var columns = await harness.RunAsync(session, new ExtractTableCommand(SessionHarness.T("#t"), new[] { "Name", "3" }, 100, null, 5, 10_000, LoadWait.None));
        var projected = columns.Data!["records"]![0]!.AsObject();
        Assert.Equal(2, projected.Count);
        Assert.Equal("2", projected["Value"]!.GetValue<string>());

        var paged = await harness.RunAsync(session, new ExtractTableCommand(SessionHarness.T("#t"), Array.Empty<string>(), 100, SessionHarness.T("#next"), 10, 20_000, LoadWait.None));
        Assert.True(paged.IsOk, paged.ErrorCode);
        Assert.Equal(35, paged.Data!["records"]!.AsArray().Count);
        Assert.False(paged.Data["moreAvailable"]!.GetValue<bool>());
        Assert.Equal("35", paged.Data["records"]![34]!["Id"]!.GetValue<string>());
    }

    /// <summary>The page cap: pagination stops at the page limit and says more is available.</summary>
    [LiveFact]
    public async Task PaginationStopsAtThePageLimit()
    {
        await using var harness = _fixture.NewHarness();
        var session = await harness.OpenAsync("/table");
        var limited = await harness.RunAsync(session, new ExtractTableCommand(SessionHarness.T("#t"), Array.Empty<string>(), 100, SessionHarness.T("#next"), 2, 20_000, LoadWait.None));
        Assert.Equal(20, limited.Data!["records"]!.AsArray().Count);
        Assert.True(limited.Data["moreAvailable"]!.GetValue<bool>());
    }
}
