// File: ArgumentAndSessionUnitTests.cs
// [UNIT] tests of argument binding, the selector grammar, the session registry, the capacity limiter, the error codes and the launch profile. No browser.
//   * BE-C16: a handle is bound to tenant, project, run and connection and every miss is identical; handles are unique and 128-bit.
//   * BE-C17: only BROWSER_BUSY is retryable; every code has fixed text.
//   * BE-C18, BE-C28: secureTextRef only from the tool (a Credential asset; the retired scope shape is SECURE_TEXT_ASSET_REQUIRED), never from the model, only on type_into.
//   * BE-C13: attachIfRunning refused; edge and firefox BROWSER_NOT_SUPPORTED; BE-C45 no channel.
//   * BE-C50: image, anchor and fuzzy targets refused TARGET_KIND_NOT_SUPPORTED.
//   * BE-C03, BE-C04, BE-C10, BE-C14, BE-C39, BE-C40: the launch profile is constant and safe.

using System.Reflection;
using System.Text.Json.Nodes;
using AgentPlatform.BrowserEngine.Application.Commands;
using AgentPlatform.BrowserEngine.Application.Execution;
using AgentPlatform.BrowserEngine.Application.Network;
using AgentPlatform.BrowserEngine.Application.Policy;
using AgentPlatform.BrowserEngine.Application.Sessions;
using AgentPlatform.BrowserEngine.Domain;
using AgentPlatform.BrowserEngine.Playwright;
using Microsoft.Playwright;
using Xunit;

namespace AgentPlatform.BrowserEngine.Tests.Unit;

/// <summary>Argument binding, registry, limits, codes and launch profile.</summary>
public sealed class ArgumentAndSessionUnitTests
{
    private const string Target = "{\"strictSelector\":\"#a\"}";

    /// <summary>Binds an operation's arguments the way the runtime does.</summary>
    private static BoundBrowserCall Bind(string op, string json, string? fixedJson = null) => BrowserArgumentBinder.Bind(op, json, fixedJson, 30_000, 30_000);

    /// <summary>BE-C18, BE-C28 (asset model): a model argument carrying secureTextRef (asset or scope shape) is refused by every operation, type_into included, as invalid_arguments, before anything is merged or leased.</summary>
    [Fact]
    public void ModelCannotSupplySecureTextRef()
    {
        foreach (var secure in new[] { "\"secureTextRef\":{\"credentialAsset\":\"x\"}", "\"secureTextRef\":{\"credentialScope\":\"x\"}" })
        {
            Assert.Equal(BrowserErrorCodes.InvalidArguments, Bind("type_into", "{\"target\":" + Target + "," + secure + "}").ErrorCode);
            Assert.Equal(BrowserErrorCodes.InvalidArguments, Bind("type_into", "{\"target\":" + Target + "," + secure + "}", "{\"secureTextRef\":{\"credentialAsset\":\"fixed\"}}").ErrorCode); // cannot override the fixed asset either
            foreach (var op in new[] { "set_text", "click", "send_hotkey", "select_item", "handle_dialog", "navigate_to_url", "get_text" })
            {
                Assert.Equal(BrowserErrorCodes.InvalidArguments, Bind(op, "{\"target\":" + Target + ",\"text\":\"x\",\"keys\":[\"a\"],\"action\":\"accept\",\"url\":\"https://a\"," + secure + "}").ErrorCode);
            }
        }
    }

