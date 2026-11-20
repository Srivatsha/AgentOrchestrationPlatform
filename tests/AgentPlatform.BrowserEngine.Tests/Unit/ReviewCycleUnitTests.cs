// File: ReviewCycleUnitTests.cs
// build-browser-engine review 1, [UNIT] tests of the hardening items that need no browser:
//   S6   the browser process gets an allow-listed environment (profile folder for HOME and temp, a few harmless variables), never the Runner's secrets;
//   S7   send_hotkey refuses copy, cut and paste chords (the clipboard is a channel around masking and the read-back refusal);
//   S8   the start-up purge deletes only folders named like the engine's own profiles, and a filesystem root is never a work root.

using AgentPlatform.BrowserEngine.Application.Execution;
using AgentPlatform.BrowserEngine.Application.Network;
using AgentPlatform.BrowserEngine.Application.Sessions;
using AgentPlatform.BrowserEngine.Domain;
using AgentPlatform.BrowserEngine.Infrastructure.Sessions;
using AgentPlatform.BrowserEngine.Playwright;
using AgentPlatform.BrowserEngine.Tests.TestSupport;
using Xunit;

namespace AgentPlatform.BrowserEngine.Tests.Unit;

/// <summary>Environment allow-list, hotkey and work-root hardening.</summary>
public sealed class ReviewCycleUnitTests
{
    /// <summary>Binds an operation's arguments the way the runtime does (no fixed parameters).</summary>
    private static BoundBrowserCall Bind(string op, string json) => BrowserArgumentBinder.Bind(op, json, null, 30_000, 30_000);

    /// <summary>S6: only allow-listed keys reach the browser process; the profile folder replaces HOME and the temp folders; connection strings, tokens and dev credentials are dropped.</summary>
    [Fact]
    public void BrowserEnvironmentIsAnAllowList()
    {
        var runnerEnvironment = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["ConnectionStrings__AgentRunner"] = "Server=.;Password=hunter2",
            ["AGENTPLATFORM_TEST_DATABASE"] = "AgentPlatformX",
            ["AGENTPLATFORM_DEV_TOKEN"] = "tok",
            ["AWS_SECRET_ACCESS_KEY"] = "k",
            ["HOME"] = "/home/runner",
            ["TEMP"] = "C:\\Users\\runner\\Temp",
            ["PATH"] = "/usr/bin",
            ["LANG"] = "en_US.UTF-8",
            ["TZ"] = "UTC",
            ["XDG_DATA_DIRS"] = "/usr/share",
            ["SystemRoot"] = "C:\\Windows",
        };

        var env = BrowserLaunchProfile.BuildEnvironment("/work/p1", name => runnerEnvironment.GetValueOrDefault(name));

        var allowed = BrowserLaunchProfile.ProfileEnvironment.Concat(BrowserLaunchProfile.InheritedEnvironment).ToHashSet(StringComparer.Ordinal);
        Assert.All(env.Keys, key => Assert.Contains(key, allowed));
        foreach (var key in new[] { "HOME", "TMPDIR", "TEMP", "TMP", "USERPROFILE" })
        {
            Assert.Equal("/work/p1", env[key]);
        }

