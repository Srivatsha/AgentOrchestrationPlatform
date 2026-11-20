// File: PlaywrightBrowserEngine.cs
// The Playwright implementation of the engine seam (the ONLY engine implementation; BE-C53). One Playwright driver per process is started lazily on the first launch
// (inside the kill-on-close job, BE-C41); each session then gets its OWN Chromium process with ONE context in a fresh profile folder (BE-C15, section 7.2), launched with
// the constant profile of BrowserLaunchProfile behind the session's egress proxy. The engine:
//   * never installs or downloads browsers (BE-C46): the version-locked browsers must already be in PLAYWRIGHT_BROWSERS_PATH; without them IsAvailable is false and the
//     engine is not registered;
//   * never calls Microsoft.Playwright.Program.Main or any install API;
//   * maps every Playwright failure to a stable code (BE-C25): the launch throws BrowserEngineException(BROWSER_LAUNCH_FAILED) and never carries driver text.
// Windows and Linux are supported; Chromium is the only kind (E2).

using AgentPlatform.BrowserEngine.Application.Sessions;
using AgentPlatform.BrowserEngine.Domain;
using Microsoft.Extensions.Logging;
using Microsoft.Playwright;

namespace AgentPlatform.BrowserEngine.Playwright;

/// <summary>Launches Chromium sessions through Playwright.</summary>
public sealed class PlaywrightBrowserEngine : IBrowserEngine, IAsyncDisposable, IDisposable
{
    private readonly BrowserEngineOptions _options;
    private readonly BrowserEnvironment _environment;
    private readonly ILogger<PlaywrightBrowserEngine> _logger;
    private readonly SemaphoreSlim _driverGate = new(1, 1);
    private IPlaywright? _playwright;

    /// <summary>Creates the engine.</summary>
    /// <param name="options">The operator options (browsers path, headed).</param>
    /// <param name="environment">The environment the host runs in.</param>
    /// <param name="logger">Logger (codes and ids only).</param>
    public PlaywrightBrowserEngine(BrowserEngineOptions options, BrowserEnvironment environment, ILogger<PlaywrightBrowserEngine> logger)
    {
        _options = options;
        _environment = environment;
        _logger = logger;
    }

    /// <summary>Test-only switch (internal): turns the second layer (route checks) off so a test can prove the egress proxy alone holds (BE-C02). Never reachable from configuration.</summary>
    internal bool RouteLayerEnabled { get; set; } = true;

    /// <summary>The folder the browsers are installed in: the configured one, else Playwright's default per-user folder.</summary>
    /// <returns>The folder path.</returns>
    public string ResolveBrowsersPath() =>
        !string.IsNullOrWhiteSpace(_options.BrowsersPath)
            ? Path.GetFullPath(_options.BrowsersPath)
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ms-playwright");

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Look for a chromium-* folder in the browsers path (the install step of BE-C46 puts it there); none means BROWSERS_MISSING.
    /// </remarks>
    public bool IsAvailable(out string? reason)
    {
        var path = ResolveBrowsersPath();
        var present = Directory.Exists(path) && Directory.EnumerateDirectories(path, "chromium*").Any();
        reason = present ? null : "BROWSERS_MISSING";
        return present;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Refuse any kind other than Chromium.
    /// 2. Start the driver once (kill-on-close job first, browsers path set, download of browsers disabled).
    /// 3. Launch a persistent context in the session's profile folder with the constant profile; headed only for Development with the operator flag.
    /// 4. Wrap it in a session; any failure is logged by exception type only and mapped to BROWSER_LAUNCH_FAILED.
    /// </remarks>
    public async Task<IBrowserSession> LaunchAsync(BrowserLaunchRequest request, CancellationToken cancellationToken)
    {
        if (request.Kind != BrowserKind.Chromium)
        {
            throw new BrowserEngineException(BrowserErrorCodes.BrowserNotSupported);
        }

        try
        {
            var playwright = await GetDriverAsync().ConfigureAwait(false);
            var headed = _options.Headed && _environment.AllowsHeaded;
            Directory.CreateDirectory(request.ProfileDirectory);
            var context = await playwright.Chromium.LaunchPersistentContextAsync(request.ProfileDirectory, BrowserLaunchProfile.Build(request, headed)).ConfigureAwait(false);
            var session = new PlaywrightBrowserSession(context, request, _logger, RouteLayerEnabled);
            await session.InitialiseAsync().ConfigureAwait(false);
            return session;
        }
        catch (BrowserEngineException)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError("Browser session {Session} could not be launched ({FailureType}).", request.SessionLabel, ex.GetType().Name);
            throw new BrowserEngineException(BrowserErrorCodes.LaunchFailed);
        }
    }

    /// <summary>Starts the shared driver on first use.</summary>
    private async Task<IPlaywright> GetDriverAsync()
    {
        if (_playwright is not null)
        {
            return _playwright;
        }

        await _driverGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_playwright is null)
            {
                BrowserProcessJob.EnsureStarted();
                if (PlaywrightDriverEnvironment.StripFromProcess() is var stripped and > 0)
                {
                    _logger.LogWarning("{Count} driver debug variable(s) were removed from the environment before the Playwright driver started.", stripped); // BE-C27: names and values are never logged
                }

                Environment.SetEnvironmentVariable("PLAYWRIGHT_BROWSERS_PATH", ResolveBrowsersPath());
                Environment.SetEnvironmentVariable("PLAYWRIGHT_SKIP_BROWSER_DOWNLOAD", "1");
                _playwright = await Microsoft.Playwright.Playwright.CreateAsync().ConfigureAwait(false);
            }

            return _playwright;
        }
        finally
        {
            _driverGate.Release();
        }
    }

    /// <summary>Stops the driver synchronously (a container that is disposed with Dispose rather than DisposeAsync). Every session must already be closed.</summary>
    public void Dispose()
    {
        _playwright?.Dispose();
        _playwright = null;
    }

    /// <summary>Stops the driver (every session must already be closed).</summary>
    /// <returns>A task that completes when the driver has stopped.</returns>
    public ValueTask DisposeAsync()
    {
        _playwright?.Dispose();
        _playwright = null;
        return ValueTask.CompletedTask;
    }
}