    /// <summary>BE-C18, BE-C28 (asset model): a tool-fixed secureTextRef binds to a secure request on type_into only (Credential asset and field, no literal text beside it); the retired
    /// credentialScope shape is SECURE_TEXT_ASSET_REQUIRED (never mapped); every other operation refuses it.</summary>
    [Fact]
    public void FixedSecureTextRefBindsOnlyOnTypeInto()
    {
        var bound = Bind("type_into", "{\"target\":" + Target + "}", "{\"secureTextRef\":{\"credentialAsset\":\"Portal login\",\"field\":\"username\"}}");
        Assert.True(bound.IsOk);
        Assert.Equal(("Portal login", "username"), (bound.Secure!.CredentialAsset, bound.Secure.Field));
        Assert.Equal("password", Bind("type_into", "{\"target\":" + Target + "}", "{\"secureTextRef\":{\"credentialAsset\":\"x\"}}").Secure!.Field);
        Assert.Equal(BrowserErrorCodes.SecureTextAssetRequired, Bind("type_into", "{\"target\":" + Target + "}", "{\"secureTextRef\":{\"credentialScope\":\"x\"}}").ErrorCode);
        Assert.Equal(BrowserErrorCodes.SecureTextAssetRequired, Bind("type_into", "{\"target\":" + Target + "}", "{\"secureTextRef\":{\"credentialScope\":\"x\",\"credentialAsset\":\"y\"}}").ErrorCode);
        Assert.Equal(BrowserErrorCodes.SecureTextAssetRequired, Bind("type_into", "{\"target\":" + Target + "}", "{\"secureTextRef\":{\"credentialAsset\":\"  \"}}").ErrorCode);
        Assert.Equal(BrowserErrorCodes.SecureTextAssetRequired, Bind("type_into", "{\"target\":" + Target + "}", "{\"secureTextRef\":{\"credentialAsset\":\"" + new string('a', 201) + "\"}}").ErrorCode);
        Assert.Equal(BrowserErrorCodes.InvalidArguments, Bind("type_into", "{\"target\":" + Target + ",\"text\":\"plain\"}", "{\"secureTextRef\":{\"credentialAsset\":\"x\"}}").ErrorCode);
        Assert.Equal(BrowserErrorCodes.InvalidArguments, Bind("type_into", "{\"target\":" + Target + "}", "{\"secureTextRef\":{\"credentialAsset\":\"x\",\"extra\":1}}").ErrorCode);
        Assert.Equal(BrowserErrorCodes.InvalidArguments, Bind("type_into", "{\"target\":" + Target + "}", "{\"secureTextRef\":{\"credentialAsset\":\"x\",\"field\":\"token\"}}").ErrorCode);
        Assert.Equal(BrowserErrorCodes.InvalidArguments, Bind("click", "{\"target\":" + Target + "}", "{\"sessionId\":\"bs_x\"}").ErrorCode); // a handle cannot be fixed by an author
        Assert.Equal(BrowserErrorCodes.InvalidArguments, Bind("set_text", "{\"target\":" + Target + "}", "{\"secureTextRef\":{\"credentialAsset\":\"x\"}}").ErrorCode);
    }

    /// <summary>Fixed parameters win over the model's arguments.</summary>
    [Fact]
    public void FixedParametersWin()
    {
        var bound = Bind("set_text", "{\"target\":" + Target + ",\"text\":\"model\"}", "{\"text\":\"fixed\"}");
        Assert.True(bound.IsOk);
        Assert.Equal("fixed", ((SetTextCommand)bound.Command!).Text);
    }

    /// <summary>BE-C13, BE-C45: attachIfRunning is refused; edge and firefox are not supported; chrome opens Chromium; incognito has no effect.</summary>
    [Fact]
    public void AttachIfRunningRefused()
    {
        Assert.Equal(BrowserErrorCodes.AttachNotSupported, Bind("open_browser", "{\"url\":\"https://a.example.com\",\"attachIfRunning\":true}").ErrorCode);
        Assert.Equal(BrowserErrorCodes.BrowserNotSupported, Bind("open_browser", "{\"url\":\"https://a.example.com\",\"browser\":\"edge\"}").ErrorCode);
        Assert.Equal(BrowserErrorCodes.BrowserNotSupported, Bind("open_browser", "{\"url\":\"https://a.example.com\",\"browser\":\"firefox\"}").ErrorCode);
        Assert.Equal(BrowserErrorCodes.InvalidArguments, Bind("open_browser", "{\"url\":\"https://a.example.com\",\"browser\":\"opera\"}").ErrorCode);
        var ok = Bind("open_browser", "{\"url\":\"https://a.example.com\",\"browser\":\"chrome\",\"incognito\":true,\"closeOnFinish\":true}");
        Assert.True(ok.IsOk);
        Assert.Equal(BrowserKind.Chromium, ok.Open!.Kind);
        Assert.True(ok.Open.CloseOnFinish);
    }

    /// <summary>Owner 2026-11-25: open_browser without a url (or with an empty one) is accepted; the runtime opens the connection's start page.</summary>
    [Fact]
    public void OpenBrowserWithoutUrlIsAccepted()
    {
        Assert.True(Bind("open_browser", "{}").IsOk);
        Assert.True(Bind("open_browser", "{\"url\":\"\"}").IsOk);
    }

    /// <summary>Owner 2026-11-25: an empty or relative address resolves against the start URL; absolute addresses (any scheme) stay as sent for the navigation rules to judge.</summary>
    [Theory]
    [InlineData("", "http://localhost:6620/", "http://localhost:6620/")]
    [InlineData("/", "http://localhost:6620/portal/", "http://localhost:6620/")]
    [InlineData("/invoices?page=2", "http://localhost:6620/", "http://localhost:6620/invoices?page=2")]
    [InlineData("invoices", "https://portal.example.com/app/", "https://portal.example.com/app/invoices")]
    [InlineData("about:blank", "http://localhost:6620/", "about:blank")]
    [InlineData("https://other.example.com/x", "http://localhost:6620/", "https://other.example.com/x")]
    public void StartUrlResolverResolvesEmptyAndRelative(string sent, string start, string expected)
    {
        Assert.Equal(expected, StartUrlResolver.Resolve(sent, start));
        Assert.Equal(sent == "" || !sent.Contains(':'), StartUrlResolver.IsRelative(sent));
    }