        Assert.Equal("en_US.UTF-8", env["LANG"]);
        Assert.Equal("/usr/bin", env["PATH"]);
        Assert.DoesNotContain(env.Keys, k => k.Contains("Connection", StringComparison.OrdinalIgnoreCase) || k.StartsWith("AGENTPLATFORM", StringComparison.Ordinal) || k.StartsWith("AWS", StringComparison.Ordinal));
        Assert.DoesNotContain("hunter2", string.Join('\n', env.Values), StringComparison.Ordinal);
    }

    /// <summary>S6: the options a launch really uses carry only allow-listed environment keys.</summary>
    [Fact]
    public void LaunchOptionsCarryTheAllowListedEnvironment()
    {
        Environment.SetEnvironmentVariable("BE_ENV_CANARY_SECRET", "canary-value");
        try
        {
            var request = new BrowserLaunchRequest("bs_env", Path.Combine(Path.GetTempPath(), "p-env"), "127.0.0.1", 5555, "u", "p", BrowserKind.Chromium, false, false, TestPolicy.Create(), new EgressObserver(), 3);

            var options = BrowserLaunchProfile.Build(request, headed: false);

            Assert.NotNull(options.Env);
            var allowed = BrowserLaunchProfile.ProfileEnvironment.Concat(BrowserLaunchProfile.InheritedEnvironment).ToHashSet(StringComparer.Ordinal);
            Assert.All(options.Env!, pair => Assert.Contains(pair.Key, allowed));
            Assert.DoesNotContain(options.Env!, pair => pair.Key == "BE_ENV_CANARY_SECRET" || pair.Value == "canary-value");
            Assert.Equal(request.ProfileDirectory, options.Env!.Single(p => p.Key == "HOME").Value);
        }
        finally
        {
            Environment.SetEnvironmentVariable("BE_ENV_CANARY_SECRET", null);
        }
    }

    /// <summary>S7: copy, cut and paste chords (and their Insert and Delete forms) are INVALID_ARGUMENTS; ordinary hotkeys still bind.</summary>
    /// <param name="keysJson">The keys array.</param>
    /// <param name="refused">True when the chord must be refused.</param>
    [Theory]
    [InlineData("[\"Control\",\"c\"]", true)]
    [InlineData("[\"Control\",\"C\"]", true)]
    [InlineData("[\"ctrl\",\"x\"]", true)]
    [InlineData("[\"Control\",\"v\"]", true)]
    [InlineData("[\"Meta\",\"c\"]", true)]
    [InlineData("[\"Meta\",\"x\"]", true)]
    [InlineData("[\"Meta\",\"v\"]", true)]
    [InlineData("[\"ControlOrMeta\",\"v\"]", true)]
    [InlineData("[\"Control\",\"KeyV\"]", true)]
    [InlineData("[\"Control\",\"Insert\"]", true)]
    [InlineData("[\"Shift\",\"Insert\"]", true)]
    [InlineData("[\"Shift\",\"Delete\"]", true)]
    [InlineData("[\"Control\",\"Shift\",\"v\"]", true)]
    [InlineData("[\"Control\",\"a\"]", false)]
    [InlineData("[\"Control\",\"z\"]", false)]
    [InlineData("[\"Enter\"]", false)]
    [InlineData("[\"Tab\"]", false)]
    [InlineData("[\"Shift\",\"Tab\"]", false)]
    [InlineData("[\"Escape\"]", false)]
    [InlineData("[\"Delete\"]", false)]
    [InlineData("[\"c\"]", false)]
    public void HotkeyClipboardChordsAreRefused(string keysJson, bool refused)
    {
        var bound = Bind("send_hotkey", "{\"keys\":" + keysJson + "}");

        if (refused)
        {
            Assert.False(bound.IsOk);
            Assert.Equal(BrowserErrorCodes.InvalidArguments, bound.ErrorCode);
        }
        else
        {
            Assert.True(bound.IsOk, bound.ErrorCode);
        }
    }

    /// <summary>S8: only "p" plus 32 lower-case hex digits is an engine profile name.</summary>
    /// <param name="name">The folder name.</param>
    /// <param name="expected">Whether it is the engine's own pattern.</param>
    [Theory]
    [InlineData("p0123456789abcdef0123456789abcdef", true)]
    [InlineData("p0123456789ABCDEF0123456789ABCDEF", false)]
    [InlineData("p0123456789abcdef0123456789abcde", false)]
    [InlineData("p0123456789abcdef0123456789abcdef0", false)]
    [InlineData("keep-me", false)]
    [InlineData("pictures", false)]
    [InlineData("Program Files", false)]
    [InlineData("", false)]
    public void ProfileFolderNamePattern(string name, bool expected) => Assert.Equal(expected, BrowserSessionService.IsProfileFolderName(name));

    /// <summary>S8: a filesystem root as work root refuses to purge (nothing is touched).</summary>
    [Fact]
    public void FilesystemRootIsNeverAWorkRoot()
    {
        var root = Path.GetPathRoot(Path.GetTempPath())!;
        var h = new RuntimeHarness(o => new BrowserEngineOptions { Enabled = true, WorkRoot = root, AllowedPorts = o.AllowedPorts });

        Assert.Throws<InvalidOperationException>(() => h.Sessions.PurgeWorkRoot());
    }
}
