// File: SecureTextLiveTests.cs
// build-browser-engine part 2, against a REAL pinned Chromium and the local test website (no public internet): the secure text controls at the moment of typing.
//   BE-C19  SecureTextHostTests (restated for fixed protection D4, build-destination-simplification: the secret is typed only on the ORIGIN of the browser connection Active
//           revision's start URL, scheme, host and port): the start origin types; the same host on another port is refused; a login page on another host (also after a redirect), a cross-origin iframe, a sandboxed iframe, an srcdoc iframe
//           and a page that navigates away are all refused with nothing typed (the page's own input-event beacons stay at zero) and each refusal is audited;
//   BE-C20  SecureTextTargetTests: a password into a text box, textarea, contenteditable and disabled input is refused; a username into a text box is allowed, into a password input refused;
//   BE-C21  SecureTextAuditTests: the audit is written before the first input event; a failing audit means nothing typed; refusals are audited; no audit row holds the marker;
//   BE-C31  ScreenshotMaskTests: after secure typing a screenshot hides the typed fields (two different secrets give byte-identical images); failure screenshots are masked and stored;
//   BE-C33  ReadBackTests: password and secure-filled fields are never read back by get_attribute, get_text or extract_table, before or after typing;
//   BE-C30  TraceTests: tracing stops and is stored before the first secure typing, never restarts, and no trace entry holds the marker.
// Each test asserts where the value did NOT go as well as where it did.

using System.IO.Compression;
using System.Text;
using AgentPlatform.BrowserEngine.Application.Commands;
using AgentPlatform.BrowserEngine.Application.Execution;
using AgentPlatform.BrowserEngine.Application.Policy;
using AgentPlatform.BrowserEngine.Application.Sessions;
using AgentPlatform.BrowserEngine.Domain;
using AgentPlatform.BrowserEngine.Tests.Site;
using AgentPlatform.BrowserEngine.Tests.TestSupport;
using Xunit;

namespace AgentPlatform.BrowserEngine.Tests.Live;

/// <summary>Secure text against a real browser.</summary>
[Collection("browser-live")]
public sealed class SecureTextLiveTests
{
    private const string Scope = "portal-login";
    private readonly BrowserLiveFixture _fixture;

    /// <summary>Creates the class over the shared browser fixture.</summary>
    /// <param name="fixture">The fixture (site, canaries, engine).</param>
    public SecureTextLiveTests(BrowserLiveFixture fixture) => _fixture = fixture;

