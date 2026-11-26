// File: StartPageProbeTests.cs
// Proofs of the Browser connection wizard's start-page probe (build-browser-connection-wizard A2) over a FAKE engine (no real browser), composing the REAL BrowserSessionService,
// registry, limiter and registration of the runtime harness:
//   * OK, HTTP_STATUS (status 400 or more), BROWSER_NAVIGATION_FAILED, BROWSER_BLOCKED (a fixed protection before launch, and an OUTBOUND_BLOCKED answer from the page),
//     BROWSER_LOW_MEMORY (the memory floor) and BROWSER_UNAVAILABLE (engine not registered, launch failure) are each produced;
//   * exactly ONE navigation, with the 20 second limit and the probe operation, and nothing else is sent to the browser (no credential command, no screenshot);
//   * the session is closed on every path (success, failure, exception) and the profile folder and registry entry are gone;
//   * no evidence is stored and the result holds no page text, title, path or query (only a code, a status, the elapsed time and sameOrigin).

using System.Text.Json;
using System.Text.Json.Nodes;
using AgentPlatform.BrowserEngine.Application.Commands;
using AgentPlatform.BrowserEngine.Application.Sessions;
using AgentPlatform.BrowserEngine.Domain;
using AgentPlatform.BrowserEngine.Infrastructure.Sessions;
using AgentPlatform.BrowserEngine.Tests.TestSupport;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace AgentPlatform.BrowserEngine.Tests.Runtime;

/// <summary>The start-page probe over a fake engine.</summary>
public sealed class StartPageProbeTests
{
    private const string Start = "http://allowed.test:7801/login";

    private static BrowserStartPageProbe ProbeOf(RuntimeHarness h) =>
        new(h.Sessions, h.Registration, h.Options, new BrowserEnvironment("Test"), AgentPlatform.CredentialHosts.Domain.PlatformEndpointSet.Empty, NullLogger<BrowserStartPageProbe>.Instance);

    private static Task<BrowserStartPageResult> RunAsync(RuntimeHarness h, string url = Start) =>
        ProbeOf(h).ProbeAsync(h.Catalog.TenantId, h.Catalog.ConnectionId, Guid.NewGuid(), Guid.NewGuid(), url, CancellationToken.None);

    private static JsonObject Page(string finalUrl, int? status) => new() { ["succeeded"] = true, ["finalUrl"] = finalUrl, ["status"] = status };

    /// <summary>A page that answers 200 on the start origin is OK with sameOrigin true; one navigation with the probe operation and the 20 second limit; closed; nothing stored.</summary>
    [Fact]
    public async Task Ok_OneNavigation_ClosedAndNothingStored()
    {
        var h = new RuntimeHarness();
        h.Fake.Handler = _ => BrowserCommandResult.Ok(Page("http://allowed.test:7801/welcome?session=secret-value", 200));

        var result = await RunAsync(h);

        Assert.Equal(("OK", 200, true), (result.Code, result.HttpStatus, result.SameOrigin));
        Assert.InRange(result.ElapsedMs, 0, 60_000);
        var session = Assert.Single(h.Fake.Sessions);
        var navigate = Assert.IsType<NavigateCommand>(Assert.Single(session.Commands));
        Assert.Equal((Start, "probe_start_page", 20_000), (navigate.Url, navigate.OperationKey, navigate.TimeoutMs));
        Assert.True(session.Closed);
        Assert.Equal(0, h.Registry.Count);
        Assert.Empty(h.Evidence.Stored);
        Assert.Contains("closed", h.Audit.Names);
        var text = JsonSerializer.Serialize(result);
        Assert.DoesNotContain("secret-value", text, StringComparison.Ordinal);
        Assert.DoesNotContain("welcome", text, StringComparison.Ordinal);
        Assert.False(Directory.Exists(h.Options.WorkRoot) && Directory.EnumerateDirectories(h.Options.WorkRoot).Any());
    }

    /// <summary>A 404 is HTTP_STATUS with the status; a final page on another origin reports sameOrigin false (the Console warns).</summary>
    [Fact]
    public async Task HttpStatus_AndAnotherOrigin()
    {
        var h = new RuntimeHarness();
        h.Fake.Handler = _ => BrowserCommandResult.Ok(Page("http://allowed.test:7801/missing", 404));
        var notFound = await RunAsync(h);
        Assert.Equal(("HTTP_STATUS", 404, true), (notFound.Code, notFound.HttpStatus, notFound.SameOrigin));

        h.Fake.Handler = _ => BrowserCommandResult.Ok(Page("http://other.test:7801/login", 200));
        var moved = await RunAsync(h);
        Assert.Equal(("OK", 200, false), (moved.Code, moved.HttpStatus, moved.SameOrigin));
        Assert.All(h.Fake.Sessions, s => Assert.True(s.Closed));
    }

