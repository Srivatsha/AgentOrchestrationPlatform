// File: RuntimeSupport.cs
// Fakes and a builder for the runtime tests that need no real browser: an in-memory connector catalog (definition versions and connections of ONE tenant, so every other tenant's
// id is a miss, exactly like the SQL stores), a run-attribution reader, a fake engine whose sessions answer from a handler and count launches, recording sinks, and a builder
// that composes the REAL BrowserToolRuntime, BrowserSessionService, registry, limiter and registration over them. Tests that need a real Chromium use the live harness instead.

using System.Net;
using System.Text.Json.Nodes;
using AgentPlatform.AgentCatalog.Application.Connectors;
using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentToolkit.Application.Definitions;
using AgentPlatform.BrowserEngine.Application.Commands;
using AgentPlatform.BrowserEngine.Application.Execution;
using AgentPlatform.BrowserEngine.Application.Sessions;
using AgentPlatform.BrowserEngine.Domain;
using AgentPlatform.BrowserEngine.Infrastructure.DependencyInjection;
using AgentPlatform.BrowserEngine.Infrastructure.Runtime;
using AgentPlatform.BrowserEngine.Infrastructure.Sessions;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.BrowserEngine.Tests.TestSupport;

/// <summary>An in-memory definition and connection store for one tenant.</summary>
public sealed class FakeCatalog : IConnectorDefinitionStore, IConnectionStore
{
    /// <summary>The only tenant the catalog knows; every other tenant id is a miss.</summary>
    public Guid TenantId { get; } = Guid.NewGuid();

    /// <summary>The definition id.</summary>
    public Guid DefinitionId { get; } = Guid.NewGuid();

    /// <summary>The definition version id.</summary>
    public Guid DefinitionVersionId { get; } = Guid.NewGuid();

    /// <summary>The connection id.</summary>
    public Guid ConnectionId { get; } = Guid.NewGuid();

    /// <summary>The active revision id (a test changes it to simulate a new revision being activated).</summary>
    public Guid RevisionId { get; set; } = Guid.NewGuid();

    /// <summary>The definition version status (Published by default).</summary>
    public string VersionStatus { get; set; } = "Published";

    /// <summary>The definition engine (Browser by default).</summary>
    public string Engine { get; set; } = BrowserConstants.EngineType;

    /// <summary>True when the connection is archived.</summary>
    public bool Archived { get; set; }

    /// <summary>True when the connection has no active revision.</summary>
    public bool NoActiveRevision { get; set; }

    /// <summary>The credential scope of the active revision.</summary>
    public string? Scope { get; set; }

    /// <summary>The credential target type of the active revision.</summary>
    public string? TargetType { get; set; }

    /// <summary>The revision's base URL.</summary>
    public string BaseUrl { get; set; } = "http://allowed.test:7801/";

    /// <summary>The revision's parameters.</summary>
    public string Parameters { get; set; } = "{\"outboundHosts\":[\"allowed.test\",\"other.test\"]}";

    /// <summary>The revision's record cap.</summary>
    public int MaxRecords { get; set; } = 1000;

    /// <inheritdoc/>
    public Task<DefinitionVersionRecord?> FindVersionAsync(Guid tenantId, Guid definitionVersionId, CancellationToken cancellationToken) =>
        Task.FromResult<DefinitionVersionRecord?>(
            tenantId == TenantId && definitionVersionId == DefinitionVersionId
                ? new DefinitionVersionRecord(DefinitionVersionId, DefinitionId, "browser", Engine, "playwright", 1, VersionStatus, "{}", "x", Guid.NewGuid(), DateTime.UtcNow, null, null, null, null, "rv", false)
                : null);

    /// <summary>How many times the connection was read (a test waits for a call to pass its revision check).</summary>
    public int FindCalls => Volatile.Read(ref _findCalls);

    private int _findCalls;
    private TaskCompletionSource? _nextFind;

