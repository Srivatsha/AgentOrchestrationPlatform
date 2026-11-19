// File: DefinitionToolRuntime.cs
// The Runner's definition path for a definition-backed tool call (build-connector-framework D6, D7; controls C7, C19, C20, C25, C26, C30-C32, C34-C36).
// It runs inside the agent.invoke activity, never in orchestration code, and loads EVERYTHING from ids and the run's tenant at call time:
//   1. the pinned definition version (Published or Deprecated only; a Draft, an Archived version or an archived definition is refused),
//   2. the connection and its ACTIVE revision (archived, or no active revision, is refused),
//   3. CONNECTION_CHANGED when the active revision's credential target or scope differs from the pair the TOOL VERSION declared (C19),
//   4. the manifest is re-validated and its SHA-256 is checked against the published hash, and the engine and provider must be registered in THIS
//      process (C7, C32): a catalog row that says Available is never enough,
//   5. the arguments are checked against the tool's schema and the operation's parameters, the URL is assembled and origin-checked (C30, C31).
// Every refusal above happens before any session is opened and before any socket. Only then is the session opened with the TOOL VERSION's credential
// target and scope (never the connection's), the HTTP engine called, and the records shaped (cap, truncated, inline or summary plus artifact).
// Logs carry ids, the host, counts and codes only; the result and every error handed back hold codes and fixed text, never a URL, a query value or a
// record (C35). The tenant is the run's, passed in by the executor from the validated run context.

using System.Text.Json;
using AgentPlatform.AgentCatalog.Application.Connectors;
using AgentPlatform.AgentCatalog.Application.Models;
using AgentPlatform.AgentRuntime.Application.Models;
using AgentPlatform.AgentRuntime.Domain.ValueObjects;
using AgentPlatform.AgentToolkit.Application.Definitions;
using AgentPlatform.AgentToolkit.Application.Interfaces;
using AgentPlatform.AgentToolkit.Application.Manifests;
using Microsoft.Extensions.Logging;
using ISessionProvider = AgentPlatform.AgentRuntime.Application.Interfaces.ISessionProvider;
using IRuntimeSessionHandle = AgentPlatform.AgentRuntime.Application.Interfaces.ISessionHandle;

namespace AgentPlatform.AgentRunner.Infrastructure.AgentInvoke;

/// <summary>One definition-backed tool call to run.</summary>
/// <param name="TenantId">The run's tenant (from the validated run context).</param>
/// <param name="RunId">The run.</param>
/// <param name="NodeId">The graph node id.</param>
/// <param name="Tool">The pinned tool version.</param>
/// <param name="ArgumentsJson">The model's arguments.</param>
public sealed record DefinitionToolCall(Guid TenantId, Guid RunId, string NodeId, ToolVersionDefinition Tool, string ArgumentsJson);

/// <summary>What a tool binding needs to run definition-backed tools and offer read_artifact for one node visit.</summary>
/// <param name="TenantId">The run's tenant (from the validated run context).</param>
/// <param name="Runtime">The definition runtime.</param>
/// <param name="ReadArtifact">The read_artifact tool of this node visit, or null when the agent pins no definition-backed tool (then the name is not offered and a call to it is tool_not_allowed).</param>
public sealed record DefinitionRunContext(Guid TenantId, DefinitionToolRuntime Runtime, ReadArtifactTool? ReadArtifact);

/// <summary>The outcome of a definition tool call.</summary>
/// <param name="ResultJson">The JSON handed to the model on success (inline records or summary plus artifact), else null.</param>
/// <param name="ErrorCode">The stable code on failure, else null.</param>
/// <param name="ErrorMessage">Fixed model-safe text on failure, else null.</param>
/// <param name="Refused">True when nothing was sent anywhere (no session, no socket).</param>
public sealed record DefinitionToolOutcome(string? ResultJson, string? ErrorCode, string? ErrorMessage, bool Refused)
{
    /// <summary>True when the call produced a result.</summary>
    public bool IsOk => ResultJson is not null;

    /// <summary>Builds a refusal (nothing was executed).</summary>
    /// <param name="code">The code.</param>
    /// <param name="message">Fixed text.</param>
    /// <returns>The outcome.</returns>
    public static DefinitionToolOutcome Refuse(string code, string message) => new(null, code, message, true);
}

