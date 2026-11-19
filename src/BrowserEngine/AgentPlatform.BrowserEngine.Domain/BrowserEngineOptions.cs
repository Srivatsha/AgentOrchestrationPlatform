// File: BrowserEngineOptions.cs
// Operator configuration of the Browser engine (configuration section "BrowserEngine"; threat model BE-C40, BE-C42, BE-C44, BE-C45, BE-C46). Configuration can
// choose only: where the browsers and work folders are, headed mode (Development only), the browser kinds, timeouts and limits, and the proxy port allow-list.
// It can NEVER choose a launch argument, a context option, a channel or a proxy bypass: those are constants in code. Every limit can only LOWER a platform maximum.

namespace AgentPlatform.BrowserEngine.Domain;

/// <summary>Options of the Browser engine.</summary>
public sealed class BrowserEngineOptions
{
    /// <summary>The configuration section name.</summary>
    public const string SectionName = "BrowserEngine";

    /// <summary>Whether this Runner offers the Browser engine at all. Default FALSE (deny by default): a real browser on the network is a heavy, security-sensitive capability, so an operator turns it on in the Runner's configuration; a Runner that is not enabled never reports the connector type, so the catalog never marks a browser operation Available because of it.</summary>
    public bool Enabled { get; init; }

    /// <summary>The folder the version-locked browsers were installed into (PLAYWRIGHT_BROWSERS_PATH); null means the process default. Browsers are never fetched at run time (BE-C46).</summary>
    public string? BrowsersPath { get; init; }

    /// <summary>The folder under which each session gets a fresh random profile folder (BE-C15). Null means a folder under the OS temp path. Leftover folders are purged at start (BE-C42).</summary>
    public string? WorkRoot { get; init; }

    /// <summary>Run with a visible window. Honoured only when the environment is exactly Development (BE-C40).</summary>
    public bool Headed { get; init; }

    /// <summary>Allow Firefox (E2). Chromium is the only kind that is required to pass the outbound matrix; Firefox is off by default and not implemented in this release.</summary>
    public bool EnableFirefox { get; init; }

    /// <summary>An upstream proxy. Not supported (R5, E6): when this is set the engine is not registered.</summary>
    public string? UpstreamProxy { get; init; }

    /// <summary>The destination ports a page may reach. Default 443; 80 only helps with plain http, which is Development and Test only (BE-C05).</summary>
    public IReadOnlyList<int> AllowedPorts { get; init; } = new[] { 443 };

    /// <summary>Concurrent sessions per Runner (BE-C44), at most the default.</summary>
    public int MaxSessionsPerRunner { get; init; } = BrowserLimits.DefaultSessionsPerRunner;

    /// <summary>Concurrent sessions per tenant (BE-C44).</summary>
    public int MaxSessionsPerTenant { get; init; } = BrowserLimits.DefaultSessionsPerTenant;

    /// <summary>Concurrent sessions per run (BE-C44).</summary>
    public int MaxSessionsPerRun { get; init; } = BrowserLimits.DefaultSessionsPerRun;

    /// <summary>Idle time before a session is closed, in seconds (BE-C42).</summary>
    public int IdleTimeoutSeconds { get; init; } = BrowserLimits.DefaultIdleSeconds;

    /// <summary>Longest life of a session, in seconds (BE-C42).</summary>
    public int MaxLifetimeSeconds { get; init; } = BrowserLimits.DefaultLifetimeSeconds;

    /// <summary>Time budget of one operation, in seconds (BE-C44).</summary>
    public int OperationTimeoutSeconds { get; init; } = BrowserLimits.DefaultOperationTimeoutSeconds;

    /// <summary>Pages (tabs) one session may hold (BE-C13, BE-C44).</summary>
    public int MaxPagesPerSession { get; init; } = BrowserLimits.DefaultPagesPerSession;

    /// <summary>How often the reaper looks for expired sessions, in seconds.</summary>
    public int ReaperIntervalSeconds { get; init; } = 15;

    /// <summary>The free physical memory, in megabytes, below which no browser is launched (BROWSER_BUSY, retryable; BE-C44). Default 512; 0 turns the check off.</summary>
    public int MinFreeMemoryMegabytes { get; init; } = 512;

