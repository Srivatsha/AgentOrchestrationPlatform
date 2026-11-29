// File: BrowserCrashRuntimeTests.cs
// Browser crash retry (owner 2026-11-26), the engine side without a real browser (the real Chromium proofs are in Live/BrowserCrashLiveTests): the REAL BrowserSessionService, registry and
// BrowserToolRuntime over a fake engine whose session raises Lost the way the Playwright session does when its browser process exits.
//   * a session lost between commands is closed at once (registry entry removed, browser closed, profile folder deleted, ONE close audit) and nothing is reopened or replayed;
//   * the next call that names the lost handle (or names none) is a BROWSER_SESSION_LOST platform fault, not the model-recoverable "no such session" refusal, so the node retry policy decides;
//   * a retry opens a NEW session (a new handle, a new profile folder, a new launch) and the lost handle is never reused;
//   * a close that was asked for, or a second Lost, writes no second audit;
//   * the mapper recognises every crash phrase and the plain exceptions of a disposed driver, and never maps a timeout or a navigation error to a lost browser.

using AgentPlatform.BrowserEngine.Application.Commands;
using AgentPlatform.BrowserEngine.Application.Execution;
using AgentPlatform.BrowserEngine.Application.Sessions;
using AgentPlatform.BrowserEngine.Domain;
using AgentPlatform.BrowserEngine.Playwright;
using AgentPlatform.BrowserEngine.Tests.TestSupport;
using Microsoft.Playwright;
using Xunit;

namespace AgentPlatform.BrowserEngine.Tests.Runtime;

/// <summary>A lost browser closes what is left and answers SESSION_LOST as a platform fault.</summary>
public sealed class BrowserCrashRuntimeTests
{
    private static Task<BrowserToolOutcome> Run(RuntimeHarness h, BrowserToolCall call) => h.Runtime.RunAsync(call, CancellationToken.None);

    /// <summary>Waits until the registry is empty or the time ends (the close runs on a pool thread after the event).</summary>
    private static async Task<bool> WaitForEmptyAsync(RuntimeHarness h)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (h.Registry.Count > 0 || h.Audit.Names.Count(n => n == "closed") == 0)
        {
            if (DateTime.UtcNow > deadline)
            {
                return false;
            }

            await Task.Delay(20);
        }