/// <summary>Runs definition-backed tools for agent runs.</summary>
public sealed partial class DefinitionToolRuntime
{
    private const string EngineType = "HttpApi";
    private const string ProviderName = "generic";

    /// <summary>Code: the pinned definition version is not Published or Deprecated (Draft, Archived, archived definition, or missing).</summary>
    public const string VersionNotPublished = "DEFINITION_VERSION_NOT_PUBLISHED";

    /// <summary>Code: the connection is archived or missing.</summary>
    public const string ConnectionArchived = "CONNECTION_ARCHIVED";

    /// <summary>Code: the connection has no Active revision.</summary>
    public const string ConnectionNotActive = "CONNECTION_NOT_ACTIVE";

    /// <summary>Code: the Active revision's credential target or scope differs from the tool version's.</summary>
    public const string ConnectionChanged = "CONNECTION_CHANGED";

    /// <summary>Code: the tool's definition pin is incomplete or the manifest failed its integrity check (C25, C32).</summary>
    public const string DefinitionInvalidCode = "DEFINITION_INVALID";

    /// <summary>Code: the engine is not registered in this process.</summary>
    public const string EngineNotAvailable = "ENGINE_NOT_AVAILABLE";

    private readonly IConnectorDefinitionStore _definitions;
    private readonly IConnectionStore _connections;
    private readonly ConnectorManifestValidator _validator;
    private readonly IConnectorRegistry _registry;
    private readonly IHttpDefinitionEngine _engine;
    private readonly IResultArtifactSink _sink;
    private readonly ISessionProvider _sessions;
    private readonly BaseUrlPolicy _baseUrlPolicy;
    private readonly ILogger<DefinitionToolRuntime> _logger;
    private readonly AgentPlatform.RelationalEngine.Application.Execution.IRelationalToolRuntime? _relational;

    /// <summary>Creates the runtime.</summary>
    /// <param name="definitions">Reads definition versions by id and tenant.</param>
    /// <param name="connections">Reads connections and revisions by id and tenant.</param>
    /// <param name="validator">The one shared manifest validator (C32).</param>
    /// <param name="registry">This process's connector registry: the authority on which engines exist (C7).</param>
    /// <param name="engine">The HTTP engine.</param>
    /// <param name="sink">Stores large results as artifacts.</param>
    /// <param name="sessions">Opens the credential-backed session with the tool version's scope.</param>
    /// <param name="baseUrlPolicy">The host's base-URL policy (C21), re-applied to the revision's base URL on every call.</param>
    /// <param name="logger">Logger (ids, host, counts, codes).</param>
    /// <param name="relational">The Relational engine runtime (build-data-engine-relational); null when this host does not compose it.</param>
    public DefinitionToolRuntime(
        IConnectorDefinitionStore definitions, IConnectionStore connections, ConnectorManifestValidator validator, IConnectorRegistry registry,
        IHttpDefinitionEngine engine, IResultArtifactSink sink, ISessionProvider sessions, BaseUrlPolicy baseUrlPolicy, ILogger<DefinitionToolRuntime> logger,
        AgentPlatform.RelationalEngine.Application.Execution.IRelationalToolRuntime? relational = null)
    {
        _relational = relational;
        _baseUrlPolicy = baseUrlPolicy;
        _definitions = definitions;
        _connections = connections;
        _validator = validator;
        _registry = registry;
        _engine = engine;
        _sink = sink;
        _sessions = sessions;
        _logger = logger;
    }

