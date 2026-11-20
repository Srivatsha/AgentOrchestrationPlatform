// File: BrowserLaunchProfile.cs
// The fixed launch profile of a browser session (BE-C02, BE-C03, BE-C04, BE-C09, BE-C10, BE-C11, BE-C14, BE-C39, BE-C40, BE-C45). EVERY launch argument and EVERY context
// option is a constant in this file: no configuration value, tool argument or model output can add, remove or change one. The pieces:
//   * the browser can reach nothing except the session's egress proxy: Proxy with Bypass "<-loopback>" (removes Chromium's implicit loopback bypass, T2) and a
//     per-session credential (BE-C02), and --host-resolver-rules that make EVERY name unresolvable except the proxy's own IP literal (BE-C03, T1);
//   * background networking, component update, sync, pings, DNS prefetch and prerender are off (BE-C04, BE-C11); QUIC and non-proxied WebRTC UDP are off (BE-C10);
//   * the sandbox is ON (ChromiumSandbox = true; no --no-sandbox, BE-C39); no extension, no remote-debugging port (Playwright uses its pipe), no channel and no system
//     browser (BE-C45); default arguments are never ignored (BE-C40);
//   * context options: IgnoreHTTPSErrors false, BypassCSP false, JavaScript on, no permissions, no geolocation, no HTTP credentials, no extra headers, no video, no
//     HAR, service workers blocked (BE-C09), downloads accepted only when the connection revision says so (BE-C14);
//   * headed only when the environment is exactly Development and the operator asked for it (BE-C40).
// The user data directory is the session's fresh random folder under the work root (BE-C15).

using AgentPlatform.BrowserEngine.Application.Sessions;
using AgentPlatform.BrowserEngine.Domain;
using Microsoft.Playwright;

namespace AgentPlatform.BrowserEngine.Playwright;

/// <summary>Builds the constant launch options of a session.</summary>
public static class BrowserLaunchProfile
{
    /// <summary>The proxy bypass rule: remove the implicit bypass of loopback, so a page cannot reach Runner-local services directly (BE-C02, T2).</summary>
    public const string ProxyBypass = "<-loopback>";

    /// <summary>The host resolver rules: map every name to NOTFOUND except the proxy's loopback IP literal (BE-C03).</summary>
    public const string HostResolverRules = "--host-resolver-rules=MAP * ~NOTFOUND , EXCLUDE 127.0.0.1";

    /// <summary>The init script every page and frame runs first: removes the channels that bypass the proxy (BE-C10). A constant; nothing is interpolated.</summary>
    public const string InitScript =
        "(() => { for (const name of ['RTCPeerConnection','webkitRTCPeerConnection','RTCDataChannel','RTCSessionDescription','RTCIceCandidate','WebTransport']) { " +
        "try { Object.defineProperty(window, name, { value: undefined, configurable: false, writable: false }); } catch (e) { } } })();";

    /// <summary>The constant Chromium arguments (BE-C03, BE-C04, BE-C10, BE-C11, BE-C40).</summary>
    public static readonly IReadOnlyList<string> Arguments = new[]
    {
        HostResolverRules,
        "--dns-prefetch-disable",
        "--disable-background-networking",
        "--disable-component-update",
        "--disable-domain-reliability",
        "--disable-sync",
        "--no-pings",
        "--metrics-recording-only",
        "--disable-client-side-phishing-detection",
        "--safebrowsing-disable-auto-update",
        "--disable-extensions",
        "--disable-quic",
        "--force-webrtc-ip-handling-policy=disable_non_proxied_udp",
        "--webrtc-ip-handling-policy=disable_non_proxied_udp",
        "--disable-features=OptimizationHints,MediaRouter,DialMediaRouteProvider,Translate,AutofillServerCommunication,InterestFeedContentSuggestions,CertificateTransparencyComponentUpdater,Prerender2,SpeculationRulesPrefetchProxy,NetworkPrediction",
        "--js-flags=--max-old-space-size=768", // BE-C44: a page that allocates without limit crashes its renderer (reported as BROWSER_RESOURCE_LIMIT) instead of exhausting the Runner
        "--no-first-run",
        "--no-default-browser-check",
    };