        return true;
    }

    /// <summary>A session lost between commands is closed at once with one audit; nothing is reopened; the next call is a platform fault; a retry gets a new session.</summary>
    [Fact]
    public async Task LostBetweenCommands_ClosesEverything_AndTheNextCallIsAPlatformFault()
    {
        var h = new RuntimeHarness();
        var handle = await h.OpenAsync();
        var first = h.Fake.Sessions.Single();
        var profiles = Directory.GetDirectories(h.Sessions.WorkRoot);
        Assert.Single(profiles);

        first.RaiseLost();

        Assert.True(await WaitForEmptyAsync(h), "the lost session was not closed");
        Assert.True(first.Closed);
        Assert.False(Directory.Exists(profiles[0]));
        Assert.Equal(1, h.Audit.Names.Count(n => n == "closed"));
        Assert.Equal("failure", h.Audit.ClosedRecords.Single().Reason);
        Assert.Equal(1, h.Fake.Launches); // nothing was reopened and no command was replayed
        Assert.Single(first.Commands); // only the open_browser navigation

        var named = await Run(h, h.Call("get_page_url", "{\"sessionId\":\"" + handle + "\"}"));
        Assert.Equal(BrowserErrorCodes.SessionLost, named.ErrorCode);
        Assert.True(named.PlatformFault);
        Assert.False(named.Refused);
        var unnamed = await Run(h, h.Call("get_page_url", "{}"));
        Assert.Equal(BrowserErrorCodes.SessionLost, unnamed.ErrorCode);
        Assert.True(unnamed.PlatformFault);
        Assert.Equal(1, h.Fake.Launches); // the answer is not a reopen

        // The retry: a new agent run opens a fresh browser (new handle, new launch, new profile) and works.
        var retryHandle = await h.OpenAsync();
        Assert.NotEqual(handle, retryHandle);
        Assert.Equal(2, h.Fake.Launches);
        Assert.NotSame(first, h.Fake.Sessions[1]);
        var ok = await Run(h, h.Call("get_page_url", "{\"sessionId\":\"" + retryHandle + "\"}"));
        Assert.False(ok.PlatformFault);
        Assert.Equal(1, h.Registry.Count);
        Assert.DoesNotContain(profiles[0], Directory.GetDirectories(h.Sessions.WorkRoot));
    }

    /// <summary>A handle that was never lost still gets the model-recoverable refusal; the lost marker is per run and connection.</summary>
    [Fact]
    public async Task UnknownHandle_StaysAModelRecoverableRefusal_AfterAnotherSessionWasLost()
    {
        var h = new RuntimeHarness();
        await h.OpenAsync();
        h.Fake.Sessions.Single().RaiseLost();
        Assert.True(await WaitForEmptyAsync(h));

        var other = await Run(h, h.Call("get_page_url", "{\"sessionId\":\"" + BrowserSessionRegistry.NewHandle() + "\"}"));

        Assert.Equal(BrowserErrorCodes.SessionLost, other.ErrorCode);
        Assert.False(other.PlatformFault);
        Assert.True(other.Refused);
    }

    /// <summary>The markers of a run are dropped when the run ends.</summary>
    [Fact]
    public async Task RunEnd_ForgetsTheLostMarkers()
    {
        var h = new RuntimeHarness();
        var handle = await h.OpenAsync();
        h.Fake.Sessions.Single().RaiseLost();
        Assert.True(await WaitForEmptyAsync(h));

        await h.Sessions.CloseRunAsync(h.DefaultRun, "runEnd");
        var after = await Run(h, h.Call("get_page_url", "{\"sessionId\":\"" + handle + "\"}"));

        Assert.False(after.PlatformFault);
        Assert.True(after.Refused);
    }

    /// <summary>
    /// A PerNode session crashes, the node ends, and a LATER node of the same run calls a browser tool with no handle and no open session: the answer is the model-recoverable refusal,
    /// not the platform fault (Transient) the crash marker would still give if the node end did not drop it. A marker of another node is left alone.
    /// </summary>
    /// <remarks>Steps: open a closeOnFinish (PerNode) session on node-1 and one on another node; lose the first; end node-1; call with no handle and see the platform fault is gone.</remarks>
    [Fact]
    public async Task PerNodeCrash_NodeEnd_DropsTheLostMarker_SoALaterNodeGetsTheRecoverableRefusal()
    {
        var h = new RuntimeHarness();
        var opened = await Run(h, h.Call("open_browser", "{\"url\":\"http://allowed.test:7801/\",\"closeOnFinish\":true}"));
        Assert.Null(opened.ErrorCode);
        h.Fake.Sessions.Single().RaiseLost();
        Assert.True(await WaitForEmptyAsync(h));
        var beforeNodeEnd = await Run(h, h.Call("get_page_url", "{}"));
        Assert.True(beforeNodeEnd.PlatformFault); // while the node is still running the crash speaks for it (the retry policy decides)

        await h.Sessions.CloseNodeAsync(h.DefaultRun, "node-1");
        var laterNode = await Run(h, h.Call("get_page_url", "{}"));

        Assert.Equal(BrowserErrorCodes.SessionLost, laterNode.ErrorCode);
        Assert.False(laterNode.PlatformFault);
        Assert.True(laterNode.Refused);
    }

    /// <summary>A PerRun session's marker is NOT dropped when some node ends: the session belongs to the run, so the crash still speaks for the run until it ends or a new session opens.</summary>
    [Fact]
    public async Task PerRunCrash_NodeEnd_KeepsTheLostMarker()
    {
        var h = new RuntimeHarness();
        var opened = await Run(h, h.Call("open_browser", "{\"url\":\"http://allowed.test:7801/\",\"closeOnFinish\":false}"));
        Assert.Null(opened.ErrorCode);
        h.Fake.Sessions.Single().RaiseLost();
        Assert.True(await WaitForEmptyAsync(h));

        await h.Sessions.CloseNodeAsync(h.DefaultRun, "node-1");
        var after = await Run(h, h.Call("get_page_url", "{}"));

        Assert.True(after.PlatformFault);
    }

    /// <summary>A second Lost, and a Lost after a requested close, write no second audit and do not throw.</summary>
    [Fact]
    public async Task SecondLost_AndLostAfterClose_WriteOneAudit()
    {
        var h = new RuntimeHarness();
        var handle = await h.OpenAsync();
        var session = h.Fake.Sessions.Single();

        session.RaiseLost();
        session.RaiseLost();
        Assert.True(await WaitForEmptyAsync(h));
        await Task.Delay(200);
        await h.Sessions.CloseAsync(handle, "explicit");

        Assert.Equal(1, h.Audit.Names.Count(n => n == "closed"));
    }

    /// <summary>A crash found by a command (the session answers SESSION_LOST) is closed by the runtime once, with the same single audit, and is a platform fault.</summary>
    [Fact]
    public async Task LostFoundByACommand_IsAPlatformFault_WithOneAudit()
    {
        var h = new RuntimeHarness();
        var handle = await h.OpenAsync();
        h.Fake.Handler = _ => BrowserCommandResult.Fail(BrowserErrorCodes.SessionLost);

        var lost = await Run(h, h.Call("click", "{\"sessionId\":\"" + handle + "\",\"target\":{\"strictSelector\":\"#a\"}}"));

        Assert.True(lost.PlatformFault);
        Assert.Equal(0, h.Registry.Count);
        Assert.Equal(1, h.Audit.Names.Count(n => n == "closed"));
        Assert.DoesNotContain("#a", lost.ErrorMessage ?? string.Empty, StringComparison.Ordinal);
    }

    /// <summary>Every crash phrase and the exceptions of a torn-down driver map to BROWSER_SESSION_LOST.</summary>
    [Theory]
    [InlineData("Target page, context or browser has been closed")]
    [InlineData("Browser has been closed")]
    [InlineData("Target closed")]
    [InlineData("Target crashed")]
    [InlineData("Page crashed")]
    [InlineData("Protocol error (Page.navigate): Connection closed. Most likely the page has been closed.")]
    [InlineData("Connection disposed")]
    [InlineData("Browser closed unexpectedly")]
    [InlineData("Browser has disconnected")]
    [InlineData("Driver process exited")]
    public void Mapper_CrashPhrases_AreSessionLost(string text)
    {
        Assert.Equal(BrowserErrorCodes.SessionLost, BrowserErrorMapper.Map(new PlaywrightException(text), false));
    }

    /// <summary>A disposed driver, a broken pipe and a target-closed exception type are a lost browser; timeouts, navigation errors, strict mode and ordinary failures are not.</summary>
    [Fact]
    public void Mapper_ExceptionTypes_AndNonCrashes()
    {
        Assert.Equal(BrowserErrorCodes.SessionLost, BrowserErrorMapper.Map(new ObjectDisposedException("driver"), false));
        Assert.Equal(BrowserErrorCodes.SessionLost, BrowserErrorMapper.Map(new IOException("The pipe is being closed."), false));
        Assert.Equal(BrowserErrorCodes.ActionFailed, BrowserErrorMapper.Map(new IOException("disk is full"), false));
        Assert.Equal(BrowserErrorCodes.ActionFailed, BrowserErrorMapper.Map(new PlaywrightException("Element is not visible"), false));
        Assert.Equal(BrowserErrorCodes.ActionTimeout, BrowserErrorMapper.Map(new PlaywrightException("Timeout 5000ms exceeded. waiting for locator: the page has been closed by a script"), false));
        Assert.Equal(BrowserErrorCodes.NavigationFailed, BrowserErrorMapper.Map(new PlaywrightException("net::ERR_CONNECTION_RESET"), false));
        Assert.Equal(BrowserErrorCodes.TargetNotUnique, BrowserErrorMapper.Map(new PlaywrightException("strict mode violation: resolved to 2 elements"), false));
    }
}
