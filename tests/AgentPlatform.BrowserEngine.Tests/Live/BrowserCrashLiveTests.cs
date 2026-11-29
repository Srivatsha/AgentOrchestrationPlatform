// File: BrowserCrashLiveTests.cs
// Browser crash retry (owner 2026-11-26) against a REAL Chromium: the browser process of a live session is killed (what a crash or an operator kill does). The engine must
//   * mark the session lost at once (no waiting for a timeout) and close whatever is left through the real session service: registry entry removed, browser processes gone,
//     profile folder deleted, ONE close audit, nothing reopened and no command replayed;
//   * answer the next command BROWSER_SESSION_LOST immediately, and a command that was waiting when the browser died also ends BROWSER_SESSION_LOST (no hang until its timeout);
//   * keep no trace of the dead session: a fresh OpenAsync (what a node retry does) opens a new browser with a new handle and a new profile folder and works;
//   * never put page content or the profile path in a log line.
// Skipped when Chromium is not installed (or on a platform without the process probe).

using AgentPlatform.BrowserEngine.Application.Commands;
using AgentPlatform.BrowserEngine.Domain;
using AgentPlatform.BrowserEngine.Tests.TestSupport;
using Xunit;

namespace AgentPlatform.BrowserEngine.Tests.Live;

/// <summary>A killed browser process is a lost session, closed once, and a fresh session works.</summary>
[Collection("browser-live")]
public sealed class BrowserCrashLiveTests
{
    private readonly BrowserLiveFixture _fixture;

    /// <summary>Creates the test class.</summary>
    /// <param name="fixture">The shared live fixture.</param>
    public BrowserCrashLiveTests(BrowserLiveFixture fixture) => _fixture = fixture;

    /// <summary>Waits until the registry is empty and the close audit exists, or the time ends.</summary>
    private static async Task<bool> WaitForCloseAsync(SessionHarness harness, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (harness.Registry.Count > 0 || !harness.Audit.Names.Contains("closed"))
        {
            if (DateTime.UtcNow > deadline)
            {
                return false;
            }

            await Task.Delay(100);
        }

        return true;
    }

    /// <summary>Killing the browser between commands closes everything at once; the next command is SESSION_LOST immediately; a fresh open works.</summary>
    [LiveFact]
    public async Task KilledBetweenCommands_ClosesEverything_AndAFreshOpenWorks()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        await using var harness = _fixture.NewHarness();
        var entry = await harness.OpenAsync("/blank");
        Assert.NotEmpty(ProcessProbe.CommandLinesContaining(entry.ProfileDirectory));

        Assert.True(ProcessProbe.KillProcessesContaining(entry.ProfileDirectory));

        Assert.True(await WaitForCloseAsync(harness, TimeSpan.FromSeconds(20)), "the lost session was not closed promptly");
        Assert.Equal(0, harness.Registry.Count);
        Assert.False(Directory.Exists(entry.ProfileDirectory));
        Assert.True(await ProcessProbe.WaitUntilGoneAsync(entry.ProfileDirectory, TimeSpan.FromSeconds(15)));
        await Task.Delay(500);
        Assert.Equal(1, harness.Audit.Names.Count(n => n == "closed"));
        Assert.Equal("failure", harness.Audit.ClosedRecords.Single().Reason);

        var started = DateTime.UtcNow;
        var next = await harness.RunAsync(entry, new GetTextCommand(SessionHarness.T("body"), false, 10_000, LoadWait.None));
        Assert.Equal(BrowserErrorCodes.SessionLost, next.ErrorCode);
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(5), "the lost session answered slowly");

        var fresh = await harness.OpenAsync("/blank");
        Assert.NotEqual(entry.Handle, fresh.Handle);
        Assert.NotEqual(entry.ProfileDirectory, fresh.ProfileDirectory);
        Assert.False(Directory.Exists(entry.ProfileDirectory));
        Assert.Equal(1, harness.Registry.Count);
        Assert.NotEmpty(ProcessProbe.CommandLinesContaining(fresh.ProfileDirectory));
        Assert.Equal(1, harness.Audit.Names.Count(n => n == "closed"));

        Assert.DoesNotContain(entry.ProfileDirectory, harness.Logs.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(entry.ProfileDirectory, _fixture.Logs.Text, StringComparison.Ordinal);
    }

    /// <summary>A command that is waiting when the browser dies ends BROWSER_SESSION_LOST well before its own timeout, and the session is closed once.</summary>
    [LiveFact]
    public async Task KilledDuringACommand_EndsSessionLost_NotATimeout()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        await using var harness = _fixture.NewHarness();
        var entry = await harness.OpenAsync("/blank");
        var started = DateTime.UtcNow;
        var waiting = harness.RunAsync(entry, new WaitForElementCommand(SessionHarness.T("text=never-appears"), true, 60_000, LoadWait.None));
        await Task.Delay(1000);

        ProcessProbe.KillProcessesContaining(entry.ProfileDirectory);
        var result = await waiting.WaitAsync(TimeSpan.FromSeconds(45));

        Assert.Equal(BrowserErrorCodes.SessionLost, result.ErrorCode);
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(40), "the waiting command did not end when the browser died");
        Assert.True(await WaitForCloseAsync(harness, TimeSpan.FromSeconds(20)));
        Assert.False(Directory.Exists(entry.ProfileDirectory));
        await Task.Delay(500);
        Assert.Equal(1, harness.Audit.Names.Count(n => n == "closed"));
    }
}