    private static readonly BrowserAuditContext Context = new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "node-1", Guid.NewGuid(), Guid.NewGuid());

    /// <summary>Builds a secure typing command whose callbacks write to the recording audit; the origin rule is the start-URL origin of the connection (fixed protection D4).</summary>
    private static SecureTypeCommand Secure(string selector, string value, string field, RecordingAudit audit, string startUrl = "http://allowed.test:7801/login", bool plainHttp = true, bool failAudit = false)
    {
        var approved = SecureTextOrigin.TryFromStartUrl(startUrl, out var startOrigin) ? startOrigin : null;
        return new SecureTypeCommand(
            SessionHarness.T(selector), new SecretText(value), field,
            new SecureTextContext
            {
                OriginAllowedAsync = (origin, ct) => Task.FromResult(approved is not null && string.Equals(origin, approved, StringComparison.Ordinal)),
                AllowPlainHttp = plainHttp,
                BeforeTypingAsync = (facts, ct) =>
                {
                    if (failAudit)
                    {
                        throw new InvalidOperationException("injected audit failure");
                    }

                    return audit.SecureTextUsedAsync(Context, Scope, facts, ct);
                },
                RefusedAsync = (reason, host, ct) => audit.SecureTextRefusedAsync(Context, Scope, host, reason),
            },
            10_000, LoadWait.None);
    }

    /// <summary>Waits (up to 3 s) until the test site counted at least the given number of hits of a counter, and returns the count.</summary>
    private static async Task<int> WaitForHitsAsync(BrowserTestSite site, string name, int atLeast)
    {
        for (var i = 0; i < 30 && site.Hits(name) < atLeast; i++)
        {
            await Task.Delay(100);
        }

        return site.Hits(name);
    }

    /// <summary>Waits long enough for any beacon to have arrived, then returns the hit count of a counter as text.</summary>
    private static async Task<string> QuietHitsAsync(BrowserTestSite site, string name)
    {
        await Task.Delay(700); // beacons are asynchronous; a value that landed would have beaconed by now
        return site.Hits(name).ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    // ---------------------------------------------------------------- BE-C19

    /// <summary>BE-C19 (a): the connection's start host types into a password input; the page sees the input event; the audit says which host and field.</summary>
    [LiveFact]
    public async Task AllowedStartHostTypes()
    {
        await using var harness = _fixture.NewHarness();
        var session = await harness.OpenAsync("/login");
        var before = harness.Site.Hits("input-allowed.test");

        var result = await harness.RunAsync(session, Secure("#pw", "S3cr3t-value", "password", harness.Audit));

        Assert.True(result.IsOk, result.ErrorCode);
        Assert.True(await WaitForHitsAsync(harness.Site, "input-allowed.test", before + 1) >= before + 1);
        Assert.Contains(harness.Audit.Events, e => e.Event == "secure_text.used" && e.Detail == Scope + "|allowed.test|password|0");
        Assert.Equal("{\"succeeded\":true}", result.Data!.ToJsonString());
    }

    /// <summary>BE-C19 (b), (c): a login page on a host that is not the start host is refused, also when the start host redirects there (the page may reach that host: there is no host list); nothing is typed.</summary>
    [LiveFact]
    public async Task LoginPageOffTheStartOriginIsRefusedEvenAfterARedirect()
    {
        await using var harness = _fixture.NewHarness();
        var direct = await harness.OpenAsync("/login");
        var before = harness.Site.Hits("input-login.test");
        var beforeOther = harness.Site.Hits("input-other.test");
        await harness.RunAsync(direct, new NavigateCommand("http://login.test:7801/login", LoadWait.Complete, 10_000));
        var refused = await harness.RunAsync(direct, Secure("#pw", "S3cr3t-value", "password", harness.Audit));
        Assert.Equal(BrowserErrorCodes.SecureTextHostNotAllowed, refused.ErrorCode);

        var redirected = await harness.OpenAsync("/login-redirect");
        var second = await harness.RunAsync(redirected, Secure("#pw", "S3cr3t-value", "password", harness.Audit));
        Assert.Equal(BrowserErrorCodes.SecureTextHostNotAllowed, second.ErrorCode);

        await Task.Delay(700);
        Assert.Equal(before, harness.Site.Hits("input-login.test"));
        Assert.Equal(beforeOther, harness.Site.Hits("input-other.test"));
        Assert.Equal(2, harness.Audit.Events.Count(e => e.Event == "secure_text.refused" && e.Detail.EndsWith(BrowserErrorCodes.SecureTextHostNotAllowed, StringComparison.Ordinal)));
        Assert.DoesNotContain(harness.Audit.Events, e => e.Event == "secure_text.used");
    }

    /// <summary>BE-C19 (d), (e), (f): a cross-origin iframe, a sandboxed same-URL iframe and an srcdoc iframe are refused as frames; the main-frame password input of the framing page still types.</summary>
    [LiveFact]
    public async Task FramesOfAnotherOrOpaqueOriginAreRefused()
    {
        await using var harness = _fixture.NewHarness();
        var beforeFrame = harness.Site.Hits("input-frame.test");
        var beforeAllowed = harness.Site.Hits("input-allowed.test");

        var cross = await harness.OpenAsync("/login-frame");
        Assert.Equal(BrowserErrorCodes.SecureTextFrameNotAllowed, (await harness.RunAsync(cross, Secure("frame=#x >> css=#pw", "S3cr3t-value", "password", harness.Audit))).ErrorCode);
        var sandbox = await harness.OpenAsync("/login-sandbox");
        Assert.Equal(BrowserErrorCodes.SecureTextFrameNotAllowed, (await harness.RunAsync(sandbox, Secure("frame=#x >> css=#pw", "S3cr3t-value", "password", harness.Audit))).ErrorCode);
        var srcdoc = await harness.OpenAsync("/login-srcdoc");
        Assert.Equal(BrowserErrorCodes.SecureTextFrameNotAllowed, (await harness.RunAsync(srcdoc, Secure("frame=#x >> css=#pw", "S3cr3t-value", "password", harness.Audit))).ErrorCode);

        await Task.Delay(700);
        Assert.Equal(beforeFrame, harness.Site.Hits("input-frame.test"));
        Assert.Equal(beforeAllowed, harness.Site.Hits("input-allowed.test"));
        Assert.Equal(3, harness.Audit.Events.Count(e => e.Event == "secure_text.refused" && e.Detail.EndsWith(BrowserErrorCodes.SecureTextFrameNotAllowed, StringComparison.Ordinal)));

        var same = await harness.OpenAsync("/login-same-frame");
        Assert.True((await harness.RunAsync(same, Secure("frame=#x >> css=#pw", "S3cr3t-value", "password", harness.Audit))).IsOk); // a same-origin frame is fine
    }

    /// <summary>B1: a cross-origin iframe whose script overwrites self.origin with the allowed origin is still refused: the origin comes from the browser-reported frame URL, nothing is typed, and the refusal is audited.</summary>
    [LiveFact]
    public async Task SpoofedSelfOriginInACrossOriginFrameIsRefused()
    {
        await using var harness = _fixture.NewHarness();
        var beforeFrame = harness.Site.Hits("input-frame.test");
        var beforeAllowed = harness.Site.Hits("input-allowed.test");
        var session = await harness.OpenAsync("/login-frame-spoof");

        // positive control: the frame's own script really did overwrite self.origin with the allowed origin
        var claimed = await harness.RunAsync(session, new GetTextCommand(SessionHarness.T("frame=#x >> css=#o"), false, 10_000, LoadWait.None));
        Assert.True(claimed.IsOk, claimed.ErrorCode);
        Assert.Equal("http://allowed.test:7801", claimed.Data!["text"]!.GetValue<string>());

        var result = await harness.RunAsync(session, Secure("frame=#x >> css=#pw", "S3cr3t-value", "password", harness.Audit));

        Assert.Equal(BrowserErrorCodes.SecureTextFrameNotAllowed, result.ErrorCode);
        await Task.Delay(700);
        Assert.Equal(beforeFrame, harness.Site.Hits("input-frame.test"));
        Assert.Equal(beforeAllowed, harness.Site.Hits("input-allowed.test"));
        Assert.Contains(harness.Audit.Events, e => e.Event == "secure_text.refused" && e.Detail.EndsWith(BrowserErrorCodes.SecureTextFrameNotAllowed, StringComparison.Ordinal));
        Assert.DoesNotContain(harness.Audit.Events, e => e.Event == "secure_text.used");
    }

    /// <summary>F1: a sandboxed document at an ALLOWED url (sandbox attribute, CSP sandbox on a frame, CSP sandbox on the top-level page) has an opaque origin but keeps its URL and overwrites the main-world self.origin;
    /// the origin read in an isolated world is "null", so each is refused SECURE_TEXT_FRAME_NOT_ALLOWED with zero input beacon hits and an audited refusal. Each case first proves the spoof took effect in the main world.</summary>
    /// <param name="path">The test page.</param>
    /// <param name="selector">The selector of the span the spoofing script wrote self.origin into.</param>
    /// <param name="passwordSelector">The password input.</param>
    [LiveTheory]
    [InlineData("/login-sandbox-spoof", "frame=#x >> css=#o", "frame=#x >> css=#pw")]
    [InlineData("/login-csp-frame", "frame=#x >> css=#o", "frame=#x >> css=#pw")]
    [InlineData("/login-top-csp", "css=#o", "css=#pw")]
    public async Task OpaqueOriginAtAnAllowedUrlThatSpoofsSelfOriginIsRefused(string path, string selector, string passwordSelector)
    {
        await using var harness = _fixture.NewHarness();
        var beforeAllowed = harness.Site.Hits("input-allowed.test");
        var session = await harness.OpenAsync(path);

        // positive control: the document's own script really did overwrite self.origin with the allowed origin in the main world
        var claimed = await harness.RunAsync(session, new GetTextCommand(SessionHarness.T(selector), false, 10_000, LoadWait.None));
        Assert.True(claimed.IsOk, claimed.ErrorCode);
        Assert.Equal("http://allowed.test:7801", claimed.Data!["text"]!.GetValue<string>());

        var result = await harness.RunAsync(session, Secure(passwordSelector, "S3cr3t-value", "password", harness.Audit));

        Assert.Equal(BrowserErrorCodes.SecureTextFrameNotAllowed, result.ErrorCode);
        await Task.Delay(700);
        Assert.Equal(beforeAllowed, harness.Site.Hits("input-allowed.test"));
        Assert.Contains(harness.Audit.Events, e => e.Event == "secure_text.refused" && e.Detail.EndsWith(BrowserErrorCodes.SecureTextFrameNotAllowed, StringComparison.Ordinal));
        Assert.DoesNotContain(harness.Audit.Events, e => e.Event == "secure_text.used");
    }

    /// <summary>S11: after the fill the engine checks (without reading the value) that the field is still the active element and holds as many characters as were typed; a page that moves focus or rewrites the field fails the step ACTION_FAILED and the failure is audited, with no value anywhere.</summary>
    /// <param name="path">The test page.</param>
    [LiveTheory]
    [InlineData("/login-blur")]
    [InlineData("/login-mask")]
    public async Task FillThatDidNotLandFailsAndIsAudited(string path)
    {
        const string secret = "S3cr3t-NOLAND-0123456789";
        await using var harness = _fixture.NewHarness();
        var session = await harness.OpenAsync(path);

        var result = await harness.RunAsync(session, Secure("#pw", secret, "password", harness.Audit));

        Assert.Equal(BrowserErrorCodes.ActionFailed, result.ErrorCode);
        Assert.Contains(harness.Audit.Events, e => e.Event == "secure_text.refused" && e.Detail.EndsWith(BrowserErrorCodes.ActionFailed, StringComparison.Ordinal));
        Assert.DoesNotContain(secret, harness.Audit.Text + harness.Logs.Text + _fixture.Logs.Text + (result.Data?.ToJsonString() ?? string.Empty), StringComparison.Ordinal);
    }

    /// <summary>S11 (control): a normal page passes the landing check and the step succeeds.</summary>
    [LiveFact]
    public async Task FillThatLandedSucceeds()
    {
        await using var harness = _fixture.NewHarness();
        var session = await harness.OpenAsync("/login");

        var result = await harness.RunAsync(session, Secure("#pw", "S3cr3t-LANDED-0123456789", "password", harness.Audit));

        Assert.True(result.IsOk, result.ErrorCode);
        Assert.DoesNotContain(harness.Audit.Events, e => e.Detail.EndsWith(BrowserErrorCodes.ActionFailed, StringComparison.Ordinal));
    }

    /// <summary>BE-C19 (g): a page that navigates itself away right after the element was resolved never receives the value: the fill fails or lands on the allowed page only.</summary>
    [LiveFact]
    public async Task PageNavigatingAwayNeverReceivesTheValue()
    {
        await using var harness = _fixture.NewHarness();
        var before = harness.Site.Hits("input-other.test");
        var beforeAllowed = harness.Site.Hits("input-allowed.test");
        var session = await harness.OpenAsync("/login-slow-nav");

        var result = await harness.RunAsync(session, Secure("#pw", "S3cr3t-value", "password", harness.Audit));

        await Task.Delay(1000);
        Assert.Equal(before, harness.Site.Hits("input-other.test")); // never on the page it navigated to
        var used = harness.Audit.Events.Count(e => e.Event == "secure_text.used");
        if (result.IsOk)
        {
            // typed on the allowed page before it left: its input counter went up and exactly one use was audited
            Assert.True(harness.Site.Hits("input-allowed.test") > beforeAllowed, "a successful step must have typed into the allowed page");
            Assert.Equal(1, used);
        }
        else
        {
            // the step failed: either a check refused it before the audit (no typing, no use audited), or the page left while the fill was under way (the value never reached the page it left for)
            var refusedBeforeTyping = new[] { BrowserErrorCodes.SecureTextHostNotAllowed, BrowserErrorCodes.SecureTextFrameNotAllowed, BrowserErrorCodes.SecureTextTargetNotAllowed, BrowserErrorCodes.ElementNotFound };
            var failedDuringFill = new[] { BrowserErrorCodes.ActionTimeout, BrowserErrorCodes.ActionFailed };
            Assert.True(refusedBeforeTyping.Contains(result.ErrorCode) || failedDuringFill.Contains(result.ErrorCode), "unexpected code " + result.ErrorCode);
            if (refusedBeforeTyping.Contains(result.ErrorCode))
            {
                Assert.Equal(beforeAllowed, harness.Site.Hits("input-allowed.test"));
                Assert.Equal(0, used);
            }
        }
    }

    /// <summary>BE-C19, fixed protection D4: the page is on the right host but the connection's start URL names another port, so the origins differ: refused with nothing typed and the
    /// refusal audited. The same page with the matching start URL types (control).</summary>
    [LiveFact]
    public async Task SameHostOtherPortIsRefused()
    {
        await using var harness = _fixture.NewHarness();
        var session = await harness.OpenAsync("/login");
        var before = harness.Site.Hits("input-allowed.test");

        var refused = await harness.RunAsync(session, Secure("#pw", "S3cr3t-value", "password", harness.Audit, startUrl: "http://allowed.test:7802/login"));

        Assert.Equal(BrowserErrorCodes.SecureTextHostNotAllowed, refused.ErrorCode);
        Assert.Equal(before.ToString(System.Globalization.CultureInfo.InvariantCulture), await QuietHitsAsync(harness.Site, "input-allowed.test"));
        Assert.Contains(harness.Audit.Events, e => e.Event == "secure_text.refused" && e.Detail.EndsWith(BrowserErrorCodes.SecureTextHostNotAllowed, StringComparison.Ordinal));
        Assert.DoesNotContain("secure_text.used", harness.Audit.Names);

        Assert.True((await harness.RunAsync(session, Secure("#pw", "S3cr3t-value", "password", harness.Audit))).IsOk); // control: the start-URL origin types
    }

    /// <summary>BE-C19 (h): plain http is accepted only in Development and Test (pure decision), https is always fine; another origin, an unparsable or address-literal top-level URL is refused.</summary>
    [Theory]
    [InlineData("http://allowed.test/", false, "SECURE_TEXT_HOST_NOT_ALLOWED")]
    [InlineData("http://allowed.test/", true, null)]
    [InlineData("https://allowed.test/", false, null)]
    [InlineData("https://other.test/", false, "SECURE_TEXT_HOST_NOT_ALLOWED")]
    [InlineData("https://127.0.0.1/", false, "SECURE_TEXT_HOST_NOT_ALLOWED")]
    [InlineData("about:blank", true, "SECURE_TEXT_HOST_NOT_ALLOWED")]
    public void HostAndSchemeDecision(string url, bool plainHttp, string? expected)
    {
        var origin = url.StartsWith("http", StringComparison.Ordinal) && BrowserUrlNormaliser.TryNormaliseUrl(url, out var n) ? SecureTextGuard.OriginOf(n) : "null";
        var facts = new SecureTextPageFacts(url, new[] { origin }, origin, "input", "password", false, false, false);
        var approved = url.StartsWith("https", StringComparison.Ordinal) ? "https://allowed.test" : "http://allowed.test";
        Assert.Equal(expected, SecureTextGuard.Decide(facts, "password", o => o == approved, plainHttp, out _));
    }

    // ---------------------------------------------------------------- BE-C20

    /// <summary>BE-C20: a password goes only into a password input; a username only into a text-like input; textarea, contenteditable, disabled and wrong-type fields are refused, nothing typed.</summary>
    [LiveFact]
    public async Task TargetKindsAreRestricted()
    {
        await using var harness = _fixture.NewHarness();
        var session = await harness.OpenAsync("/login");
        var before = harness.Site.Hits("input-allowed.test");

        foreach (var selector in new[] { "#search", "#ta", "#ce", "#off" })
        {
            Assert.Equal(BrowserErrorCodes.SecureTextTargetNotAllowed, (await harness.RunAsync(session, Secure(selector, "S3cr3t-value", "password", harness.Audit))).ErrorCode);
        }

        Assert.Equal(BrowserErrorCodes.SecureTextTargetNotAllowed, (await harness.RunAsync(session, Secure("#pw", "S3cr3t-value", "username", harness.Audit))).ErrorCode);
        await Task.Delay(700);
        Assert.Equal(before, harness.Site.Hits("input-allowed.test"));
        Assert.True((await harness.RunAsync(session, Secure("#user", "alice@example.test", "username", harness.Audit))).IsOk);
        Assert.True(await WaitForHitsAsync(harness.Site, "input-allowed.test", before + 1) >= before + 1);
    }

    // ---------------------------------------------------------------- BE-C21

    /// <summary>BE-C21: the audit record is written BEFORE the first input event reaches the page.</summary>
    [LiveFact]
    public async Task UsedIsWrittenBeforeTyping()
    {
        await using var harness = _fixture.NewHarness();
        var session = await harness.OpenAsync("/login");
        var started = DateTime.UtcNow;
        var before = harness.Site.Hits("input-allowed.test");

        Assert.True((await harness.RunAsync(session, Secure("#pw", "S3cr3t-value", "password", harness.Audit))).IsOk);
        await WaitForHitsAsync(harness.Site, "input-allowed.test", before + 1);

        var audited = harness.Audit.Events.Single(e => e.Event == "secure_text.used").Utc;
        var firstInput = harness.Site.FirstHitAfter("input-allowed.test", started);
        Assert.NotNull(firstInput);
        Assert.True(audited <= firstInput!.Value, "the audit must precede the first input event");
    }

    /// <summary>BE-C21: when the required audit cannot be written nothing is typed and the step fails BROWSER_AUDIT_FAILED.</summary>
    [LiveFact]
    public async Task AuditFailureMeansNothingTyped()
    {
        await using var harness = _fixture.NewHarness();
        var session = await harness.OpenAsync("/login");
        var before = harness.Site.Hits("input-allowed.test");

        var result = await harness.RunAsync(session, Secure("#pw", "S3cr3t-value", "password", harness.Audit, failAudit: true));

        Assert.Equal(BrowserErrorCodes.AuditFailed, result.ErrorCode);
        await Task.Delay(700);
        Assert.Equal(before, harness.Site.Hits("input-allowed.test"));
        Assert.DoesNotContain("S3cr3t-value", harness.Logs.Text + harness.Audit.Text, StringComparison.Ordinal);
    }

    // ---------------------------------------------------------------- BE-C33

    /// <summary>BE-C33: password inputs and fields that received a secure value are never read back, before or after typing; a table cell holding a password input is blank in extract_table; no output holds the marker.</summary>
    [LiveFact]
    public async Task CannotReadSecureFields()
    {
        const string marker = "BEMARK-READBACK-0123456789ABC";
        const string userMarker = "BEUSER-READBACK-0123456789ABC";
        await using var harness = _fixture.NewHarness();
        var session = await harness.OpenAsync("/login");

        Assert.Equal(BrowserErrorCodes.ReadBackRefused, (await harness.RunAsync(session, new GetAttributeCommand(SessionHarness.T("#pw"), "value", 10_000, LoadWait.None))).ErrorCode); // even before any typing
        Assert.True((await harness.RunAsync(session, Secure("#pw", marker, "password", harness.Audit))).IsOk);
        Assert.True((await harness.RunAsync(session, Secure("#user", userMarker, "username", harness.Audit))).IsOk);

        var outputs = new List<string>();
        foreach (var command in new BrowserCommand[]
        {
            new GetAttributeCommand(SessionHarness.T("#pw"), "value", 10_000, LoadWait.None),
            new GetAttributeCommand(SessionHarness.T("#pw"), "defaultValue", 10_000, LoadWait.None),
            new GetAttributeCommand(SessionHarness.T("#user"), "value", 10_000, LoadWait.None),
            new GetTextCommand(SessionHarness.T("#pw"), false, 10_000, LoadWait.None),
            new GetTextCommand(SessionHarness.T("#user"), true, 10_000, LoadWait.None),
        })
        {
            var read = await harness.RunAsync(session, command);
            Assert.Equal(BrowserErrorCodes.ReadBackRefused, read.ErrorCode);
            outputs.Add(read.Data?.ToJsonString() ?? string.Empty);
        }

        var table = await harness.RunAsync(session, new ExtractTableCommand(SessionHarness.T("#creds"), Array.Empty<string>(), 10, null, 1, 10_000, LoadWait.None));
        Assert.True(table.IsOk, table.ErrorCode);
        outputs.Add(table.Data!.ToJsonString());
        Assert.All(outputs, o => Assert.DoesNotContain(marker, o, StringComparison.Ordinal));
        Assert.All(outputs, o => Assert.DoesNotContain(userMarker, o, StringComparison.Ordinal));
        Assert.DoesNotContain(marker, harness.Logs.Text + harness.Audit.Text, StringComparison.Ordinal);
    }

    // ---------------------------------------------------------------- BE-C31

    /// <summary>BE-C31: after secure typing a screenshot hides the typed fields: two sessions typing DIFFERENT secrets and usernames produce byte-identical images, and a screenshot of a secure element itself is refused.</summary>
    [LiveFact]
    public async Task SecureFieldsMasked()
    {
        await using var harness = _fixture.NewHarness();
        var images = new List<byte[]>();
        foreach (var (secret, user) in new[] { ("S3cr3t-AAAAAAAA", "alice-visible-marker"), ("S3cr3t-BBBBBBBBBBBB", "bob-different-marker") })
        {
            var session = await harness.OpenAsync("/login");
            Assert.True((await harness.RunAsync(session, Secure("#pw", secret, "password", harness.Audit))).IsOk);
            Assert.True((await harness.RunAsync(session, Secure("#user", user, "username", harness.Audit))).IsOk);
            var shot = await harness.RunAsync(session, new TakeScreenshotCommand(null, false, false, 15_000, LoadWait.None));
            Assert.True(shot.IsOk, shot.ErrorCode);
            images.Add(shot.Binary!);
            Assert.Equal(BrowserErrorCodes.ReadBackRefused, (await harness.RunAsync(session, new TakeScreenshotCommand(SessionHarness.T("#user"), false, false, 15_000, LoadWait.None))).ErrorCode);
        }

        Assert.Equal(images[0], images[1]);
    }

    /// <summary>BE-C32, BE-C31: a failure screenshot is taken by default, masked, stored in the run's scope through the store function, and its id is in the failure data; two sessions with DIFFERENT secrets give byte-identical failure images.</summary>
    [LiveFact]
    public async Task FailureScreenshotIsStoredMasked()
    {
        await using var harness = _fixture.NewHarness();
        var images = new List<byte[]>();
        foreach (var secret in new[] { "S3cr3t-FAILSHOT-AAAA", "Other-secret-BBBBBBBBBBBB" })
        {
            var stored = new List<(BrowserArtifactKind Kind, byte[] Content)>();
            var hooks = new BrowserSessionHooks
            {
                Evidence = new BrowserEvidenceSettings(),
                StoreArtifact = (kind, bytes, ct) =>
                {
                    stored.Add((kind, bytes));
                    return Task.FromResult(new BrowserEvidenceResult(Guid.NewGuid(), null));
                },
            };
            var session = await harness.OpenAsync("/login", hooks: hooks);
            Assert.True((await harness.RunAsync(session, Secure("#pw", secret, "password", harness.Audit))).IsOk);

            var failed = await harness.RunAsync(session, new ClickCommand(SessionHarness.T("#does-not-exist"), false, "left", Array.Empty<string>(), 800, LoadWait.None));

            Assert.False(failed.IsOk);
            var evidence = Assert.Single(failed.Data!["evidence"]!.AsArray());
            Assert.True(Guid.TryParse(evidence!.GetValue<string>(), out _));
            var image = Assert.Single(stored.Where(s => s.Kind == BrowserArtifactKind.Png)).Content;
            Assert.True(image.Length > 100 && image[0] == 0x89 && image[1] == 0x50);
            images.Add(image);
        }

        Assert.Equal(images[0], images[1]); // the typed value is masked: nothing of it is in the picture

        // with screenshotOnFailure off in the revision nothing is recorded
        var quiet = await harness.OpenAsync("/login", hooks: new BrowserSessionHooks { Evidence = new BrowserEvidenceSettings(false, false, false), StoreArtifact = (k, b, c) => Task.FromResult(new BrowserEvidenceResult(Guid.NewGuid(), null)) });
        var none = await harness.RunAsync(quiet, new ClickCommand(SessionHarness.T("#does-not-exist"), false, "left", Array.Empty<string>(), 800, LoadWait.None));
        Assert.False(none.IsOk);
        Assert.Null(none.Data?["evidence"]);
    }

    /// <summary>S14: with screenshotPerStep on, the SUCCESSFUL secure type_into step carries an evidence id, and the per-step image of two sessions typing different secrets is byte-identical (the typed field is masked).</summary>
    [LiveFact]
    public async Task PerStepScreenshotAfterSecureTypingIsMasked()
    {
        await using var harness = _fixture.NewHarness();
        var images = new List<byte[]>();
        foreach (var secret in new[] { "S3cr3t-STEP-AAAAAAAA", "Different-STEP-BBBBBBBBBB" })
        {
            var stored = new List<(BrowserArtifactKind Kind, byte[] Content)>();
            var hooks = new BrowserSessionHooks
            {
                Evidence = new BrowserEvidenceSettings(false, true, false),
                StoreArtifact = (kind, bytes, ct) =>
                {
                    stored.Add((kind, bytes));
                    return Task.FromResult(new BrowserEvidenceResult(Guid.NewGuid(), null));
                },
            };
            var session = await harness.OpenAsync("/login", hooks: hooks);
            var before = stored.Count;

            var result = await harness.RunAsync(session, Secure("#pw", secret, "password", harness.Audit));

            Assert.True(result.IsOk, result.ErrorCode);
            var evidence = Assert.Single(result.Data!["evidence"]!.AsArray());
            Assert.True(Guid.TryParse(evidence!.GetValue<string>(), out _));
            var step = Assert.Single(stored.Skip(before));
            Assert.Equal(BrowserArtifactKind.Png, step.Kind);
            images.Add(step.Content);
        }

        Assert.Equal(images[0], images[1]);
    }

    /// <summary>BE-C31: when the mask cannot be built the failure screenshot is SKIPPED (screenshotSkipped, nothing stored) and an explicit take_screenshot fails; there is no unmasked fallback.</summary>
    [LiveFact]
    public async Task MaskFailureSkipsScreenshot()
    {
        await using var harness = _fixture.NewHarness();
        var stored = new List<(BrowserArtifactKind Kind, byte[] Content)>();
        var hooks = new BrowserSessionHooks
        {
            Evidence = new BrowserEvidenceSettings(),
            StoreArtifact = (kind, bytes, ct) =>
            {
                stored.Add((kind, bytes));
                return Task.FromResult(new BrowserEvidenceResult(Guid.NewGuid(), null));
            },
        };
        var session = await harness.OpenAsync("/login", hooks: hooks);
        Assert.True((await harness.RunAsync(session, Secure("#pw", "S3cr3t-MASKFAIL", "password", harness.Audit))).IsOk);
        var sessionType = typeof(AgentPlatform.BrowserEngine.Playwright.PlaywrightBrowserEngine).Assembly.GetType("AgentPlatform.BrowserEngine.Playwright.PlaywrightBrowserSession")!;
        var switchProperty = sessionType.GetProperty("BeforeMaskForTests", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
        switchProperty.SetValue(null, (Action)(() => throw new Microsoft.Playwright.PlaywrightException("injected mask failure")));
        try
        {
            var failed = await harness.RunAsync(session, new ClickCommand(SessionHarness.T("#does-not-exist"), false, "left", Array.Empty<string>(), 800, LoadWait.None));
            var shot = await harness.RunAsync(session, new TakeScreenshotCommand(null, false, false, 5_000, LoadWait.None));

            Assert.False(failed.IsOk);
            Assert.True(failed.Data!["screenshotSkipped"]!.GetValue<bool>());
            Assert.Null(failed.Data["evidence"]);
            Assert.Empty(stored);
            Assert.Equal(BrowserErrorCodes.ScreenshotFailed, shot.ErrorCode);
        }
        finally
        {
            switchProperty.SetValue(null, null);
        }
    }

    // ---------------------------------------------------------------- BE-C30

    /// <summary>S21: the trace is stopped and stored before the audit, so even a secure step that then fails (the audit cannot be written) carries the trace artifact id as traceRef.</summary>
    [LiveFact]
    public async Task TraceRefIsReportedWhenTheSecureStepFails()
    {
        await using var harness = _fixture.NewHarness();
        Guid? traceId = null;
        var hooks = new BrowserSessionHooks
        {
            Evidence = new BrowserEvidenceSettings(false, false, true),
            StoreArtifact = (kind, bytes, ct) =>
            {
                var id = Guid.NewGuid();
                if (kind == BrowserArtifactKind.TraceZip)
                {
                    traceId = id;
                }

                return Task.FromResult(new BrowserEvidenceResult(id, null));
            },
        };
        var session = await harness.OpenAsync("/login", hooks: hooks);

        var result = await harness.RunAsync(session, Secure("#pw", "S3cr3t-TRACEFAIL-0123456789", "password", harness.Audit, failAudit: true));

        Assert.Equal(BrowserErrorCodes.AuditFailed, result.ErrorCode);
        Assert.NotNull(traceId);
        Assert.Equal(traceId!.Value.ToString("D"), result.Data!["traceRef"]!.GetValue<string>());
    }

    /// <summary>BE-C30: with the trace on, the chunk is stopped and stored before the first secure typing and never restarts; no entry of the stored trace holds the marker, and nothing is stored after the typing.</summary>
    [LiveFact]
    public async Task SecureTypingEndsTracing()
    {
        const string marker = "BEMARK-TRACE-0123456789ABCDEF";
        await using var harness = _fixture.NewHarness();
        var stored = new List<(BrowserArtifactKind Kind, byte[] Content)>();
        var traceIds = new List<Guid>();
        var hooks = new BrowserSessionHooks
        {
            Evidence = new BrowserEvidenceSettings(false, false, true),
            StoreArtifact = (kind, bytes, ct) =>
            {
                stored.Add((kind, bytes));
                var id = Guid.NewGuid();
                if (kind == BrowserArtifactKind.TraceZip)
                {
                    traceIds.Add(id);
                }

                return Task.FromResult(new BrowserEvidenceResult(id, null));
            },
        };
        var session = await harness.OpenAsync("/login", hooks: hooks);
        await harness.RunAsync(session, new NavigateCommand("http://allowed.test:7801/blank", LoadWait.Complete, 10_000));
        await harness.RunAsync(session, new NavigateCommand("http://allowed.test:7801/login", LoadWait.Complete, 10_000));
        Assert.Empty(stored);

        var typed = await harness.RunAsync(session, Secure("#pw", marker, "password", harness.Audit));
        Assert.True(typed.IsOk);
        var traces = stored.Where(s => s.Kind == BrowserArtifactKind.TraceZip).ToList();
        Assert.Single(traces);
        Assert.Equal(traceIds.Single().ToString("D"), typed.Data!["traceRef"]!.GetValue<string>()); // S21: the step that ended the tracing carries the trace artifact id

        await harness.RunAsync(session, new ClickCommand(SessionHarness.T("#go"), false, "left", Array.Empty<string>(), 5_000, LoadWait.None));
        await harness.RunAsync(session, new NavigateCommand("http://allowed.test:7801/blank", LoadWait.Complete, 10_000));
        await harness.Service.CloseAsync(session.Handle, "explicit");
        Assert.Single(stored.Where(s => s.Kind == BrowserArtifactKind.TraceZip)); // nothing after the typing

        using var zip = new ZipArchive(new MemoryStream(traces[0].Content));
        Assert.NotEmpty(zip.Entries);
        var needles = new[] { marker, Convert.ToBase64String(Encoding.UTF8.GetBytes(marker)), Uri.EscapeDataString(marker) };
        foreach (var entry in zip.Entries)
        {
            await using var stream = entry.Open();
            using var memory = new MemoryStream();
            await stream.CopyToAsync(memory);
            var text = Encoding.UTF8.GetString(memory.ToArray());
            Assert.All(needles, needle => Assert.DoesNotContain(needle, text, StringComparison.Ordinal));
        }
    }
}
