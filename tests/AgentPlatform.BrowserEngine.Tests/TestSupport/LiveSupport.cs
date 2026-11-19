// File: LiveSupport.cs
// Shared support for the [LIVE] tests (threat model "Test tags"): a real, version-pinned Chromium launched by the engine against the local test website. LiveFact skips a test
// when the browsers are not installed UNLESS AGENTPLATFORM_REQUIRE_LIVE=1, in which case a missing browser is a FAILURE (CI sets it). TestHostResolver answers the test host
// names so no test uses public DNS: allowed.test, login.test, cdn.test, frame.test and other.test map to the loopback address of the test site; metadata.test to the cloud
// metadata address; private.test to an RFC 1918 address; rebind.test to the site the first time and to 127.0.0.2 afterwards; anything else does not resolve. TestClassifier is the
// "test-only classifier hook": it treats exactly 127.0.0.1 (the test site) as public and everything else the platform refuses as private.

using System.Net;
using System.Runtime.CompilerServices;
using AgentPlatform.AgentToolkit.Infrastructure.Security;
using AgentPlatform.BrowserEngine.Application.Network;
using AgentPlatform.BrowserEngine.Application.Policy;
using AgentPlatform.BrowserEngine.Domain;
using AgentPlatform.BrowserEngine.Playwright;
using Xunit;

namespace AgentPlatform.BrowserEngine.Tests.TestSupport;

/// <summary>A fact that needs the real browsers.</summary>
public sealed class LiveFactAttribute : FactAttribute
{
    /// <summary>Creates the attribute; sets Skip when the browsers are missing and live tests are not required.</summary>
    public LiveFactAttribute()
    {
        if (!LiveSupport.BrowsersInstalled)
        {
            Skip = LiveSupport.RequireLive ? null : "Chromium is not installed (set AGENTPLATFORM_REQUIRE_LIVE=1 to make this a failure).";
        }
    }
}

/// <summary>A theory that needs the real browsers (skipped when they are missing unless AGENTPLATFORM_REQUIRE_LIVE=1).</summary>
public sealed class LiveTheoryAttribute : TheoryAttribute
{
    /// <summary>Creates the attribute; sets Skip when the browsers are missing and live tests are not required.</summary>
    public LiveTheoryAttribute()
    {
        if (!LiveSupport.BrowsersInstalled)
        {
            Skip = LiveSupport.RequireLive ? null : "Chromium is not installed (set AGENTPLATFORM_REQUIRE_LIVE=1 to make this a failure).";
        }
    }
}

/// <summary>A live fact that needs Windows (a job-object containment test): on another platform it is SKIPPED with a reason, never a silent pass.</summary>
public sealed class WindowsLiveFactAttribute : FactAttribute
{
    /// <summary>Creates the attribute; sets Skip when the platform is not Windows or the browsers are missing and live tests are not required.</summary>
    public WindowsLiveFactAttribute()
    {
        if (!OperatingSystem.IsWindows())
        {
            Skip = "Windows only: on Linux the container is the containment (job objects do not exist), so this test proves nothing there.";
        }
        else if (!LiveSupport.BrowsersInstalled)
        {
            Skip = LiveSupport.RequireLive ? null : "Chromium is not installed (set AGENTPLATFORM_REQUIRE_LIVE=1 to make this a failure).";
        }
    }
}

/// <summary>A live fact that needs a minimum of free RAM (a memory-bomb test). With too little free memory it is SKIPPED with an explicit reason, also under AGENTPLATFORM_REQUIRE_LIVE (an exhausted box would hang, which helps nobody).</summary>
public sealed class LiveMemoryFactAttribute : FactAttribute
{
    /// <summary>The free memory the test needs, in megabytes (AGENTPLATFORM_BOMB_MIN_MB lowers it for a deliberate run on a small machine).</summary>
    public static readonly long RequiredMegabytes = long.TryParse(Environment.GetEnvironmentVariable("AGENTPLATFORM_BOMB_MIN_MB"), out var fromEnvironment) && fromEnvironment > 0 ? fromEnvironment : 3000;

    /// <summary>Creates the attribute; sets Skip when the browsers are missing (and not required) or the free memory is under the requirement.</summary>
    public LiveMemoryFactAttribute()
    {
        if (!LiveSupport.BrowsersInstalled)
        {
            Skip = LiveSupport.RequireLive ? null : "Chromium is not installed (set AGENTPLATFORM_REQUIRE_LIVE=1 to make this a failure).";
            return;
        }

        var free = new AgentPlatform.BrowserEngine.Infrastructure.Sessions.SystemFreeMemoryProbe().FreeMegabytes();
        if (free < RequiredMegabytes)
        {
            Skip = $"Skipped: this test makes a renderer allocate until it crashes and needs about {RequiredMegabytes} MB of free RAM; {free} MB is free.";
        }
    }
}

/// <summary>Locations and switches for live tests.</summary>
public static class LiveSupport
{
    /// <summary>True when AGENTPLATFORM_REQUIRE_LIVE is 1: a missing browser fails instead of skipping.</summary>
    public static bool RequireLive => Environment.GetEnvironmentVariable("AGENTPLATFORM_REQUIRE_LIVE") == "1";