    /// <summary>The variables the browser process may inherit from the Runner (S6): none of them carries a secret; everything else (connection strings, tokens, dev credentials) is dropped.</summary>
    public static readonly IReadOnlyList<string> InheritedEnvironment = new[]
    {
        "LANG", "LC_ALL", "TZ", "FONTCONFIG_PATH", "FONTCONFIG_FILE", "XDG_DATA_DIRS", "XDG_CONFIG_DIRS", "XDG_RUNTIME_DIR", "XDG_SESSION_TYPE", "PATH", "SystemRoot", "windir", "DISPLAY", "WAYLAND_DISPLAY",
    };

    /// <summary>The variables set to the session's profile folder, so the browser writes temporary data nowhere else.</summary>
    public static readonly IReadOnlyList<string> ProfileEnvironment = new[] { "HOME", "TMPDIR", "TEMP", "TMP", "USERPROFILE" };

    /// <summary>Builds the allow-listed environment of the browser process.</summary>
    /// <param name="profileDirectory">The session's profile folder.</param>
    /// <param name="get">Reads a variable of the Runner's own environment (null when unset).</param>
    /// <returns>Only the keys of <see cref="ProfileEnvironment"/> (set to the profile folder) and the set keys of <see cref="InheritedEnvironment"/>.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Point HOME, TMPDIR, TEMP, TMP and USERPROFILE at the profile folder.
    /// 2. Copy each allow-listed variable that is set and non-empty from the Runner; nothing else is ever copied.
    /// </remarks>
    public static Dictionary<string, string> BuildEnvironment(string profileDirectory, Func<string, string?> get)
    {
        var env = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var name in ProfileEnvironment)
        {
            env[name] = profileDirectory;
        }

        foreach (var name in InheritedEnvironment)
        {
            if (get(name) is { Length: > 0 } value)
            {
                env[name] = value;
            }
        }

        return env;
    }

    /// <summary>The Chromium arguments with the renderer heap cap of the session.</summary>
    /// <param name="rendererHeapMegabytes">The requested cap in megabytes.</param>
    /// <returns>The constant arguments, the js-flags argument replaced by the cap clamped to 64..768 (it can only be lowered from the default).</returns>
    /// <remarks>
    /// Steps:
    /// 1. Clamp the cap to BrowserLimits.MinRendererHeapMegabytes..MaxRendererHeapMegabytes.
    /// 2. Copy the constant arguments, replacing the js-flags one.
    /// </remarks>
    public static string[] ArgumentsFor(int rendererHeapMegabytes)
    {
        var cap = Math.Min(Math.Max(rendererHeapMegabytes, BrowserLimits.MinRendererHeapMegabytes), BrowserLimits.MaxRendererHeapMegabytes);
        return Arguments.Select(a => a.StartsWith("--js-flags=", StringComparison.Ordinal) ? "--js-flags=--max-old-space-size=" + cap.ToString(System.Globalization.CultureInfo.InvariantCulture) : a).ToArray();
    }

    /// <summary>Builds the launch options of one session.</summary>
    /// <param name="request">The launch request (decided by platform code).</param>
    /// <param name="headed">True only when the environment allows it and the operator asked for it; the caller computes this, this method applies it as given.</param>
    /// <returns>The options with every field fixed or taken from the request's proxy and profile.</returns>
    public static BrowserTypeLaunchPersistentContextOptions Build(BrowserLaunchRequest request, bool headed)
    {
        ArgumentNullException.ThrowIfNull(request);
        return new BrowserTypeLaunchPersistentContextOptions
        {
            Headless = !headed,
            ChromiumSandbox = true,
            Args = ArgumentsFor(request.RendererHeapMegabytes),
            Env = BuildEnvironment(request.ProfileDirectory, Environment.GetEnvironmentVariable),
            Proxy = new Proxy
            {
                Server = $"http://{request.ProxyHost}:{request.ProxyPort}",
                Bypass = ProxyBypass,
                Username = request.ProxyUsername,
                Password = request.ProxyPassword,
            },
            AcceptDownloads = request.AcceptDownloads,
            DownloadsPath = Path.Combine(request.ProfileDirectory, "downloads"),
            IgnoreHTTPSErrors = false,
            BypassCSP = false,
            JavaScriptEnabled = true,
            ServiceWorkers = ServiceWorkerPolicy.Block,
            Permissions = Array.Empty<string>(),
            ViewportSize = new ViewportSize { Width = 1280, Height = 800 },
            Timeout = 60_000,
        };
    }
}
