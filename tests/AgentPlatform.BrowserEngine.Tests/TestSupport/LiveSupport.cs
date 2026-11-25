// File: LiveSupport.cs
// Shared support for the [LIVE] tests (threat model "Test tags"): a real, version-pinned Chromium launched by the engine against the local test website. LiveFact skips a test
// when the browsers are not installed UNLESS AGENTPLATFORM_REQUIRE_LIVE=1, in which case a missing browser is a FAILURE (CI sets it). TestHostResolver answers the test host
// names so no test uses public DNS: allowed.test, login.test, cdn.test, frame.test and other.test map to the loopback address of the test site; metadata.test to the cloud
// metadata address; private.test to an RFC 1918 address; rebind.test to the site the first time and to 127.0.0.2 afterwards; anything else does not resolve. TestClassifier is the
// "test-only classifier hook": it treats exactly 127.0.0.1 (the test site) as public and everything else the platform refuses as private. TestPolicy registers blocked.test:7801
// as a platform endpoint, the fixed protection that stands in for the retired host list as the tests' "blocked" destination.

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

/// <summary>A live fact that needs a minimum of free RAM (the memory-bomb test, which runs with a small renderer heap cap). Free memory under the need: with AGENTPLATFORM_REQUIRE_LIVE=1 the test FAILS with a clear message
/// (never a silent skip) unless AGENTPLATFORM_SKIP_BOMB=1 is set explicitly (then it is skipped with that reason); without REQUIRE_LIVE it is skipped with a reason.</summary>
public sealed class LiveMemoryFactAttribute : FactAttribute
{
    /// <summary>The free memory the test needs, in megabytes: the browser, a 128 MB renderer heap and headroom (AGENTPLATFORM_BOMB_MIN_MB overrides it).</summary>
    public static readonly long RequiredMegabytes = long.TryParse(Environment.GetEnvironmentVariable("AGENTPLATFORM_BOMB_MIN_MB"), out var fromEnvironment) && fromEnvironment > 0 ? fromEnvironment : 600;

    /// <summary>Set when the memory is short under REQUIRE_LIVE without SKIP_BOMB: the test body calls <see cref="FailIfMemoryShort"/> and fails with this text.</summary>
    private static string? _shortage;

    /// <summary>Creates the attribute.</summary>
    /// <remarks>
    /// Steps:
    /// 1. Browsers missing: fail under REQUIRE_LIVE (Skip stays null and the test fails when it launches), else skip with a reason.
    /// 2. AGENTPLATFORM_SKIP_BOMB=1: skip with that reason.
    /// 3. Free memory under the need: under REQUIRE_LIVE remember the shortage so the body fails; otherwise skip with a reason.
    /// </remarks>
    public LiveMemoryFactAttribute()
    {
        if (!LiveSupport.BrowsersInstalled)
        {
            Skip = LiveSupport.RequireLive ? null : "Chromium is not installed (set AGENTPLATFORM_REQUIRE_LIVE=1 to make this a failure).";
            return;
        }

        if (Environment.GetEnvironmentVariable("AGENTPLATFORM_SKIP_BOMB") == "1")
        {
            Skip = "Skipped explicitly: AGENTPLATFORM_SKIP_BOMB=1.";
            return;
        }

        var free = new AgentPlatform.BrowserEngine.Infrastructure.Sessions.SystemFreeMemoryProbe().FreeMegabytes();
        if (free < RequiredMegabytes)
        {
            var message = $"The memory-bomb test needs about {RequiredMegabytes} MB of free RAM and {free} MB is free. Free memory, or set AGENTPLATFORM_SKIP_BOMB=1 to skip it explicitly.";
            if (LiveSupport.RequireLive)
            {
                _shortage = message;
            }
            else
            {
                Skip = "Skipped: " + message;
            }
        }
    }

    /// <summary>Fails the running test when the attribute found too little memory under REQUIRE_LIVE.</summary>
    public static void FailIfMemoryShort()
    {
        if (_shortage is not null)
        {
            throw new Xunit.Sdk.XunitException(_shortage);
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
        !address.Equals(IPAddress.Loopback) && new DefaultNetworkAddressClassifier(false).IsPrivateOrReserved(address));

    /// <summary>The production classifier over the platform's own classifier (no test hook).</summary>
    public static BrowserAddressClassifier Production { get; } = new(address => new DefaultNetworkAddressClassifier(false).IsPrivateOrReserved(address));
}

/// <summary>Builds the policies of the live tests.</summary>
/// <remarks>
/// There is no host list any more (owner decision 2026-11-20): the only refusals are the fixed protections. The live tests' "blocked" destination is therefore
/// <see cref="BlockedEndpoint"/>, registered as one of the PLATFORM'S OWN endpoints, which the policy refuses by name and port on every request (navigation, every redirect hop,
/// frame, subresource, popup, prefetch). blocked.test resolves to the same loopback listener as allowed.test, so a request that slipped past the refusal would reach the test site
/// and show up in its Host log: the refusal is the only thing keeping it out.
/// </remarks>
public static class TestPolicy
{
    /// <summary>Every name the test resolver knows, so the policy lets a request through to the classifier.</summary>
    public static readonly string[] KnownHosts = { "allowed.test", "login.test", "cdn.test", "frame.test", "other.test", "metadata.test", "private.test", "rebind.test" };

    /// <summary>The "blocked" destination of the live tests: a platform endpoint (host and port) the fixed protections refuse.</summary>
    public const string BlockedEndpoint = "blocked.test:7801";

    /// <summary>Creates a policy for the test site with plain http allowed (Test environment) and <see cref="BlockedEndpoint"/> as a platform endpoint.</summary>
    /// <param name="hosts">Retired (no host list exists): kept so callers need not change; the policy ignores it.</param>
    /// <returns>The policy.</returns>
    public static BrowserEgressPolicy Create(IEnumerable<string>? hosts = null)
    {
        _ = hosts;
        return new BrowserEgressPolicy(allowPlainHttp: true, isDevelopment: true, new AgentPlatform.CredentialHosts.Domain.PlatformEndpointSet(new[] { BlockedEndpoint }));
    }
}