    /// <summary>The browsers folder: PLAYWRIGHT_BROWSERS_PATH, else the git-ignored .browsers folder at the repository root.</summary>
    public static string BrowsersPath { get; } = FindBrowsersPath();

    /// <summary>True when a chromium folder exists in <see cref="BrowsersPath"/>.</summary>
    public static bool BrowsersInstalled => Directory.Exists(BrowsersPath) && Directory.EnumerateDirectories(BrowsersPath, "chromium*").Any();

    /// <summary>Finds the browsers folder: the environment variable, else the git-ignored .browsers folder at the repository root, else beside the test build.</summary>
    private static string FindBrowsersPath()
    {
        var fromEnvironment = Environment.GetEnvironmentVariable("PLAYWRIGHT_BROWSERS_PATH");
        if (!string.IsNullOrWhiteSpace(fromEnvironment))
        {
            return fromEnvironment;
        }

        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, ".browsers");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }
        }

        return Path.Combine(AppContext.BaseDirectory, ".browsers");
    }

    /// <summary>The engine options the live tests use: the located browsers, a fresh work root, short reaper interval.</summary>
    /// <param name="workRoot">The profile root for this harness.</param>
    /// <returns>The options.</returns>
    public static BrowserEngineOptions Options(string workRoot) => new()
    {
        Enabled = true,
        BrowsersPath = BrowsersPath,
        WorkRoot = workRoot,
        AllowedPorts = new[] { 7801, 7802, 7803 },
        MaxSessionsPerRunner = 4,
        MaxSessionsPerTenant = 4,
        MaxSessionsPerRun = 4,
        OperationTimeoutSeconds = 20,
        ReaperIntervalSeconds = 1,
    };
}

/// <summary>Answers the test host names; everything else does not resolve.</summary>
public sealed class TestHostResolver : IBrowserHostResolver
{
    private readonly Dictionary<string, int> _calls = new(StringComparer.Ordinal);
    private readonly object _gate = new();

    /// <summary>Names that resolve to the test site's loopback address.</summary>
    public static readonly string[] SiteNames = { "allowed.test", "login.test", "cdn.test", "frame.test", "other.test", "blocked.test" };

    /// <summary>Overrides for single tests: a name and the answers to give.</summary>
    public Dictionary<string, Func<int, IReadOnlyList<IPAddress>>> Overrides { get; } = new(StringComparer.Ordinal);

    /// <summary>The number of lookups per host.</summary>
    /// <param name="host">The host.</param>
    /// <returns>The count.</returns>
    public int Calls(string host)
    {
        lock (_gate)
        {
            return _calls.GetValueOrDefault(host);
        }
    }

    /// <inheritdoc/>
    public Task<IReadOnlyList<IPAddress>> ResolveAsync(string host, CancellationToken cancellationToken)
    {
        int call;
        lock (_gate)
        {
            call = _calls[host] = _calls.GetValueOrDefault(host) + 1;
        }

        if (Overrides.TryGetValue(host, out var answer))
        {
            return Task.FromResult(answer(call));
        }

        IReadOnlyList<IPAddress> result = host switch
        {
            _ when SiteNames.Contains(host) => new[] { IPAddress.Loopback },
            "metadata.test" => new[] { IPAddress.Parse("169.254.169.254") },
            "private.test" => new[] { IPAddress.Parse("10.0.0.5") },
            "rebind.test" => call == 1 ? new[] { IPAddress.Loopback } : new[] { IPAddress.Parse("127.0.0.2") },
            _ => Array.Empty<IPAddress>(),
        };
        return Task.FromResult(result);
    }
}

/// <summary>The test classifier hook: 127.0.0.1 (the test site) is public, everything else follows the platform rules.</summary>
public static class TestClassifier
{
    /// <summary>The browser-path classifier used by the live tests.</summary>
    public static BrowserAddressClassifier Instance { get; } = new(address =>
        !address.Equals(IPAddress.Loopback) && new DefaultNetworkAddressClassifier().IsPrivateOrReserved(address));

    /// <summary>The production classifier over the platform's own classifier (no test hook).</summary>
    public static BrowserAddressClassifier Production { get; } = new(address => new DefaultNetworkAddressClassifier().IsPrivateOrReserved(address));
}

/// <summary>Builds the policies of the live tests.</summary>
public static class TestPolicy
{
    /// <summary>Every name the test resolver knows, so the policy lets a request through to the classifier.</summary>
    public static readonly string[] KnownHosts = { "allowed.test", "login.test", "cdn.test", "frame.test", "other.test", "metadata.test", "private.test", "rebind.test" };

    /// <summary>Creates a policy for the test site with plain http allowed (Test environment).</summary>
    /// <param name="hosts">The connection and operator host list (both the same); null means the known hosts.</param>
    /// <returns>The policy.</returns>
    public static BrowserEgressPolicy Create(IEnumerable<string>? hosts = null)
    {
        var list = (hosts ?? KnownHosts).ToArray();
        return new BrowserEgressPolicy(list, list, new[] { 7801, 7802, 7803 }, allowPlainHttp: true);
    }
}