    /// <summary>Arms a signal completed by the NEXT connection read (QA-D09: a test awaits it instead of polling).</summary>
    /// <returns>A task that completes when the connection is next read.</returns>
    public Task ArmNextFind()
    {
        var signal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Volatile.Write(ref _nextFind, signal);
        return signal.Task;
    }

    /// <inheritdoc/>
    public Task<ConnectionDetail?> FindAsync(Guid tenantId, Guid connectionId, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _findCalls);
        Interlocked.Exchange(ref _nextFind, null)?.TrySetResult();
        if (tenantId != TenantId || connectionId != ConnectionId)
        {
            return Task.FromResult<ConnectionDetail?>(null);
        }

        var summary = new ConnectionSummary(ConnectionId, DefinitionId, "browser", "c", string.Empty, NoActiveRevision ? null : RevisionId, DateTime.UtcNow, Archived, "rv");
        var revision = new ConnectionRevisionRecord(RevisionId, ConnectionId, 1, NoActiveRevision ? "Draft" : "Active", BaseUrl, Parameters, TargetType, Scope, MaxRecords, Guid.NewGuid(), DateTime.UtcNow, null, null, "rv");
        return Task.FromResult<ConnectionDetail?>(new ConnectionDetail(summary, new[] { revision }));
    }

    // The rest of the ports is not used by the runtime.
    Task<DefinitionCreated> IConnectorDefinitionStore.InsertAsync(Guid tenantId, Guid userId, NewDefinition definition, string manifestJson, CancellationToken cancellationToken) => throw new NotSupportedException();

    Task<IReadOnlyList<DefinitionSummary>> IConnectorDefinitionStore.ListAsync(Guid tenantId, bool includeArchived, CancellationToken cancellationToken) => throw new NotSupportedException();

    Task<DefinitionDetail?> IConnectorDefinitionStore.FindAsync(Guid tenantId, Guid definitionId, CancellationToken cancellationToken) => throw new NotSupportedException();

    Task<Guid> IConnectorDefinitionStore.SaveDraftAsync(Guid tenantId, Guid definitionId, Guid userId, string manifestJson, CancellationToken cancellationToken) => throw new NotSupportedException();

    Task IConnectorDefinitionStore.PublishAsync(Guid tenantId, Guid definitionVersionId, Guid userId, byte[] expectedRowVersion, Action<DefinitionVersionRecord> validate, CancellationToken cancellationToken) => throw new NotSupportedException();

    Task IConnectorDefinitionStore.DeprecateAsync(Guid tenantId, Guid definitionVersionId, Guid userId, CancellationToken cancellationToken) => throw new NotSupportedException();

    Task IConnectorDefinitionStore.ArchiveDefinitionAsync(Guid tenantId, Guid definitionId, Guid userId, CancellationToken cancellationToken) => throw new NotSupportedException();

    Task IConnectorDefinitionStore.ArchiveVersionAsync(Guid tenantId, Guid definitionVersionId, Guid userId, CancellationToken cancellationToken) => throw new NotSupportedException();

    Task<IReadOnlyList<ConnectionSummary>> IConnectionStore.ListAsync(Guid tenantId, Guid? definitionId, bool includeArchived, CancellationToken cancellationToken) => throw new NotSupportedException();

    Task<ConnectionRevisionRecord?> IConnectionStore.FindRevisionAsync(Guid tenantId, Guid revisionId, CancellationToken cancellationToken) => throw new NotSupportedException();

    Task<DefinitionVersionRecord?> IConnectionStore.FindSchemaVersionAsync(Guid tenantId, Guid definitionId, CancellationToken cancellationToken) => throw new NotSupportedException();

    Task<bool> IConnectionStore.IsScopeAllowedAsync(Guid tenantId, string targetType, string scopeName, CancellationToken cancellationToken) => throw new NotSupportedException();

    Task<ConnectionCreated> IConnectionStore.InsertAsync(Guid tenantId, Guid userId, Guid definitionId, string name, string description, ConnectionRevisionContent content, CancellationToken cancellationToken) => throw new NotSupportedException();

    Task IConnectionStore.UpdateDetailsAsync(Guid tenantId, Guid connectionId, string name, string description, CancellationToken cancellationToken) => throw new NotSupportedException();

    Task<Guid> IConnectionStore.SaveDraftRevisionAsync(Guid tenantId, Guid connectionId, Guid userId, ConnectionRevisionContent content, CancellationToken cancellationToken) => throw new NotSupportedException();

    Task IConnectionStore.ActivateRevisionAsync(Guid tenantId, Guid revisionId, Guid userId, byte[] expectedRowVersion, Action<ConnectionRevisionRecord> validate, CancellationToken cancellationToken) => throw new NotSupportedException();

    Task IConnectionStore.DiscardDraftAsync(Guid tenantId, Guid connectionId, CancellationToken cancellationToken) => throw new NotSupportedException();

    Task IConnectionStore.ArchiveAsync(Guid tenantId, Guid connectionId, Guid userId, CancellationToken cancellationToken) => throw new NotSupportedException();

    Task<ConnectionTestRecord> IConnectionStore.InsertTestAsync(Guid tenantId, Guid userId, Guid connectionId, Guid? revisionId, CancellationToken cancellationToken) => throw new NotSupportedException();

    Task<ConnectionTestRecord?> IConnectionStore.FindTestAsync(Guid tenantId, Guid connectionId, Guid testId, CancellationToken cancellationToken) => throw new NotSupportedException();
}