    /// <summary>BE-C50: only strictSelector exists; fuzzy, anchor and image are TARGET_KIND_NOT_SUPPORTED, and a selector engine prefix is refused.</summary>
    [Theory]
    [InlineData("{\"fuzzySelector\":\"x\"}", BrowserErrorCodes.TargetKindNotSupported)]
    [InlineData("{\"anchor\":{\"anchorSelector\":\"#a\",\"offset\":{\"x\":1,\"y\":1}}}", BrowserErrorCodes.TargetKindNotSupported)]
    [InlineData("{\"image\":{\"imageRef\":\"x\"}}", BrowserErrorCodes.TargetKindNotSupported)]
    [InlineData("{\"strictSelector\":\"xpath=//div\"}", BrowserErrorCodes.InvalidArguments)]
    [InlineData("{\"strictSelector\":\"//div\"}", BrowserErrorCodes.InvalidArguments)]
    [InlineData("{\"strictSelector\":\"js=1\"}", BrowserErrorCodes.InvalidArguments)]
    [InlineData("{\"strictSelector\":\"internal:role=button\"}", BrowserErrorCodes.InvalidArguments)]
    [InlineData("{\"strictSelector\":\"\"}", BrowserErrorCodes.InvalidArguments)]
    [InlineData("{\"strictSelector\":\"#a\",\"extra\":1}", BrowserErrorCodes.InvalidArguments)]
    [InlineData("{}", BrowserErrorCodes.InvalidArguments)]
    public void TargetKindsAndEngines(string target, string code) => Assert.Equal(code, Bind("click", "{\"target\":" + target + "}").ErrorCode);

    /// <summary>Unknown keys, wrong types, planned operations, secrets in the wrong place and oversized input are refused before any browser exists.</summary>
    [Fact]
    public void BindingRefusals()
    {
        Assert.Equal(BrowserErrorCodes.InvalidArguments, Bind("click", "{\"target\":" + Target + ",\"unknown\":1}").ErrorCode);
        Assert.Equal(BrowserErrorCodes.InvalidArguments, Bind("click", "[1]").ErrorCode);
        Assert.Equal(BrowserErrorCodes.InvalidArguments, Bind("click", "{bad").ErrorCode);
        Assert.Equal(BrowserErrorCodes.InvalidArguments, Bind("click", "{\"target\":" + Target + ",\"clickType\":\"down\"}").ErrorCode);
        Assert.Equal(BrowserErrorCodes.InvalidArguments, Bind("get_text", "{\"target\":" + Target + ",\"method\":\"ocr\"}").ErrorCode);
        Assert.Equal(BrowserErrorCodes.InvalidArguments, Bind("type_into", "{\"target\":" + Target + ",\"text\":\"x\",\"inputMode\":\"hardware\"}").ErrorCode);
        Assert.Equal(BrowserErrorCodes.InvalidArguments, Bind("set_text", "{\"target\":" + Target + "}").ErrorCode);
        Assert.Equal(BrowserErrorCodes.InvalidArguments, Bind("select_item", "{\"target\":" + Target + "}").ErrorCode);
        Assert.Equal(BrowserErrorCodes.InvalidArguments, Bind("get_attribute", "{\"target\":" + Target + ",\"attribute\":\"on click\"}").ErrorCode);
        Assert.True(Bind("upload_file", "{\"fileRefs\":[\"x\"]}").Upload is not null); // binding keeps the text; the resolver refuses anything that is not an artifact id of the run
        Assert.Equal(BrowserErrorCodes.InvalidArguments, Bind("upload_file", "{\"fileRefs\":[]}").ErrorCode);
        Assert.Equal(BrowserErrorCodes.InvalidArguments, Bind("click", "{\"sessionId\":5,\"target\":" + Target + "}").ErrorCode);
        Assert.Equal(BrowserErrorCodes.InvalidArguments, Bind("click", "{\"target\":" + Target + ",\"pad\":\"" + new string('x', 70_000) + "\"}").ErrorCode);
        foreach (var planned in BrowserConstants.PlannedOperationKeys)
        {
            Assert.Equal(BrowserErrorCodes.OperationNotAvailable, Bind(planned, "{}").ErrorCode);
        }
    }