    /// <summary>A failed navigation and an exception are BROWSER_NAVIGATION_FAILED; the session is closed on both paths.</summary>
    [Fact]
    public async Task NavigationFailed_AndException_CloseTheSession()
    {
        var h = new RuntimeHarness();
        h.Fake.Handler = _ => BrowserCommandResult.Fail(BrowserErrorCodes.NavigationFailed);
        var failed = await RunAsync(h);
        Assert.Equal(("BROWSER_NAVIGATION_FAILED", null, null), (failed.Code, failed.HttpStatus, failed.SameOrigin));

        h.Fake.Handler = _ => throw new InvalidOperationException("driver text that must not escape");
        var thrown = await RunAsync(h);
        Assert.Equal("BROWSER_NAVIGATION_FAILED", thrown.Code);
        Assert.DoesNotContain("driver text", JsonSerializer.Serialize(thrown), StringComparison.Ordinal);
        Assert.All(h.Fake.Sessions, s => Assert.True(s.Closed));
        Assert.Equal(0, h.Registry.Count);
    }

    /// <summary>A fixed protection refuses before any browser starts (BROWSER_BLOCKED, no launch); a page answered OUTBOUND_BLOCKED is BROWSER_BLOCKED too, and closed.</summary>
    [Fact]
    public async Task Blocked_ByAFixedProtection()
    {
        var h = new RuntimeHarness();

        var metadata = await RunAsync(h, "http://169.254.169.254/latest");
        Assert.Equal("BROWSER_BLOCKED", metadata.Code);
        Assert.Equal(0, h.Fake.Launches);

        h.Fake.Handler = _ => BrowserCommandResult.Fail(BrowserErrorCodes.OutboundBlocked);
        var redirected = await RunAsync(h);
        Assert.Equal("BROWSER_BLOCKED", redirected.Code);
        Assert.True(Assert.Single(h.Fake.Sessions).Closed);
    }

    /// <summary>With the memory floor not met no browser starts: BROWSER_LOW_MEMORY (not BROWSER_BUSY, which is only a real capacity limit).</summary>
    [Fact]
    public async Task LowMemory_WhenTheMemoryFloorIsNotMet()
    {
        var h = new RuntimeHarness(freeMemoryMegabytes: 10);

        var result = await RunAsync(h);

        Assert.Equal("BROWSER_LOW_MEMORY", result.Code);
        Assert.Equal(0, h.Fake.Launches);
    }

    /// <summary>The engine disabled or its browsers missing is BROWSER_UNAVAILABLE with no launch; so is a launch failure, with nothing left registered.</summary>
    [Fact]
    public async Task Unavailable_WhenTheEngineIsNotRegistered_OrLaunchFails()
    {
        var disabled = new RuntimeHarness(o => new BrowserEngineOptions { Enabled = false, WorkRoot = o.WorkRoot });
        Assert.Equal("BROWSER_UNAVAILABLE", (await RunAsync(disabled)).Code);
        Assert.Equal(0, disabled.Fake.Launches);

        var missing = new RuntimeHarness(engine: new FakeBrowserEngine { Available = false });
        Assert.Equal("BROWSER_UNAVAILABLE", (await RunAsync(missing)).Code);

        var failing = new RuntimeHarness(engine: new ThrowingEngine());
        Assert.Equal("BROWSER_UNAVAILABLE", (await RunAsync(failing)).Code);
        Assert.Equal(0, failing.Registry.Count);
    }

    /// <summary>An engine that is available but fails to launch with a stable code.</summary>
    private sealed class ThrowingEngine : IBrowserEngine
    {
        /// <inheritdoc/>
        public bool IsAvailable(out string? reason)
        {
            reason = null;
            return true;
        }

        /// <inheritdoc/>
        public Task<IBrowserSession> LaunchAsync(BrowserLaunchRequest request, CancellationToken cancellationToken) => throw new BrowserEngineException(BrowserErrorCodes.LaunchFailed);
    }
}