/// <summary>Returns a fixed project for every run.</summary>
public sealed class FakeAttribution : IRunAttributionReader
{
    /// <summary>The project every run belongs to.</summary>
    public Guid ProjectId { get; } = Guid.NewGuid();

    /// <inheritdoc/>
    public Task<RunAttribution> GetAsync(Guid tenantId, Guid runId, CancellationToken ct) => Task.FromResult(new RunAttribution(ProjectId, null));
}

/// <summary>A session that answers commands from a handler.</summary>
public sealed class FakeBrowserSession : IBrowserSession
{
    private readonly Func<Func<BrowserCommand, BrowserCommandResult>> _handler;

    /// <summary>Creates the session.</summary>
    /// <param name="handler">Gives the current handler that answers each command (read at every command, so a test can change it after the session opened).</param>
    public FakeBrowserSession(Func<Func<BrowserCommand, BrowserCommandResult>> handler) => _handler = handler;

    /// <summary>The commands received, in order.</summary>
    public List<BrowserCommand> Commands { get; } = new();

    /// <summary>True after CloseAsync.</summary>
    public bool Closed { get; private set; }

    /// <inheritdoc/>
    public event Action? Lost;

    /// <summary>Raises <see cref="Lost"/> the way the real session does when its browser process exits or crashes.</summary>
    public void RaiseLost() => Lost?.Invoke();

    /// <summary>The page URL the session reports (null means unknown, so the runtime skips the pre-lease host check).</summary>
    public string? CurrentUrl { get; set; }

    /// <inheritdoc/>
    public int PageCount => 1;

    /// <inheritdoc/>
    public Task<BrowserCommandResult> ExecuteAsync(BrowserCommand command, CancellationToken cancellationToken)
    {
        Commands.Add(command);
        return Task.FromResult(_handler()(command));
    }

    /// <inheritdoc/>
    public Task CloseAsync()
    {
        Closed = true;
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public ValueTask DisposeAsync() => new(CloseAsync());
}

/// <summary>An engine that launches fake sessions and counts launches.</summary>
public sealed class FakeBrowserEngine : IBrowserEngine
{
    /// <summary>Whether the engine says it can launch.</summary>
    public bool Available { get; set; } = true;

    /// <summary>The handler new sessions use.</summary>
    public Func<BrowserCommand, BrowserCommandResult> Handler { get; set; } = command => BrowserCommandResult.Ok(new JsonObject { ["succeeded"] = true, ["finalUrl"] = "http://allowed.test:7801/", ["title"] = "t" });

    /// <summary>How many sessions were launched.</summary>
    public int Launches { get; private set; }

    /// <summary>The sessions launched, in order.</summary>
    public List<FakeBrowserSession> Sessions { get; } = new();