    /// <summary>Times are clamped to the maximum; the session id is taken out of the arguments; the table cap is 1,000.</summary>
    [Fact]
    public void BindingClampsAndExtracts()
    {
        var click = Bind("click", "{\"sessionId\":\"bs_abc\",\"target\":" + Target + ",\"timeoutMs\":600000,\"waitForPageLoad\":\"none\"}");
        Assert.Equal("bs_abc", click.SessionId);
        Assert.Equal(30_000, click.Command!.TimeoutMs);
        Assert.Equal(LoadWait.None, ((ClickCommand)click.Command).Wait);
        var table = Bind("extract_table", "{\"target\":" + Target + ",\"maxRows\":100000,\"pagination\":{\"nextButton\":{\"strictSelector\":\"#next\"},\"maxPages\":500}}");
        var command = (ExtractTableCommand)table.Command!;
        Assert.Equal(1000, command.MaxRows);
        Assert.Equal(50, command.MaxPages);
        Assert.NotNull(command.NextButton);
    }

    /// <summary>The selector grammar: CSS, text, role with name, test id, frame chains; engine prefixes and malformed roles are refused.</summary>
    [Theory]
    [InlineData("#a", true)]
    [InlineData("css=div > p.x", true)]
    [InlineData("input[type=text]", true)]
    [InlineData("text=Send", true)]
    [InlineData("role=button[name=\"Save\"]", true)]
    [InlineData("role=button", true)]
    [InlineData("testid=send-button", true)]
    [InlineData("frame=iframe#x >> #field", true)]
    [InlineData("frame=iframe#x >> frame=iframe#y >> text=Go", true)]
    [InlineData("role=notarole", false)]
    [InlineData("role=button[name=Save]", false)]
    [InlineData("frame=iframe >> frame=iframe >> frame=iframe >> frame=iframe >> frame=iframe >> #a", false)]
    [InlineData("#a >> #b", false)]
    [InlineData("xpath=//a", false)]
    [InlineData("id=a", false)]
    [InlineData("data-testid=a", false)]
    [InlineData("text=", false)]
    [InlineData("testid=a b", false)]
    public void SelectorGrammar(string selector, bool accepted) => Assert.Equal(accepted, BrowserTargetParser.TryParse(selector, out _));

    /// <summary>Builds a registry entry for a binding with a fake session.</summary>
    private static BrowserSessionEntry Entry(BrowserSessionBinding binding, string? handle = null) =>
        new(handle ?? BrowserSessionRegistry.NewHandle(), binding, Guid.NewGuid(), "n", BrowserSessionMode.PerRun, new FakeSessionStub(), "p", () => Task.CompletedTask, new EgressObserver(), DateTime.UtcNow);

    private sealed class FakeSessionStub : IBrowserSession
    {
        public int PageCount => 0;

        /// <summary>Answers every command with success.</summary>
        public Task<BrowserCommandResult> ExecuteAsync(BrowserCommand command, CancellationToken cancellationToken) => throw new NotSupportedException();

        /// <summary>Closes nothing.</summary>
        public Task CloseAsync() => Task.CompletedTask;

