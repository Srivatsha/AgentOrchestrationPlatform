// File: IBrowserEngine.cs
// The engine seam (BE-C53): everything the rest of the platform knows about a real browser. The Playwright adapter (the ONLY project that references the
// Playwright package) implements it; nothing above it names a Playwright type. A session is one browser PROCESS with ONE context in a fresh profile folder (BE-C15),
// reached only through a per-session egress proxy (BE-C02). The engine never receives a URL, selector or text except inside a validated command.

using AgentPlatform.BrowserEngine.Application.Commands;
using AgentPlatform.BrowserEngine.Application.Network;
using AgentPlatform.BrowserEngine.Application.Policy;
using AgentPlatform.BrowserEngine.Domain;

namespace AgentPlatform.BrowserEngine.Application.Sessions;

/// <summary>The browser kinds the engine can launch.</summary>
public enum BrowserKind
{
    /// <summary>Playwright's bundled, version-pinned Chromium (what the catalog's chrome maps to, E2).</summary>
    Chromium = 0,
}

/// <summary>Everything the engine needs to launch one session; every field is decided by platform code, none comes from the model (BE-C14, BE-C40).</summary>
/// <param name="SessionLabel">The first 8 characters of the session handle, for log lines.</param>
/// <param name="ProfileDirectory">The fresh random profile folder under the work root (created by the session service, deleted at close).</param>
/// <param name="ProxyHost">The loopback address of the session's egress proxy.</param>
/// <param name="ProxyPort">The proxy's port.</param>
/// <param name="ProxyUsername">The per-session proxy user name.</param>
/// <param name="ProxyPassword">The per-session random proxy credential (BE-C02).</param>
/// <param name="Kind">The browser kind.</param>
/// <param name="Headed">True only in Development with BrowserEngine:Headed (BE-C40).</param>
/// <param name="AcceptDownloads">From the connection revision (default false).</param>
/// <param name="Policy">The session's egress policy, used by the route layer and the page-URL checks.</param>
/// <param name="Observer">Receives refusals and counts.</param>
/// <param name="MaxPages">The most pages the session may hold (BE-C13).</param>
/// <param name="Hooks">What the session needs from the platform (evidence, downloads, budgets); null for none.</param>
/// <param name="RendererHeapMegabytes">The renderer's JavaScript heap cap in megabytes (BE-C44); the launch profile clamps it to 64..768, so it can only be lowered.</param>
public sealed record BrowserLaunchRequest(
    string SessionLabel, string ProfileDirectory, string ProxyHost, int ProxyPort, string ProxyUsername, string ProxyPassword, BrowserKind Kind, bool Headed, bool AcceptDownloads,
    BrowserEgressPolicy Policy, EgressObserver Observer, int MaxPages, BrowserSessionHooks? Hooks = null, int RendererHeapMegabytes = BrowserLimits.MaxRendererHeapMegabytes);

/// <summary>The evidence settings of the connection revision (BE-C32): screenshot on failure (default on), per step (off), trace (off). Never set from tool arguments.</summary>
/// <param name="ScreenshotOnFailure">Take a (masked) screenshot when a command fails.</param>
/// <param name="ScreenshotPerStep">Take a (masked) screenshot after every command.</param>
/// <param name="Trace">Record a Playwright trace until the first secure typing (BE-C30).</param>
public sealed record BrowserEvidenceSettings(bool ScreenshotOnFailure = true, bool ScreenshotPerStep = false, bool Trace = false);

/// <summary>What a session needs from the platform while it runs: where its evidence and downloads are stored, the audit of downloads, and the limits that only the platform knows.</summary>
public sealed class BrowserSessionHooks
{
    /// <summary>Gets the evidence settings.</summary>
    public BrowserEvidenceSettings Evidence { get; init; } = new();

    /// <summary>Gets the store function for screenshots, traces and downloads; null disables evidence and downloads.</summary>
    public Func<Execution.BrowserArtifactKind, byte[], CancellationToken, Task<Execution.BrowserEvidenceResult>>? StoreArtifact { get; init; }

    /// <summary>Gets the audit of a stored or refused download (artifact id, size, source host, reason).</summary>
    public Func<Guid?, long, string, string?, Task>? DownloadAudit { get; init; }

    /// <summary>Gets the per-session byte budget through the proxy (BE-C44); 0 means the default 256 MiB.</summary>
    public long ByteBudget { get; init; }
}

/// <summary>Launches browser sessions.</summary>
public interface IBrowserEngine
{
    /// <summary>Tells whether the engine can launch (the version-locked browsers are installed).</summary>
    /// <param name="reason">A fixed reason code when not available (BROWSERS_MISSING), else null.</param>
    /// <returns>True when sessions can be launched.</returns>
    bool IsAvailable(out string? reason);

    /// <summary>Launches one session: one browser process, one context, the fixed profile, behind the proxy.</summary>
    /// <param name="request">The launch request.</param>
    /// <param name="cancellationToken">Cancels the launch.</param>
    /// <returns>The session. Throws <see cref="BrowserEngineException"/> with a stable code on failure; never an exception that carries driver text.</returns>
    Task<IBrowserSession> LaunchAsync(BrowserLaunchRequest request, CancellationToken cancellationToken);
}

/// <summary>One running browser session.</summary>
public interface IBrowserSession : IAsyncDisposable
{
    /// <summary>The number of open pages (tabs).</summary>
    int PageCount { get; }

    /// <summary>The URL of the current page as the browser reports it, or null when unknown (a pre-check only; the check at the moment of typing is the authority).</summary>
    string? CurrentUrl => null;

    /// <summary>Raised once when the browser behind the session was lost (the process exited or crashed, or the connection to the driver ended) and the session was not closed on purpose. The owner closes whatever is left; nothing reopens the session. The default does nothing.</summary>
    event Action? Lost
    {
        add { }
        remove { }
    }

    /// <summary>Executes one command on the current page. Never throws for a page, driver or policy failure: it returns a result with a stable code (BE-C25).</summary>
    /// <param name="command">The command.</param>
    /// <param name="cancellationToken">Cancels the command.</param>
    /// <returns>The result.</returns>
    Task<BrowserCommandResult> ExecuteAsync(BrowserCommand command, CancellationToken cancellationToken);

    /// <summary>Closes the context and the browser, ends the process tree. Idempotent; never throws.</summary>
    /// <returns>A task that completes when the browser is gone.</returns>
    Task CloseAsync();
}

/// <summary>A launch failure carrying only a stable code (BE-C25).</summary>
public sealed class BrowserEngineException : Exception
{
    /// <summary>Creates the exception.</summary>
    /// <param name="code">The stable code.</param>
    public BrowserEngineException(string code) : base(code)
    {
        Code = code;
    }

    /// <summary>The stable code.</summary>
    public string Code { get; }
}
