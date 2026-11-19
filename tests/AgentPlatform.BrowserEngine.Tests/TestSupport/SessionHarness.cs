// File: SessionHarness.cs
// The live fixture and the per-test harness. BrowserLiveFixture starts the test site, the canaries and ONE Playwright engine (one driver) for the whole "browser-live" collection,
// so the tests share the expensive parts but nothing else. A SessionHarness gives one test its own session service, registry, work root, resolver and captured log, opens
// sessions through the REAL service (egress proxy, profile folder, Chromium) and runs commands on them. Disposing the harness closes every session it opened and deletes its work root.

using System.Collections.Concurrent;
using AgentPlatform.BrowserEngine.Application.Commands;
using AgentPlatform.BrowserEngine.Application.Policy;
using AgentPlatform.BrowserEngine.Application.Sessions;
using AgentPlatform.BrowserEngine.Domain;
using AgentPlatform.BrowserEngine.Infrastructure.Sessions;
using AgentPlatform.BrowserEngine.Playwright;
using AgentPlatform.BrowserEngine.Tests.Site;
using Microsoft.Extensions.Logging;
using Xunit;

namespace AgentPlatform.BrowserEngine.Tests.TestSupport;

/// <summary>Starts the site, the canaries and the engine once for all live tests.</summary>
public sealed class BrowserLiveFixture : IAsyncLifetime
{
    /// <summary>The test site.</summary>
    public BrowserTestSite? Site { get; private set; }

    /// <summary>The canaries.</summary>
    public CanaryListeners? Canaries { get; private set; }

    /// <summary>The engine (null when the browsers are not installed).</summary>
    public PlaywrightBrowserEngine? Engine { get; private set; }

    /// <summary>The captured log shared by the engine.</summary>
    public CapturingLoggerProvider Logs { get; } = new();

    /// <inheritdoc/>
    public async Task InitializeAsync()
    {
        if (!LiveSupport.BrowsersInstalled)
        {
            return;
        }

        Site = await BrowserTestSite.StartAsync().ConfigureAwait(false);
        Canaries = new CanaryListeners();
        var factory = LoggerFactory.Create(b => b.SetMinimumLevel(LogLevel.Trace).AddProvider(Logs));
        Engine = new PlaywrightBrowserEngine(LiveSupport.Options(Path.Combine(Path.GetTempPath(), "be-tests-engine")), new BrowserEnvironment("Test"), factory.CreateLogger<PlaywrightBrowserEngine>());
    }