        /// <summary>Disposes nothing.</summary>
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    /// <summary>BE-C16: another tenant, project, run, connection and a random handle all miss; only the exact context hits.</summary>
    [Fact]
    public void HandleIsBoundToContext()
    {
        var registry = new BrowserSessionRegistry();
        var binding = new BrowserSessionBinding(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var entry = Entry(binding);
        registry.Add(entry);
        Assert.True(registry.TryGet(entry.Handle, binding, out var found));
        Assert.Same(entry, found);
        foreach (var other in new[]
        {
            binding with { TenantId = Guid.NewGuid() }, binding with { ProjectId = Guid.NewGuid() }, binding with { RunId = Guid.NewGuid() }, binding with { ConnectionId = Guid.NewGuid() },
        })
        {
            Assert.False(registry.TryGet(entry.Handle, other, out _));
        }

        Assert.False(registry.TryGet(BrowserSessionRegistry.NewHandle(), binding, out _));
        Assert.False(registry.TryGet(null, binding, out _));
        Assert.False(registry.TryGet(new string('x', 200), binding, out _));
        Assert.Equal(8, entry.LogLabel.Length);
    }

    /// <summary>BE-C16: 100,000 handles are unique, and each is "bs_" plus 22 base64url characters.</summary>
    [Fact]
    public void HandlesAreUnique()
    {
        var handles = Enumerable.Range(0, 100_000).Select(_ => BrowserSessionRegistry.NewHandle()).ToList();
        Assert.Equal(handles.Count, handles.Distinct().Count());
        Assert.All(handles, h =>
        {
            Assert.StartsWith("bs_", h);
            Assert.Equal(22, h.Length - 3);
            Assert.Matches("^bs_[A-Za-z0-9_-]{22}$", h);
        });
    }

    /// <summary>BE-C42: idle and lifetime expiry are found by the registry.</summary>
    [Fact]
    public void ExpiryIsFound()
    {
        var registry = new BrowserSessionRegistry();
        var binding = new BrowserSessionBinding(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var entry = Entry(binding);
        registry.Add(entry);
        var now = entry.OpenedUtc;
        Assert.Empty(registry.Expired(now.AddSeconds(5), TimeSpan.FromSeconds(10), TimeSpan.FromMinutes(5)));
        Assert.Equal("idle", registry.Expired(now.AddSeconds(11), TimeSpan.FromSeconds(10), TimeSpan.FromMinutes(5)).Single().Reason);
        entry.LastUsedUtc = now.AddMinutes(5);
        Assert.Equal("lifetime", registry.Expired(now.AddMinutes(5), TimeSpan.FromSeconds(10), TimeSpan.FromMinutes(5)).Single().Reason);
    }

    /// <summary>BE-C44: the limiter refuses past the per-run, per-tenant and per-Runner limits and frees a slot at dispose.</summary>
    [Fact]
    public void CapacityLimitsApply()
    {
        var registry = new BrowserSessionRegistry();
        var limiter = new BrowserCapacityLimiter(new BrowserEngineOptions { MaxSessionsPerRunner = 3, MaxSessionsPerTenant = 2, MaxSessionsPerRun = 1 }, registry);
        var tenant = Guid.NewGuid();
        var first = limiter.TryReserve(tenant, Guid.NewGuid());
        Assert.NotNull(first);
        Assert.NotNull(limiter.TryReserve(tenant, Guid.NewGuid()));
        Assert.Null(limiter.TryReserve(tenant, Guid.NewGuid()));
        Assert.NotNull(limiter.TryReserve(Guid.NewGuid(), Guid.NewGuid()));
        Assert.Null(limiter.TryReserve(Guid.NewGuid(), Guid.NewGuid()));
        first!.Dispose();
        first.Dispose();
        Assert.NotNull(limiter.TryReserve(tenant, Guid.NewGuid()));
    }

    /// <summary>BE-C44: limits can only be lowered by configuration, never raised.</summary>
    [Fact]
    public void OptionsCanOnlyLowerLimits()
    {
        var options = new BrowserEngineOptions { MaxSessionsPerRunner = 100, MaxSessionsPerTenant = 100, MaxSessionsPerRun = 100, OperationTimeoutSeconds = 9999, IdleTimeoutSeconds = 99999, MaxLifetimeSeconds = 999999, MaxPagesPerSession = 99 };
        Assert.Equal(4, options.EffectiveSessionsPerRunner());
        Assert.Equal(4, options.EffectiveSessionsPerTenant());
        Assert.Equal(4, options.EffectiveSessionsPerRun());
        Assert.Equal(120, options.EffectiveOperationTimeoutSeconds());
        Assert.Equal(TimeSpan.FromMinutes(30), options.EffectiveIdleTimeout());
        Assert.Equal(TimeSpan.FromHours(2), options.EffectiveMaxLifetime());
        Assert.Equal(10, options.EffectivePagesPerSession());
        Assert.Contains("BrowserEngine:AllowedPorts", BrowserEngineOptions.RetiredKeys); // retired (logged once when present), never read
        Assert.Equal(768, options.EffectiveRendererHeapMegabytes()); // the default
        Assert.Equal(768, new BrowserEngineOptions { RendererHeapMegabytes = 99_999 }.EffectiveRendererHeapMegabytes()); // can only be lowered
        Assert.Equal(128, new BrowserEngineOptions { RendererHeapMegabytes = 128 }.EffectiveRendererHeapMegabytes());
        Assert.Equal(64, new BrowserEngineOptions { RendererHeapMegabytes = 1 }.EffectiveRendererHeapMegabytes());
    }

    /// <summary>F3 (BE-C44): the launch arguments carry the lowered renderer heap cap, a raised one is clamped to 768, and the other constant arguments are unchanged.</summary>
    [Fact]
    public void RendererHeapCapIsInTheLaunchArgumentsAndOnlyLowers()
    {
        Assert.Contains("--js-flags=--max-old-space-size=128", BrowserLaunchProfile.ArgumentsFor(128));
        Assert.Contains("--js-flags=--max-old-space-size=768", BrowserLaunchProfile.ArgumentsFor(100_000));
        Assert.Contains("--js-flags=--max-old-space-size=64", BrowserLaunchProfile.ArgumentsFor(0));
        Assert.Single(BrowserLaunchProfile.ArgumentsFor(128), a => a.StartsWith("--js-flags=", StringComparison.Ordinal));
        Assert.Equal(BrowserLaunchProfile.Arguments.Count, BrowserLaunchProfile.ArgumentsFor(128).Length);
        var request = new BrowserLaunchRequest("bs_heap", Path.Combine(Path.GetTempPath(), "p"), "127.0.0.1", 5555, "u", "p", BrowserKind.Chromium, false, false, TestSupport.TestPolicy.Create(), new EgressObserver(), 3, null, 256);
        Assert.Contains("--js-flags=--max-old-space-size=256", BrowserLaunchProfile.Build(request, false).Args!);
    }

    /// <summary>F7: a middle click is refused with INVALID_ARGUMENTS (on Linux it pastes the PRIMARY selection into the focused field); left and right still bind.</summary>
    [Fact]
    public void MiddleClickIsRefused()
    {
        var refused = Bind("click", "{\"target\":{\"strictSelector\":\"#b\"},\"mouseButton\":\"middle\"}");
        Assert.False(refused.IsOk);
        Assert.Equal(BrowserErrorCodes.InvalidArguments, refused.ErrorCode);
        Assert.True(Bind("click", "{\"target\":{\"strictSelector\":\"#b\"},\"mouseButton\":\"right\"}").IsOk);
        Assert.True(Bind("click", "{\"target\":{\"strictSelector\":\"#b\"}}").IsOk);
    }

    /// <summary>F7 (N4): only the download whose OWN file is over the cap is marked; a small download next to a big one is not, and a file is attributed to downloads in order.</summary>
    [Fact]
    public void OnlyTheDownloadWhoseFileIsOverTheCapIsMarked()
    {
        const long cap = 100;
        var tracker = new DownloadSizeTracker();
        var first = tracker.Register();
        var second = tracker.Register();

        // both downloads are running: the first one's file is small, the second one's file is over the cap
        var marked = tracker.Scan(new[] { ("a.tmp", 10L, 1L), ("b.tmp", 500L, 2L) }, cap);

        Assert.Equal(new[] { second }, marked);
        Assert.False(first.Oversize);
        Assert.True(second.Oversize);
        Assert.Empty(tracker.Scan(new[] { ("a.tmp", 20L, 1L), ("b.tmp", 900L, 2L) }, cap)); // already marked: nothing more is reported
        Assert.False(first.Oversize);

        // the first grows too: now it is marked, on its own
        Assert.Equal(new[] { first }, tracker.Scan(new[] { ("a.tmp", 150L, 1L), ("b.tmp", 900L, 2L) }, cap));
        Assert.True(first.Oversize);
    }

    /// <summary>F7 (N4): a file nobody owns yet waits (it is not given to a download that does not exist), and a finished download's file is never handed to a later download.</summary>
    [Fact]
    public void FilesWaitForTheirDownloadAndAreNeverReused()
    {
        const long cap = 100;
        var tracker = new DownloadSizeTracker();
        Assert.Empty(tracker.Scan(new[] { ("early.tmp", 999L, 1L) }, cap)); // no download registered yet

        var first = tracker.Register();
        Assert.Equal(new[] { first }, tracker.Scan(new[] { ("early.tmp", 999L, 1L) }, cap)); // now it belongs to the first download
        tracker.Complete(first);

        var later = tracker.Register();
        Assert.Empty(tracker.Scan(new[] { ("early.tmp", 999L, 1L) }, cap)); // the finished download's file is not the later one's
        Assert.False(later.Oversize);
        Assert.Empty(tracker.Scan(new[] { ("early.tmp", 999L, 1L), ("new.tmp", 5L, 2L) }, cap));
        Assert.False(later.Oversize);
    }

    /// <summary>BE-C17, BE-C25: every code has fixed text; only BROWSER_BUSY is retryable.</summary>
    [Fact]
    public void BrowserFailureClassifier()
    {
        var codes = typeof(BrowserErrorCodes).GetFields(BindingFlags.Public | BindingFlags.Static).Where(f => f.IsLiteral).Select(f => (string)f.GetRawConstantValue()!).ToList();
        Assert.True(codes.Count >= 25);
        var generic = BrowserErrorCodes.MessageFor("NOT_A_CODE");
        foreach (var code in codes)
        {
            Assert.NotEqual(generic, BrowserErrorCodes.MessageFor(code));
            Assert.Equal(code == BrowserErrorCodes.Busy, BrowserErrorCodes.IsRetryable(code));
        }

        var refused = BrowserToolOutcome.Refuse(BrowserErrorCodes.Busy);
        Assert.True(refused.Retryable);
        Assert.True(refused.Refused);
        Assert.False(BrowserToolOutcome.Fail(BrowserErrorCodes.SessionLost).Retryable);
    }

    /// <summary>Revision cycle 2: the platform-fault set is exactly the codes where no browser could be provided; page-level errors, outbound refusals and capacity never are; the memory floor is BROWSER_LOW_MEMORY with a plain text.</summary>
    [Fact]
    public void BrowserPlatformFaultClassifier()
    {
        var faults = new[] { BrowserErrorCodes.LowMemory, BrowserErrorCodes.LaunchFailed, BrowserErrorCodes.EngineNotAvailable, BrowserErrorCodes.AuditFailed };
        var codes = typeof(BrowserErrorCodes).GetFields(BindingFlags.Public | BindingFlags.Static).Where(f => f.IsLiteral).Select(f => (string)f.GetRawConstantValue()!).ToList();
        foreach (var code in codes)
        {
            Assert.Equal(faults.Contains(code), BrowserErrorCodes.IsPlatformFault(code));
        }

        Assert.False(BrowserErrorCodes.IsPlatformFault(BrowserErrorCodes.Busy));
        Assert.False(BrowserErrorCodes.IsPlatformFault(BrowserErrorCodes.ElementNotFound));
        Assert.False(BrowserErrorCodes.IsPlatformFault(BrowserErrorCodes.OutboundBlocked));
        Assert.False(BrowserErrorCodes.IsPlatformFault(null));
        Assert.Equal("BROWSER_LOW_MEMORY", BrowserErrorCodes.LowMemory);
        Assert.Contains("free memory", BrowserErrorCodes.MessageFor(BrowserErrorCodes.LowMemory), StringComparison.Ordinal);
        Assert.True(BrowserToolOutcome.Fail(BrowserErrorCodes.LowMemory).PlatformFault);
        Assert.False(BrowserToolOutcome.Refuse(BrowserErrorCodes.Busy).PlatformFault);
        // BROWSER_SESSION_LOST is not a fault by code: refused (no such session for this call) it is model-recoverable, failed (the browser died under a live session) it is a fault.
        Assert.False(BrowserErrorCodes.IsPlatformFault(BrowserErrorCodes.SessionLost));
        Assert.False(BrowserToolOutcome.Refuse(BrowserErrorCodes.SessionLost).PlatformFault);
        Assert.True(BrowserToolOutcome.Fail(BrowserErrorCodes.SessionLost).PlatformFault);
        Assert.True(BrowserToolOutcome.Refuse(BrowserErrorCodes.AuditFailed).PlatformFault);
    }

    /// <summary>Builds a launch request for the unit tests of the launch profile.</summary>
    private static BrowserLaunchRequest Request(bool headed = false) =>
        new("bs_12345", Path.Combine(Path.GetTempPath(), "p"), "127.0.0.1", 5555, "user", "pass", BrowserKind.Chromium, headed, false, TestSupport.TestPolicy.Create(), new EgressObserver(), 10);

    /// <summary>BE-C03, BE-C04, BE-C10: the resolver rules, the background-networking flags and the WebRTC and QUIC flags are present.</summary>
    [Fact]
    public void ResolverRulesAndFlagsPresent()
    {
        var args = BrowserLaunchProfile.Arguments;
        Assert.Contains("--host-resolver-rules=MAP * ~NOTFOUND , EXCLUDE 127.0.0.1", args);
        foreach (var flag in new[]
        {
            "--dns-prefetch-disable", "--disable-background-networking", "--disable-component-update", "--disable-domain-reliability", "--disable-sync", "--no-pings", "--metrics-recording-only",
            "--disable-quic", "--force-webrtc-ip-handling-policy=disable_non_proxied_udp", "--disable-extensions",
        })
        {
            Assert.Contains(flag, args);
        }

        var features = args.Single(a => a.StartsWith("--disable-features=", StringComparison.Ordinal));
        foreach (var feature in new[] { "OptimizationHints", "MediaRouter", "Translate", "Prerender2", "SpeculationRulesPrefetchProxy" })
        {
            Assert.Contains(feature, features);
        }

        Assert.Contains("RTCPeerConnection", BrowserLaunchProfile.InitScript);
        Assert.Contains("WebTransport", BrowserLaunchProfile.InitScript);
    }

    /// <summary>BE-C14: every property of the built options is either fixed to the safe value or taken from the request's proxy and profile; nothing else is set.</summary>
    [Fact]
    public void ContextOptionsAreFixed()
    {
        var options = BrowserLaunchProfile.Build(Request(), headed: false);
        Assert.False(options.IgnoreHTTPSErrors);
        Assert.False(options.BypassCSP);
        Assert.True(options.JavaScriptEnabled);
        Assert.Equal(ServiceWorkerPolicy.Block, options.ServiceWorkers);
        Assert.Empty(options.Permissions!);
        Assert.False(options.AcceptDownloads);
        Assert.Equal("<-loopback>", options.Proxy!.Bypass);
        Assert.Equal("http://127.0.0.1:5555", options.Proxy.Server);
        var allowedSet = new HashSet<string>
        {
            "Headless", "ChromiumSandbox", "Args", "Env", "Proxy", "AcceptDownloads", "DownloadsPath", "IgnoreHTTPSErrors", "BypassCSP", "JavaScriptEnabled", "ServiceWorkers", "Permissions", "ViewportSize", "Timeout",
        };
        foreach (var property in options.GetType().GetProperties())
        {
            var value = property.GetValue(options);
            var isDefault = value is null || (value is bool b && !b && property.Name is not ("Headless" or "JavaScriptEnabled")) || (value is Array a && a.Length == 0 && property.Name != "Args");
            Assert.True(allowedSet.Contains(property.Name) || isDefault, "an unexpected option is set: " + property.Name);
        }

        foreach (var forbidden in new[] { "Channel", "ExecutablePath", "IgnoreDefaultArgs", "IgnoreAllDefaultArgs", "Geolocation", "HttpCredentials", "ExtraHTTPHeaders", "RecordVideoDir", "RecordHarPath", "StorageState", "UserAgent", "Offline" })
        {
            var property = options.GetType().GetProperty(forbidden);
            Assert.True(property is null || property.GetValue(options) is null or false or (Array { Length: 0 }), forbidden);
        }
    }

    /// <summary>BE-C39: the sandbox is on and no argument turns it off.</summary>
    [Fact]
    public void SandboxOn()
    {
        var options = BrowserLaunchProfile.Build(Request(), headed: false);
        Assert.True(options.ChromiumSandbox);
        Assert.DoesNotContain(options.Args!, a => a.Contains("sandbox", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>BE-C40: the arguments are a constant list; none opens a debugging port, loads an extension, weakens web security, or names a user-data-dir.</summary>
    [Fact]
    public void ArgumentsAreConstant()
    {
        foreach (var argument in BrowserLaunchProfile.Arguments)
        {
            foreach (var bad in new[] { "remote-debugging", "load-extension", "disable-web-security", "allow-file-access", "user-data-dir", "no-sandbox", "disable-setuid-sandbox", "ignore-certificate-errors" })
            {
                Assert.DoesNotContain(bad, argument);
            }
        }

        var first = BrowserLaunchProfile.Build(Request(), false).Args;
        var second = BrowserLaunchProfile.Build(new BrowserLaunchRequest("bs_other", "x", "127.0.0.1", 1, "u", "p", BrowserKind.Chromium, true, true, TestSupport.TestPolicy.Create(), new EgressObserver(), 3), false).Args;
        Assert.Equal(first, second);
    }

    /// <summary>BE-C40: a visible window needs the environment to be exactly Development and the operator flag; any other name is production.</summary>
    [Theory]
    [InlineData("Development", true)]
    [InlineData("development", false)]
    [InlineData("Test", false)]
    [InlineData("Production", false)]
    [InlineData("Staging", false)]
    [InlineData("", false)]
    public void HeadedOnlyInDevelopment(string environment, bool headedAllowed) => Assert.Equal(headedAllowed, new BrowserEnvironment(environment).AllowsHeaded);

    /// <summary>BE-C05: plain http is allowed only when the environment is exactly Development or Test.</summary>
    [Theory]
    [InlineData("Development", true)]
    [InlineData("Test", true)]
    [InlineData("test", false)]
    [InlineData("Production", false)]
    [InlineData("", false)]
    public void PlainHttpEnvironmentRule(string environment, bool allowed) => Assert.Equal(allowed, new BrowserEnvironment(environment).AllowsPlainHttp);

    /// <summary>BE-C25: errors map to fixed codes from exception type and text without returning the text.</summary>
    [Fact]
    public void ErrorMapperMapsToFixedCodes()
    {
        Assert.Equal(BrowserErrorCodes.OutboundBlocked, BrowserErrorMapper.Map(new PlaywrightException("net::ERR_TUNNEL_CONNECTION_FAILED at https://x"), true));
        Assert.Equal(BrowserErrorCodes.NavigationFailed, BrowserErrorMapper.Map(new PlaywrightException("net::ERR_NAME_NOT_RESOLVED"), false));
        Assert.Equal(BrowserErrorCodes.TargetNotUnique, BrowserErrorMapper.Map(new PlaywrightException("strict mode violation: locator resolved to 2 elements"), false));
        Assert.Equal(BrowserErrorCodes.ElementNotFound, BrowserErrorMapper.Map(new TimeoutException("Timeout 30000ms exceeded"), false, elementMissing: true));
        Assert.Equal(BrowserErrorCodes.ActionTimeout, BrowserErrorMapper.Map(new TimeoutException("Timeout 30000ms exceeded"), false, elementMissing: false));
        Assert.Equal(BrowserErrorCodes.SessionLost, BrowserErrorMapper.Map(new PlaywrightException("Target page, context or browser has been closed"), false));
        Assert.Equal(BrowserErrorCodes.ActionFailed, BrowserErrorMapper.Map(new InvalidOperationException("anything with BEMARK-SECRET"), false));
    }
}