    /// <summary>Runs one call.</summary>
    /// <param name="call">The call.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The result, or a refusal or failure with a stable code.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Load the definition version by id and tenant; refuse unless Published or Deprecated and its definition is not archived.
    /// 2. Load the connection by id and tenant; refuse when archived or without an Active revision; refuse a connection of another definition.
    /// 3. Refuse CONNECTION_CHANGED when the revision's credential pair differs from the tool version's.
    /// 4. Re-validate the manifest, check its hash, require the engine and provider in this process, find the operation.
    /// 5. Validate the arguments against the tool schema, then merge the tool-fixed parameters (which win; the model cannot set them), build and origin-check the URL.
    /// 6. Open the session with the tool version's scope (when it has one), call the engine, always close the session.
    /// 7. Shape the records; a large result is written as an artifact and only the summary comes back.
    /// </remarks>
    public async Task<DefinitionToolOutcome> RunAsync(DefinitionToolCall call, CancellationToken cancellationToken)
    {
        var tool = call.Tool;
        if (IsRelationalTool(call)) { return await RunRelationalAsync(call, cancellationToken).ConfigureAwait(false); } // build-data-engine-relational
        if (tool.Pin is not { } pin || tool.ConnectorType != EngineType)
        {
            return DefinitionToolOutcome.Refuse(DefinitionRunCodes.DefinitionInvalid, "This tool's definition pin is incomplete, so nothing was run.");
        }

        var version = await _definitions.FindVersionAsync(call.TenantId, pin.DefinitionVersionId, cancellationToken).ConfigureAwait(false);
        if (version is null || version.DefinitionArchived || version.Status is not ("Published" or "Deprecated"))
        {
            return DefinitionToolOutcome.Refuse(VersionNotPublished, "This tool's connector definition version is not published, so nothing was run.");
        }

        if (string.Equals(version.Engine, "Relational", StringComparison.Ordinal)) { return await RunRelationalAsync(call, cancellationToken).ConfigureAwait(false); } // build-data-engine-relational

        var detail = await _connections.FindAsync(call.TenantId, pin.ConnectionId, cancellationToken).ConfigureAwait(false);
        if (detail is null || detail.Connection.IsArchived)
        {
            return DefinitionToolOutcome.Refuse(ConnectionArchived, "This tool's connection is archived, so nothing was run.");
        }

        var revision = detail.Connection.ActiveRevisionId is { } activeId
            ? detail.Revisions.FirstOrDefault(r => r.RevisionId == activeId && r.Status == "Active")
            : null;
        if (revision is null)
        {
            return DefinitionToolOutcome.Refuse(ConnectionNotActive, "This tool's connection has no active revision, so nothing was run.");
        }

        if (detail.Connection.DefinitionId != version.DefinitionId)
        {
            return DefinitionToolOutcome.Refuse(DefinitionRunCodes.DefinitionInvalid, "This tool's connection belongs to a different definition, so nothing was run.");
        }

        if (!string.Equals(revision.CredentialTargetType, tool.CredentialTargetType, StringComparison.Ordinal)
            || !string.Equals(revision.CredentialScopeName, tool.CredentialScopeName, StringComparison.Ordinal))
        {
            return DefinitionToolOutcome.Refuse(ConnectionChanged, "This tool's connection changed its credential scope since the tool was published, so nothing was run.");
        }

        var registered = new RegisteredEngines(_registry.GetRegisteredConnectorTypes().ToDictionary(
            t => t, t => (IReadOnlySet<string>)(t == EngineType ? new HashSet<string>(StringComparer.Ordinal) { ProviderName } : new HashSet<string>(StringComparer.Ordinal)), StringComparer.Ordinal));
        if (!string.Equals(version.Engine, EngineType, StringComparison.Ordinal) || !registered.IsProviderAvailable(version.Engine, version.Provider))
        {
            return DefinitionToolOutcome.Refuse(EngineNotAvailable, "This tool's connector engine is not available on this runner, so nothing was run.");
        }

        var validation = _validator.Validate(version.ManifestJson, registered, version.Engine, version.Provider);
        if (!validation.IsValid
            || version.ManifestSha256 is null
            || !string.Equals(ConnectorDefinitionService.Sha256Hex(version.ManifestJson), version.ManifestSha256, StringComparison.Ordinal))
        {
            _logger.LogError("Definition version {DefinitionVersionId} failed re-validation at run time; nothing was sent.", version.DefinitionVersionId);
            return DefinitionToolOutcome.Refuse(DefinitionRunCodes.DefinitionInvalid, "This tool's connector definition failed its integrity check, so nothing was run.");
        }

        var manifest = validation.Manifest!;
        var operation = manifest.Operations.FirstOrDefault(o => string.Equals(o.Key, pin.OperationKey, StringComparison.Ordinal));
        if (operation is null || operation.Method is not ("GET" or "HEAD"))
        {
            return DefinitionToolOutcome.Refuse(DefinitionRunCodes.DefinitionInvalid, "This tool's operation is not in its connector definition, so nothing was run.");
        }

        if (!ToolArgumentValidator.TryValidate(call.ArgumentsJson, tool.InputSchemaJson, out var arguments, out var argumentError))
        {
            return DefinitionToolOutcome.Refuse(DefinitionRunCodes.InvalidArguments, argumentError);
        }

        if (BaseUrlRule.Check(revision.BaseUrl, _baseUrlPolicy) is { } baseUrlProblem)
        {
            _logger.LogWarning("Node {NodeId}: the base URL of connection {ConnectionId} no longer passes the base URL rules ({Code}); nothing was sent.", call.NodeId, pin.ConnectionId, baseUrlProblem.Code);
            return DefinitionToolOutcome.Refuse(DefinitionRunCodes.InvalidRequestTarget, "This tool's connection no longer passes the platform's address rules, so nothing was run.");
        }

        var built = DefinitionRequestBuilder.Build(revision.BaseUrl, operation, arguments, tool.FixedParametersJson);
        if (!built.IsOk)
        {
            return DefinitionToolOutcome.Refuse(built.ErrorCode!, built.ErrorMessage!);
        }

        if (tool.CredentialTargetType is { } target && !string.Equals(target, _sessions.TargetType, StringComparison.Ordinal))
        {
            return DefinitionToolOutcome.Refuse("unsupported_credential_target", "This tool's credential target type is not served by this runner.");
        }

        var cap = ResultLimits.EffectiveCap(revision.MaxRecordsPerCall, tool.MaxRecordsPerCall, operation.Limit);
        var timeout = Math.Min(operation.TimeoutSeconds ?? manifest.TimeoutSeconds ?? ConnectorLimits.PlatformMaxTimeoutSeconds, ConnectorLimits.PlatformMaxTimeoutSeconds);
        var engineRequest = new HttpEngineRequest(revision.BaseUrl, operation, manifest.Headers, built.Url!, cap, timeout, 8 * 1024 * 1024, manifest.RequestsPerMinute, call.TenantId.ToString("D"));

        IRuntimeSessionHandle? session = null;
        try
        {
            if (tool.CredentialTargetType is not null && tool.CredentialScopeName is not null)
            {
                try
                {
                    session = await _sessions.OpenAsync(
                        new SessionRequest(new RunId(call.RunId), call.NodeId, tool.CredentialTargetType, tool.CredentialScopeName, null, false, new Dictionary<string, string>()),
                        cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogWarning(ex, "Node {NodeId}: session for definition tool {ToolName} could not be opened.", call.NodeId, tool.ToolName);
                    return new DefinitionToolOutcome(null, "credential_unavailable", "The credential for this tool could not be checked out.", false);
                }
            }

            var result = await _engine.ExecuteAsync(engineRequest, cancellationToken).ConfigureAwait(false);
            if (!result.IsOk)
            {
                _logger.LogWarning("Node {NodeId}: definition tool {ToolName} failed with {Code}.", call.NodeId, tool.ToolName, result.ErrorCode);
                return new DefinitionToolOutcome(null, result.ErrorCode, result.ErrorMessage, false);
            }

            var shaped = ResultShaper.Shape(result.Records, cap, result.MoreAvailable);
            if (shaped.IsInline)
            {
                return new DefinitionToolOutcome(shaped.ToToolJson(null, null), null, null, false);
            }

            var written = await _sink.WriteAsync(new ArtifactSinkScope(call.TenantId, call.RunId, call.NodeId, tool.ToolVersionId), shaped.ArtifactDocument, shaped.RowCount, cancellationToken).ConfigureAwait(false);
            return new DefinitionToolOutcome(shaped.ToToolJson(written.ArtifactId, written.UnavailableCode), null, null, false);
        }
        finally
        {
            if (session is not null)
            {
                await _sessions.CloseAsync(session).ConfigureAwait(false);
            }
        }
    }
}