    /// <summary>The byte budget of one session through its proxy, in megabytes (BE-C44). Default 256; it can only be lowered.</summary>
    public int SessionByteBudgetMegabytes { get; init; } = 256;

    /// <summary>The renderer JavaScript heap cap, in megabytes (BE-C44). Default and maximum 768; it can only be lowered (minimum 64).</summary>
    public int RendererHeapMegabytes { get; init; } = BrowserLimits.MaxRendererHeapMegabytes;

    /// <summary>The effective renderer heap cap (64 to 768 megabytes).</summary>
    /// <returns>The clamped value.</returns>
    public int EffectiveRendererHeapMegabytes() => Clamp(RendererHeapMegabytes, BrowserLimits.MinRendererHeapMegabytes, BrowserLimits.MaxRendererHeapMegabytes);

    /// <summary>Gets the effective per-session byte budget in bytes.</summary>
    /// <returns>1 MiB up to 256 MiB.</returns>
    public long EffectiveSessionByteBudget() => (long)Clamp(SessionByteBudgetMegabytes, 1, 256) * 1024 * 1024;

    /// <summary>The effective concurrent sessions per Runner (1 to the default).</summary>
    /// <returns>The clamped value.</returns>
    public int EffectiveSessionsPerRunner() => Clamp(MaxSessionsPerRunner, 1, BrowserLimits.DefaultSessionsPerRunner);

    /// <summary>The effective concurrent sessions per tenant (1 to the per-Runner value).</summary>
    /// <returns>The clamped value.</returns>
    public int EffectiveSessionsPerTenant() => Clamp(MaxSessionsPerTenant, 1, EffectiveSessionsPerRunner());

    /// <summary>The effective concurrent sessions per run (1 to the per-tenant value).</summary>
    /// <returns>The clamped value.</returns>
    public int EffectiveSessionsPerRun() => Clamp(MaxSessionsPerRun, 1, EffectiveSessionsPerTenant());

    /// <summary>The effective idle timeout (1 second to 30 minutes).</summary>
    /// <returns>The clamped value.</returns>
    public TimeSpan EffectiveIdleTimeout() => TimeSpan.FromSeconds(Clamp(IdleTimeoutSeconds, 1, BrowserLimits.MaxIdleSeconds));

    /// <summary>The effective maximum lifetime (1 second to 2 hours).</summary>
    /// <returns>The clamped value.</returns>
    public TimeSpan EffectiveMaxLifetime() => TimeSpan.FromSeconds(Clamp(MaxLifetimeSeconds, 1, BrowserLimits.MaxLifetimeSeconds));

    /// <summary>The effective operation time budget (1 to 120 seconds).</summary>
    /// <returns>The clamped value.</returns>
    public int EffectiveOperationTimeoutSeconds() => Clamp(OperationTimeoutSeconds, 1, BrowserLimits.MaxOperationTimeoutSeconds);

    /// <summary>The effective pages per session (1 to the default).</summary>
    /// <returns>The clamped value.</returns>
    public int EffectivePagesPerSession() => Clamp(MaxPagesPerSession, 1, BrowserLimits.DefaultPagesPerSession);

    /// <summary>The allowed destination ports with duplicates and out-of-range values removed; empty falls back to 443 only.</summary>
    /// <returns>The ports.</returns>
    public IReadOnlyList<int> EffectiveAllowedPorts()
    {
        var ports = AllowedPorts.Where(p => p is >= 1 and <= 65535).Distinct().ToArray();
        return ports.Length == 0 ? new[] { 443 } : ports;
    }

    /// <summary>Limits a value to the inclusive range min..max.</summary>
    private static int Clamp(int value, int min, int max) => Math.Min(Math.Max(value, min), max);
}

/// <summary>The environment name the engine was composed for, used for the Development and Test only rules (plain http, headed mode).</summary>
/// <param name="Name">The environment name; anything else than exactly Development or Test is treated as production.</param>
public sealed record BrowserEnvironment(string Name)
{
    /// <summary>True when plain http and ws are allowed (exactly Development or Test, ordinal).</summary>
    public bool AllowsPlainHttp => Name is "Development" or "Test";

    /// <summary>True when headed mode may be honoured (exactly Development).</summary>
    public bool AllowsHeaded => Name == "Development";
}