    /// <inheritdoc/>
    public async Task DisposeAsync()
    {
        if (Engine is not null)
        {
            await Engine.DisposeAsync().ConfigureAwait(false);
        }

        Canaries?.Dispose();
        if (Site is not null)
        {
            await Site.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>Creates a harness with its own registry, work root and resolver.</summary>
    /// <param name="configure">Changes the engine options for this harness (limits, timeouts), or null.</param>
    /// <returns>The harness.</returns>
    public SessionHarness NewHarness(Func<BrowserEngineOptions, BrowserEngineOptions>? configure = null) => new(this, configure);
}

/// <summary>The collection that shares the fixture.</summary>
[CollectionDefinition("browser-live")]
public sealed class BrowserLiveCollection : ICollectionFixture<BrowserLiveFixture>
{
}

/// <summary>One test's sessions: own service, registry, work root and log.</summary>
public sealed class SessionHarness : IAsyncDisposable
{
    private readonly BrowserLiveFixture _fixture;
    private readonly ConcurrentBag<string> _opened = new();

    /// <summary>Creates the harness.</summary>
    /// <param name="fixture">The shared fixture.</param>
    /// <param name="configure">Changes the engine options, or null.</param>
    public SessionHarness(BrowserLiveFixture fixture, Func<BrowserEngineOptions, BrowserEngineOptions>? configure)
    {
        _fixture = fixture;
        WorkRoot = Path.Combine(Path.GetTempPath(), "be-tests-" + Guid.NewGuid().ToString("N"));
        Options = LiveSupport.Options(WorkRoot);
        if (configure is not null)
        {
            Options = configure(Options);
        }

        Registry = new BrowserSessionRegistry();
        Resolver = new TestHostResolver();
        Logs = new CapturingLoggerProvider();
        var factory = LoggerFactory.Create(b => b.SetMinimumLevel(LogLevel.Trace).AddProvider(Logs));
        Service = new BrowserSessionService(
            fixture.Engine!, Resolver, TestClassifier.Instance, Registry, new BrowserCapacityLimiter(Options, Registry), Options, new BrowserEnvironment("Test"),
            Audit = new RecordingAudit(), factory.CreateLogger<BrowserSessionService>(), new FixedMemoryProbe(long.MaxValue));
    }

    /// <summary>The audit records this harness collected.</summary>
    public RecordingAudit Audit { get; }

    /// <summary>The work root of this harness.</summary>
    public string WorkRoot { get; }

    /// <summary>The options in use.</summary>
    public BrowserEngineOptions Options { get; }

    /// <summary>The registry.</summary>
    public BrowserSessionRegistry Registry { get; }

    /// <summary>The resolver (override answers per test).</summary>
    public TestHostResolver Resolver { get; }

    /// <summary>The log captured for this harness.</summary>
    public CapturingLoggerProvider Logs { get; }

    /// <summary>The session service.</summary>
    public BrowserSessionService Service { get; }

    /// <summary>The test site.</summary>
    public BrowserTestSite Site => _fixture.Site!;

    /// <summary>The canaries.</summary>
    public CanaryListeners Canaries => _fixture.Canaries!;

    /// <summary>Opens a session through the real service and navigates to a page.</summary>
    /// <param name="startPath">The first page (path on allowed.test).</param>
    /// <param name="tenant">The tenant, or null for a new one.</param>
    /// <param name="run">The run, or null for a new one.</param>
    /// <param name="policy">The egress policy, or null for the default test policy.</param>
    /// <param name="skipFirstNavigation">True to open without loading a page.</param>
    /// <returns>The registered session entry.</returns>
    /// <param name="acceptDownloads">Whether downloads are on for this session.</param>
    /// <param name="hooks">Evidence settings, store and download audit, or null.</param>
    /// <param name="audit">The audit seam of this session (the harness default when null).</param>
    public async Task<BrowserSessionEntry> OpenAsync(string startPath = "/blank", Guid? tenant = null, Guid? run = null, BrowserEgressPolicy? policy = null, bool skipFirstNavigation = false, bool acceptDownloads = false, BrowserSessionHooks? hooks = null)
    {
        var binding = new BrowserSessionBinding(tenant ?? Guid.NewGuid(), Guid.NewGuid(), run ?? Guid.NewGuid(), Guid.NewGuid());
        var opened = await Service.OpenAsync(binding, Guid.NewGuid(), "node-1", BrowserSessionMode.PerRun, BrowserKind.Chromium, policy ?? TestPolicy.Create(), acceptDownloads, hooks, new BrowserAuditContext(binding.TenantId, binding.ProjectId, binding.RunId, "node-1", binding.ConnectionId, Guid.Empty), CancellationToken.None).ConfigureAwait(false)
            ?? throw new InvalidOperationException("capacity");
        _opened.Add(opened.Entry.Handle);
        if (!skipFirstNavigation)
        {
            var result = await opened.Entry.Session.ExecuteAsync(new NavigateCommand("http://allowed.test:7801" + startPath, LoadWait.Complete, 15_000, "open_browser"), CancellationToken.None).ConfigureAwait(false);
            Assert.True(result.IsOk, "first navigation failed: " + result.ErrorCode);
        }

        return opened.Entry;
    }

    /// <summary>Runs a command on a session.</summary>
    /// <param name="entry">The session.</param>
    /// <param name="command">The command.</param>
    /// <returns>The result.</returns>
    public Task<BrowserCommandResult> RunAsync(BrowserSessionEntry entry, BrowserCommand command) => entry.Session.ExecuteAsync(command, CancellationToken.None);

    /// <summary>Parses a selector into a target, failing the test when the grammar rejects it.</summary>
    /// <param name="selector">The selector text.</param>
    /// <returns>The target.</returns>
    public static BrowserTarget T(string selector)
    {
        Assert.True(BrowserTargetParser.TryParse(selector, out var target), "selector rejected: " + selector);
        return target;
    }

    /// <summary>Closes every session and deletes the work root.</summary>
    /// <returns>A task that completes when everything is closed.</returns>
    public async ValueTask DisposeAsync()
    {
        await Service.CloseAllAsync().ConfigureAwait(false);
        try
        {
            if (Directory.Exists(WorkRoot))
            {
                Directory.Delete(WorkRoot, true);
            }
        }
        catch (IOException)
        {
            // leftovers are removed by the OS temp cleanup
        }
    }
}

/// <summary>Captures every log line (message and structured values) for sink searches.</summary>
public sealed class CapturingLoggerProvider : ILoggerProvider
{
    private readonly ConcurrentQueue<string> _lines = new();

    /// <summary>Every captured line: category, level, formatted message, structured values and exception type.</summary>
    public IReadOnlyCollection<string> Lines => _lines.ToArray();

    /// <summary>All lines joined, for a substring search.</summary>
    public string Text => string.Join('\n', _lines);

    /// <inheritdoc/>
    public ILogger CreateLogger(string categoryName) => new CapturingLogger(categoryName, _lines);

    /// <inheritdoc/>
    public void Dispose()
    {
    }

    private sealed class CapturingLogger : ILogger
    {
        private readonly string _category;
        private readonly ConcurrentQueue<string> _lines;

        /// <summary>Creates a logger for one category over the shared line queue.</summary>
        public CapturingLogger(string category, ConcurrentQueue<string> lines)
        {
            _category = category;
            _lines = lines;
        }

        /// <summary>Scopes are not captured.</summary>
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        /// <summary>Every level is captured.</summary>
        public bool IsEnabled(LogLevel logLevel) => true;

        /// <summary>Captures the category, level, formatted message, structured values and exception type of one entry.</summary>
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            var values = state is IEnumerable<KeyValuePair<string, object?>> pairs ? string.Join(",", pairs.Select(p => p.Key + "=" + p.Value)) : string.Empty;
            _lines.Enqueue($"{_category}|{logLevel}|{formatter(state, exception)}|{values}|{exception?.GetType().Name}|{exception?.Message}");
        }
    }
}