    /// <inheritdoc/>
    public bool IsAvailable(out string? reason)
    {
        reason = Available ? null : "BROWSERS_MISSING";
        return Available;
    }

    /// <inheritdoc/>
    public Task<IBrowserSession> LaunchAsync(BrowserLaunchRequest request, CancellationToken cancellationToken)
    {
        Launches++;
        var session = new FakeBrowserSession(() => Handler);
        Sessions.Add(session);
        return Task.FromResult<IBrowserSession>(session);
    }
}

/// <summary>Records stored screenshots.</summary>
public sealed class RecordingEvidenceStore : IBrowserEvidenceStore
{
    /// <summary>The artifacts stored (scope, size, jpeg flag for images).</summary>
    public List<(BrowserEvidenceScope Scope, int Bytes, bool Jpeg)> Stored { get; } = new();

    /// <summary>Kind and bytes of everything stored, in order.</summary>
    public List<(BrowserArtifactKind Kind, byte[] Content)> Artifacts { get; } = new();

    /// <inheritdoc/>
    public Task<BrowserEvidenceResult> StoreAsync(BrowserEvidenceScope scope, BrowserArtifactKind kind, byte[] image, CancellationToken cancellationToken)
    {
        Stored.Add((scope, image.Length, kind == BrowserArtifactKind.Jpeg));
        Artifacts.Add((kind, image));
        return Task.FromResult(new BrowserEvidenceResult(Guid.NewGuid(), null));
    }
}

/// <summary>Records artifacts written for large results.</summary>
public sealed class RecordingArtifactSink : IResultArtifactSink
{
    /// <summary>The documents written: scope, bytes and record count.</summary>
    public List<(ArtifactSinkScope Scope, byte[] Document, int RecordCount)> Written { get; } = new();

    /// <inheritdoc/>
    public Task<ArtifactSinkResult> WriteAsync(ArtifactSinkScope scope, byte[] document, int recordCount, CancellationToken cancellationToken)
    {
        Written.Add((scope, document, recordCount));
        return Task.FromResult(new ArtifactSinkResult(Guid.NewGuid(), null));
    }
}

/// <summary>Composes the real runtime over fakes.</summary>
public sealed class RuntimeHarness
{
    /// <summary>Builds the harness.</summary>
    /// <param name="configure">Changes the engine options, or null.</param>
    /// <param name="environment">The environment variables the registration check reads (null means none set).</param>
    /// <param name="engine">The engine to use, or null for a new fake one.</param>
    /// <param name="freeMemoryMegabytes">The free memory the launch floor sees.</param>
    /// <param name="audit">The audit seam the services use instead of the recording one (a test that writes real audit rows), or null.</param>
    /// <param name="extraLogProvider">An extra logger provider (for example NLog) every component also logs to, or null.</param>
    public RuntimeHarness(Func<BrowserEngineOptions, BrowserEngineOptions>? configure = null, IReadOnlyDictionary<string, string>? environment = null, IBrowserEngine? engine = null, long freeMemoryMegabytes = long.MaxValue, IBrowserSessionAudit? audit = null, ILoggerProvider? extraLogProvider = null)
    {
        Options = new BrowserEngineOptions { Enabled = true, WorkRoot = Path.Combine(Path.GetTempPath(), "be-rt-" + Guid.NewGuid().ToString("N")) };
        if (configure is not null)
        {
            Options = configure(Options);
        }

        Engine = engine ?? new FakeBrowserEngine();
        Logs = new CapturingLoggerProvider();
        var factory = LoggerFactory.Create(b =>
        {
            b.SetMinimumLevel(LogLevel.Trace).AddProvider(Logs);
            if (extraLogProvider is not null)
            {
                b.AddProvider(extraLogProvider);
            }
        });
        var auditSeam = audit ?? Audit;
        Registry = new BrowserSessionRegistry();
        Sessions = new BrowserSessionService(
            Engine, new TestHostResolver(), TestClassifier.Instance, Registry, new BrowserCapacityLimiter(Options, Registry), Options, new BrowserEnvironment("Test"),
            auditSeam, factory.CreateLogger<BrowserSessionService>(), new FixedMemoryProbe(freeMemoryMegabytes));
        Registration = new BrowserEngineRegistration(Engine, Options, name => environment is not null && environment.TryGetValue(name, out var value) ? value : null, factory.CreateLogger<BrowserEngineRegistration>());
        Runtime = new BrowserToolRuntime(
            Catalog, Catalog, Attribution, Sessions, Registration, Evidence, Sink, Options, new BrowserEnvironment("Test"),
            AgentPlatform.CredentialHosts.Domain.PlatformEndpointSet.Empty, auditSeam, factory.CreateLogger<BrowserToolRuntime>(), Leaser, DeliveryAudit, Uploads, Assets);
    }

    /// <summary>The options.</summary>
    public BrowserEngineOptions Options { get; }

    /// <summary>The engine audit records.</summary>
    public RecordingAudit Audit { get; } = new();

    /// <summary>The credential delivery audit records.</summary>
    public RecordingDeliveryAudit DeliveryAudit { get; } = new();

    /// <summary>The Broker double.</summary>
    public FakeLeaser Leaser { get; } = new();

    /// <summary>The Credential asset resolver double (build-destination-simplification deliverable 4; tests add the assets they need).</summary>
    public FakeAssets Assets { get; } = new();

    /// <summary>The upload resolver double.</summary>
    public FakeUploads Uploads { get; } = new();

    /// <summary>The engine.</summary>
    public IBrowserEngine Engine { get; }

    /// <summary>The fake engine, when the harness uses one.</summary>
    public FakeBrowserEngine Fake => (FakeBrowserEngine)Engine;

    /// <summary>The captured log.</summary>
    public CapturingLoggerProvider Logs { get; }

    /// <summary>The registry.</summary>
    public BrowserSessionRegistry Registry { get; }

    /// <summary>The session service.</summary>
    public BrowserSessionService Sessions { get; }

    /// <summary>The registration check.</summary>
    public BrowserEngineRegistration Registration { get; }

    /// <summary>The catalog fake.</summary>
    public FakeCatalog Catalog { get; } = new();

    /// <summary>The attribution fake.</summary>
    public FakeAttribution Attribution { get; } = new();

    /// <summary>The evidence store fake.</summary>
    public RecordingEvidenceStore Evidence { get; } = new();

    /// <summary>The artifact sink fake.</summary>
    public RecordingArtifactSink Sink { get; } = new();

    /// <summary>The runtime under test.</summary>
    public BrowserToolRuntime Runtime { get; }

    /// <summary>Builds a call for the harness's catalog.</summary>
    /// <param name="operation">The operation key.</param>
    /// <param name="argumentsJson">The model's arguments.</param>
    /// <param name="runId">The run (a fixed one per harness when null).</param>
    /// <param name="fixedParameters">The tool's fixed parameters, or null.</param>
    /// <returns>The call.</returns>
    public BrowserToolCall Call(string operation, string argumentsJson, Guid? runId = null, string? fixedParameters = null) =>
        new(Catalog.TenantId, runId ?? DefaultRun, "node-1", Guid.NewGuid(), operation, Catalog.DefinitionVersionId, Catalog.ConnectionId, Catalog.TargetType, Catalog.Scope, fixedParameters, argumentsJson);

    /// <summary>The run the calls use unless one is given.</summary>
    public Guid DefaultRun { get; } = Guid.NewGuid();

    /// <summary>Opens a session through the runtime and returns its handle.</summary>
    /// <param name="runId">The run, or null for the default.</param>
    /// <returns>The session handle.</returns>
    public async Task<string> OpenAsync(Guid? runId = null)
    {
        var outcome = await Runtime.RunAsync(Call("open_browser", "{\"url\":\"http://allowed.test:7801/\"}", runId), CancellationToken.None);
        return JsonNode.Parse(outcome.ResultJson ?? throw new InvalidOperationException(outcome.ErrorCode))!["sessionId"]!.GetValue<string>();
    }
}
