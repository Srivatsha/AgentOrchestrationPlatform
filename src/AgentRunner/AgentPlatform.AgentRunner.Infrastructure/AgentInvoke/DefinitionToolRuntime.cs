// File: DefinitionToolRuntime.cs
// The Runner's definition path for a definition-backed tool call (build-connector-framework D6, D7; controls C7, C19, C20, C25, C26, C30-C32, C34-C36).
// build-project-connections D4, D9 SE-P13: RunAsync asks the project link gate FIRST (before the Relational and Browser dispatch and before anything is loaded) for every tool with a pinned connection;
// a refusal (PROJECT_NOT_LINKED, OPERATION_NOT_ALLOWED, LINK_LOGIN_INVALID) sends nothing, requests no lease, is audited best effort (runner.connection.link-refused) and comes back flagged LinkRefused,
// so the step fails with the plain message (Validation, never retried, the model is not told). The pinned OperationKey rides in the run lease, and the Broker's matching 403 codes map to the same refusals.
// REPLAY SAFETY: this whole path runs inside the node-execution activity (agent.invoke and tool.run executors), never in orchestration code; the orchestrator was read for this change and NO orchestration
// step changed (a Validation failure is already never retried, NodeExecutionActivity), so no orchestration version bump is needed.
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
using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentRunner.Infrastructure.ExternalServices;
using AgentPlatform.AgentRuntime.Application.Models;
using AgentPlatform.AgentRuntime.Domain.Exceptions;
using AgentPlatform.AgentRuntime.Domain.ValueObjects;
using AgentPlatform.AgentToolkit.Application.Definitions;
using AgentPlatform.AgentToolkit.Application.Interfaces;
using AgentPlatform.AgentToolkit.Application.Manifests;
using AgentPlatform.CredentialHosts.Domain;
using Microsoft.Extensions.Logging;
using ICredentialSessionHandle = AgentPlatform.AgentRuntime.Application.Interfaces.ICredentialSessionHandle;
using ISessionProvider = AgentPlatform.AgentRuntime.Application.Interfaces.ISessionProvider;
using IRuntimeSessionHandle = AgentPlatform.AgentRuntime.Application.Interfaces.ISessionHandle;

namespace AgentPlatform.AgentRunner.Infrastructure.AgentInvoke;

/// <summary>One definition-backed tool call to run.</summary>
/// <param name="TenantId">The run's tenant (from the validated run context).</param>
/// <param name="RunId">The run.</param>
/// <param name="NodeId">The graph node id.</param>
/// <param name="Tool">The pinned tool version.</param>
/// <param name="ArgumentsJson">The model's arguments.</param>
/// <param name="Capability">build-capabilities-17b: the capability key (browser, sql) when the call is a capability action (the tool is then a synthesized, never-stored pin), else null; passed to the engine so its audit records carry it.</param>
public sealed record DefinitionToolCall(Guid TenantId, Guid RunId, string NodeId, ToolVersionDefinition Tool, string ArgumentsJson, string? Capability = null);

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
/// <param name="Retryable">True only when the engine says a retry of the same call can help (the browser engine's BROWSER_BUSY); false for every other outcome.</param>
/// <param name="PlatformFault">True when the engine says the platform could not provide a browser (BROWSER_LOW_MEMORY, launch failure, lost session ...): the agent step fails instead of the model seeing the error.</param>
/// <param name="LinkRefused">build-project-connections D4: the project link gate (or the Broker's matching 403) refused the call (PROJECT_NOT_LINKED, OPERATION_NOT_ALLOWED or LINK_LOGIN_INVALID): the step FAILS with the plain message, it is not handed to the model and not retried.</param>
public sealed record DefinitionToolOutcome(string? ResultJson, string? ErrorCode, string? ErrorMessage, bool Refused, bool Retryable = false, bool PlatformFault = false, bool LinkRefused = false)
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

    /// <summary>Code: the run's project has no approved link to the connection (build-project-connections D4).</summary>
    public const string ProjectNotLinkedCode = "PROJECT_NOT_LINKED";

    /// <summary>Code: the project's link grants only picked operations and this tool's operation is not among them.</summary>
    public const string OperationNotAllowedCode = "OPERATION_NOT_ALLOWED";

    /// <summary>Code: the project's login for the connection was replaced on the connection (SE-P07) or cannot be used.</summary>
    public const string LinkLoginInvalidCode = "LINK_LOGIN_INVALID";

    /// <summary>Code: every policy check passed and the Credential Broker says the project's login is not in the vault yet (build-project-connections R3-B5).</summary>
    public const string LoginNotInVaultCode = "LOGIN_NOT_IN_VAULT";

    /// <summary>Tells whether a code is one of the project link refusal codes (the three link codes and LOGIN_NOT_IN_VAULT).</summary>
    /// <param name="code">The code.</param>
    /// <returns>True for PROJECT_NOT_LINKED, OPERATION_NOT_ALLOWED, LINK_LOGIN_INVALID and LOGIN_NOT_IN_VAULT.</returns>
    public static bool IsLinkRefusalCode(string? code) => code is ProjectNotLinkedCode or OperationNotAllowedCode or LinkLoginInvalidCode or LoginNotInVaultCode or WritableLoginNotAllowedCode;

    /// <summary>Code: the newest completed write-rights check of this project's login says it can change data (build-project-connections-b L2); nothing was sent and no lease was requested.</summary>
    public const string WritableLoginNotAllowedCode = "WRITABLE_LOGIN_NOT_ALLOWED";

    private readonly IConnectorDefinitionStore _definitions;
    private readonly IConnectionStore _connections;
    private readonly ConnectorManifestValidator _validator;
    private readonly IConnectorRegistry _registry;
    private readonly IHttpDefinitionEngine _engine;
    private readonly IResultArtifactSink _sink;
    private readonly ISessionProvider _sessions;
    private readonly BaseUrlPolicy _baseUrlPolicy;
    private readonly IConnectorSecretDeliveryAudit? _audit;
    private readonly ICredentialHostPolicy? _hostPolicy;
    private readonly ILogger<DefinitionToolRuntime> _logger;
    private readonly AgentPlatform.RelationalEngine.Application.Execution.IRelationalToolRuntime? _relational;
    private readonly AgentPlatform.BrowserEngine.Application.Execution.IBrowserToolRuntime? _browser;
    private readonly IProjectConnectionLinkGate _linkGate;
    private readonly IProjectLinkRefusalAudit? _refusalAudit;
    private readonly ILinkLoginReader? _linkLogins;
    private readonly IVaultEntryNamer? _entryNamer;

    /// <summary>The extra life, beyond the step's own time budget, a credential lease is requested for (the Broker clamps the request to its own maximum).</summary>
    private static readonly TimeSpan LeaseMargin = TimeSpan.FromSeconds(30);

    /// <summary>Code: the connector's auth placement or type is not one this engine can deliver (for example database-login).</summary>
    public const string PlacementNotSupported = ConnectorCredentialResult.PlacementNotSupported;

    /// <summary>Code: the manifest needs a credential but the tool has no credential scope.</summary>
    public const string CredentialScopeRequired = "CREDENTIAL_SCOPE_REQUIRED";

    /// <summary>Code: the credential could not be delivered because its audit record could not be written (nothing was sent).</summary>
    public const string CredentialAuditFailed = "credential_audit_failed";

    /// <summary>Creates the runtime.</summary>
    /// <param name="definitions">Reads definition versions by id and tenant.</param>
    /// <param name="connections">Reads connections and revisions by id and tenant.</param>
    /// <param name="validator">The one shared manifest validator (C32).</param>
    /// <param name="registry">This process's connector registry: the authority on which engines exist (C7).</param>
    /// <param name="engine">The HTTP engine.</param>
    /// <param name="sink">Stores large results as artifacts.</param>
    /// <param name="sessions">Opens the credential-backed session with the tool version's scope.</param>
    /// <param name="baseUrlPolicy">The host's base-URL policy (C21), re-applied to the revision's base URL on every call.</param>
    /// <param name="linkGate">The project link gate (build-project-connections D4): asked FIRST, before any dispatch, for every tool with a pinned connection. Required: there is no way to build the runtime without it.</param>
    /// <param name="logger">Logger (ids, host, counts, codes).</param>
    /// <param name="audit">Records every secret delivery (and refusal) in the platform audit. When absent no credential is ever delivered: a tool whose connector needs one is refused (no secret reaches a connector without a record).</param>
    /// <param name="relational">The Relational engine runtime (build-data-engine-relational); null when this host does not compose it.</param>
    /// <param name="hostPolicy">The destination binding rule (owner decision 2026-11-20; supersedes build-connection-wizard W10). When absent, a call that needs a credential is refused (CREDENTIAL_HOST_NOT_ALLOWED): a credential is never sent without a host decision.</param>
    /// <param name="browser">The Browser engine runtime (build-browser-engine); null when this host does not compose it.</param>
    /// <param name="refusalAudit">Records a link refusal in the platform audit (runner.connection.link-refused), best effort; null when this host composes no audit.</param>
    /// <param name="linkLogins">Reads the login name and frozen pair of the run's link for the LOGIN_NOT_IN_VAULT message (R3-B5); null leaves the message without login detail.</param>
    /// <param name="entryNamer">Builds the logical vault entry name for that message (never logged, never in a span); null leaves the message without it.</param>
    public DefinitionToolRuntime(
        IConnectorDefinitionStore definitions, IConnectionStore connections, ConnectorManifestValidator validator, IConnectorRegistry registry,
        IHttpDefinitionEngine engine, IResultArtifactSink sink, ISessionProvider sessions, BaseUrlPolicy baseUrlPolicy, IProjectConnectionLinkGate linkGate, ILogger<DefinitionToolRuntime> logger,
        IConnectorSecretDeliveryAudit? audit = null,
        AgentPlatform.RelationalEngine.Application.Execution.IRelationalToolRuntime? relational = null,
        ICredentialHostPolicy? hostPolicy = null,
        AgentPlatform.BrowserEngine.Application.Execution.IBrowserToolRuntime? browser = null,
        IProjectLinkRefusalAudit? refusalAudit = null,
        ILinkLoginReader? linkLogins = null,
        IVaultEntryNamer? entryNamer = null)
    {
        _linkGate = linkGate;
        _refusalAudit = refusalAudit;
        _linkLogins = linkLogins;
        _entryNamer = entryNamer;
        _browser = browser;
        _audit = audit;
        _hostPolicy = hostPolicy;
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
    /// 0. FIRST, before the Relational and Browser dispatch and before anything is loaded: for every tool with a pinned connection, ask the project link gate (the run's project, a FRESH read, never
    ///    cached). No approved link, an unlisted operation of a Selected link, or a replaced login refuses with PROJECT_NOT_LINKED, OPERATION_NOT_ALLOWED or LINK_LOGIN_INVALID and a plain message; nothing
    ///    is sent and no lease is requested. The refusal is flagged LinkRefused (the step fails, never retried, never shown to the model) and audited best effort.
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
        if (tool.Pin is { } linkPin)
        {
            // build-project-connections D4, SE-P13: the gate runs before the Relational and Browser dispatch, for every tool that pins a connection. The project comes from the run, never from the arguments.
            var gate = await _linkGate.CheckAsync(call.TenantId, call.RunId, linkPin.ConnectionId, linkPin.OperationKey, cancellationToken).ConfigureAwait(false);
            if (!gate.IsAllowed)
            {
                var code = gate.Result switch
                {
                    ProjectLinkGateResult.OperationNotAllowed => OperationNotAllowedCode,
                    ProjectLinkGateResult.LoginInvalid => LinkLoginInvalidCode,
                    ProjectLinkGateResult.WritableLogin => WritableLoginNotAllowedCode,
                    _ => ProjectNotLinkedCode,
                };
                return await RefuseLinkAsync(call, linkPin, code, gate.ConnectionName, gate.ProjectId, cancellationToken).ConfigureAwait(false);
            }
        }

        if (IsRelationalTool(call)) { return await RunRelationalAsync(call, cancellationToken).ConfigureAwait(false); } // build-data-engine-relational
        if (IsBrowserTool(tool)) { return await RunBrowserAsync(call, cancellationToken).ConfigureAwait(false); } // build-browser-engine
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

        // Credential delivery (build-connector-credentials part 2). A manifest whose auth type is not "none" needs a leased credential applied per its placement.
        // Everything that can be refused WITHOUT touching the Broker is refused first: an unsupported placement (database-login), no credential scope, no audit
        // sink, or a stored tool whose fixed values name the very parameter the credential occupies (N1, again at run time).
        var auth = manifest.Auth;
        var hasScope = tool.CredentialTargetType is not null && tool.CredentialScopeName is not null;
        var needsCredential = !string.Equals(auth.Type, "none", StringComparison.Ordinal);
        var connectorLabel = "definition:" + version.DefinitionId.ToString("D"); // hyphenated: a 32-digit hex run would trip the audit secret guard
        var scopeLabel = tool.CredentialScopeName ?? "none";
        CredentialHostGuard? hostGuard = null;
        string? hostPolicyText = null;
        string? hostText = null;
        if (needsCredential)
        {
            if (tool.FixedParametersJson is { } fixedJson && FixedNamesCredential(fixedJson, auth))
            {
                return DefinitionToolOutcome.Refuse(DefinitionRunCodes.DefinitionInvalid, "This tool's fixed parameters name the parameter that carries the credential, so nothing was run.");
            }

            if (!ConnectorCredential.IsSupported(auth))
            {
                await RecordDeliveryAsync(call, connectorLabel, scopeLabel, null, false, "PlacementUnsupported", auth.PlacementIn ?? auth.Type, false, cancellationToken).ConfigureAwait(false);
                return DefinitionToolOutcome.Refuse(PlacementNotSupported, "This connector's authentication placement is not supported by this engine, so nothing was run.");
            }

            if (!hasScope)
            {
                return DefinitionToolOutcome.Refuse(CredentialScopeRequired, "This tool's connector needs a credential but the tool has no credential scope, so nothing was run.");
            }

            if (_audit is null)
            {
                return DefinitionToolOutcome.Refuse(CredentialAuditFailed, "No audit record can be written for this credential, so nothing was run.");
            }

            // Destination binding (owner decision 2026-11-20): decided on the FINAL request URL, after argument validation and URL assembly, BEFORE any session or lease is opened.
            // A refusal sends nothing and requests no credential; the withheld credential is audited. The same guard decides again for every page (C33) inside the engine.
            var guardedUri = new Uri(built.Url!);
            hostGuard = _hostPolicy is null ? null : new CredentialHostGuard(_hostPolicy, call.TenantId, tool.CredentialTargetType!, tool.CredentialScopeName!, CredentialRevisionState.Active, CredentialHostPurpose.RunCall, revision.RevisionId);
            var (decidedHost, decision) = hostGuard is null
                ? (null, CredentialHostDecision.Refuse(CredentialHostRefusal.Unavailable))
                : await hostGuard.DecideAsync(guardedUri, cancellationToken).ConfigureAwait(false);
            if (!decision.MayDeliver)
            {
                await RecordDeliveryAsync(call, connectorLabel, scopeLabel, null, false, decision.ReasonCode ?? "Refused", auth.PlacementIn ?? auth.Type, false, cancellationToken, "Refused", decidedHost?.Display).ConfigureAwait(false);
                _logger.LogWarning("Node {NodeId}: the credential of definition tool {ToolName} is not allowed to go to its host ({Reason}); nothing was sent.", call.NodeId, tool.ToolName, decision.ReasonCode);
                return DefinitionToolOutcome.Refuse(DefinitionRunCodes.CredentialHostNotAllowed, "This tool's credential is not allowed to be sent to the connection's host, so nothing was run.");
            }

            hostPolicyText = decision.HostPolicy;
            hostText = decidedHost?.Display;
        }

        IRuntimeSessionHandle? session = null;
        var scrubValues = (IReadOnlyList<string>)Array.Empty<string>();
        try
        {
            if (hasScope)
            {
                try
                {
                    // One lease per step execution that needs a credential, short-lived: the step's own time budget plus a margin (the Broker clamps it).
                    // The Broker token is minted for exactly the run's tenant (the scope below), never from anything the model or a client supplied.
                    using var tenantScope = ServiceCallScope.ForTenant(call.TenantId);
                    session = await _sessions.OpenAsync(
                        new SessionRequest(new RunId(call.RunId), call.NodeId, tool.CredentialTargetType!, tool.CredentialScopeName!, TimeSpan.FromSeconds(timeout) + LeaseMargin, false, new Dictionary<string, string>(), pin.ConnectionId, pin.OperationKey),
                        cancellationToken).ConfigureAwait(false);
                }
                catch (CredentialCheckoutDeniedException denied) when (IsLinkRefusalCode(denied.Code))
                {
                    // D4: the Broker's own link decision (a race with the early gate, or a gate that read an older state): the same refusal, the same plain message, nothing delivered.
                    if (needsCredential)
                    {
                        await RecordDeliveryAsync(call, connectorLabel, scopeLabel, null, false, denied.Code, auth.PlacementIn ?? auth.Type, false, cancellationToken).ConfigureAwait(false);
                    }

                    return await RefuseLinkAsync(call, pin, denied.Code!, detail.Connection.Name, null, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // Type only: nothing about a lease request belongs in a log line.
                    _logger.LogWarning("Node {NodeId}: session for definition tool {ToolName} could not be opened ({FailureType}).", call.NodeId, tool.ToolName, ex.GetType().Name);
                    if (needsCredential)
                    {
                        await RecordDeliveryAsync(call, connectorLabel, scopeLabel, null, false, ex is CredentialCheckoutDeniedException ? "LeaseDenied" : "LeaseFailed", auth.PlacementIn ?? auth.Type, false, cancellationToken).ConfigureAwait(false);
                    }

                    return new DefinitionToolOutcome(null, "credential_unavailable", "The credential for this tool could not be checked out.", false);
                }
            }

            if (needsCredential)
            {
                var delivered = await DeliverCredentialAsync(call, session, auth, connectorLabel, scopeLabel, hostPolicyText, hostText, cancellationToken).ConfigureAwait(false);
                if (delivered.Failure is not null)
                {
                    return delivered.Failure;
                }

                engineRequest = engineRequest with { Credential = delivered.Credential, HostGuard = hostGuard };
                scrubValues = delivered.Credential!.ScrubValues();
            }

            HttpEngineResult result;
            try
            {
                result = await _engine.ExecuteAsync(engineRequest, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (needsCredential && ex is not OperationCanceledException)
            {
                // An exception on a credentialed call is reported by type only and with fixed text: its message or inner exceptions could echo the request.
                _logger.LogWarning("Node {NodeId}: definition tool {ToolName} raised {FailureType}.", call.NodeId, tool.ToolName, ex.GetType().Name);
                return new DefinitionToolOutcome(null, DefinitionRunCodes.UpstreamError, "The call to the upstream failed.", false);
            }

            if (!result.IsOk)
            {
                _logger.LogWarning("Node {NodeId}: definition tool {ToolName} failed with {Code}.", call.NodeId, tool.ToolName, result.ErrorCode);
                return new DefinitionToolOutcome(null, result.ErrorCode, SecretScrubber.Scrub(result.ErrorMessage, scrubValues), false);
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
            // The lease is revoked at step end on every path: success, failure, timeout, cancel or exception. The close never throws past this block: a revoke
            // failure is logged by type inside the Broker client and never fails the step (the Broker's reaper and the lease's own expiry are the backstop).
            if (session is not null)
            {
                try
                {
                    using var tenantScope = ServiceCallScope.ForTenant(call.TenantId);
                    await _sessions.CloseAsync(session).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    _logger.LogWarning("Node {NodeId}: closing the credential session failed ({FailureType}).", call.NodeId, ex.GetType().Name);
                }
            }
        }
    }

    /// <summary>Builds the refusal outcome of a project link refusal, with the plain message, and audits it best effort. Nothing was sent and no lease was requested (or the lease was denied).</summary>
    /// <param name="call">The call.</param>
    /// <param name="pin">The tool's pin (connection and operation).</param>
    /// <param name="code">PROJECT_NOT_LINKED, OPERATION_NOT_ALLOWED, LINK_LOGIN_INVALID, LOGIN_NOT_IN_VAULT or WRITABLE_LOGIN_NOT_ALLOWED.</param>
    /// <param name="connectionName">The connection's name for the message, or null (then "this connection").</param>
    /// <param name="projectId">The run's project, when known (for the audit).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The refusal, flagged LinkRefused: the step fails with this message, it is not shown to the model and not retried.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Build the plain message for the code (the connection's name; for an unlisted operation, the operation's display name read from the pinned definition version's manifest, else its key).
    /// 2. Audit runner.connection.link-refused best effort (a failure never changes the refusal).
    /// 3. Return the refusal flagged LinkRefused.
    /// </remarks>
    private async Task<DefinitionToolOutcome> RefuseLinkAsync(DefinitionToolCall call, DefinitionPin pin, string code, string? connectionName, Guid? projectId, CancellationToken cancellationToken)
    {
        var name = string.IsNullOrWhiteSpace(connectionName) ? "this connection" : connectionName;
        string message;
        if (code == LoginNotInVaultCode)
        {
            message = await LoginNotInVaultMessageAsync(call, pin, name, cancellationToken).ConfigureAwait(false);
        }
        else if (code == OperationNotAllowedCode)
        {
            var operation = await OperationDisplayNameAsync(call.TenantId, pin, cancellationToken).ConfigureAwait(false);
            message = $"This project's link to {name} does not allow {operation}.";
        }
        else if (code == WritableLoginNotAllowedCode)
        {
            message = AgentPlatform.RelationalEngine.Domain.RelationalErrorCodes.MessageFor(AgentPlatform.RelationalEngine.Domain.RelationalErrorCodes.WritableLoginNotAllowed);
        }
        else if (code == LinkLoginInvalidCode)
        {
            message = $"This project's login for {name} was replaced on the connection; a project admin must choose a login again.";
        }
        else
        {
            code = ProjectNotLinkedCode;
            message = $"This project cannot use {name}. A project admin can link it on the connection's Projects tab.";
        }

        _logger.LogWarning("Node {NodeId}: the call to connection {ConnectionId} was refused by the project link check ({Code}); nothing was sent and no lease was requested.", call.NodeId, pin.ConnectionId, code);
        if (_refusalAudit is not null)
        {
            await _refusalAudit.RecordAsync(new ProjectLinkRefusal(call.TenantId, projectId, call.RunId, call.NodeId, pin.ConnectionId, pin.OperationKey, call.Tool.ToolVersionId, code, call.Capability), cancellationToken).ConfigureAwait(false);
        }

        return new DefinitionToolOutcome(null, code, message, true, LinkRefused: true);
    }

    /// <summary>Builds the plain LOGIN_NOT_IN_VAULT message: "The login &lt;login name&gt; is not in the vault yet. Ask your vault team to store it at &lt;vault entry name&gt;." (R3-B5, SE-R06).</summary>
    /// <param name="call">The call (the run and its tenant).</param>
    /// <param name="pin">The tool's pin (the connection).</param>
    /// <param name="connectionName">The connection's name, used when the login cannot be read.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The message. The entry name is the LOGICAL name (own tenant id, frozen target type and scope, in the form the Broker's backend reads); it goes only into this message, never a log line, span or audit record.</returns>
    /// <remarks>Steps: read the run's link login (fresh; the project comes from the run); with a login and a valid pair build the full message; otherwise a message that names the connection and asks the vault team to store the login.</remarks>
    private async Task<string> LoginNotInVaultMessageAsync(DefinitionToolCall call, DefinitionPin pin, string connectionName, CancellationToken cancellationToken)
    {
        var facts = _linkLogins is null ? null : await _linkLogins.FindAsync(call.TenantId, call.RunId, pin.ConnectionId, cancellationToken).ConfigureAwait(false);
        var entry = facts is null || _entryNamer is null ? null : _entryNamer.EntryName(call.TenantId, facts.TargetType, facts.ScopeName);
        return facts is not null && entry is not null
            ? $"The login {facts.LoginName} is not in the vault yet. Ask your vault team to store it at {entry}."
            : $"The login for {connectionName} is not in the vault yet. Ask your vault team to store it.";
    }

    /// <summary>Reads the display name of the pinned operation from the pinned definition version's manifest; falls back to the key (or "this operation").</summary>
    /// <param name="tenantId">The run's tenant.</param>
    /// <param name="pin">The tool's pin.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The name to show in the plain message.</returns>
    private async Task<string> OperationDisplayNameAsync(Guid tenantId, DefinitionPin pin, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(pin.OperationKey))
        {
            return "this operation";
        }

        try
        {
            var version = await _definitions.FindVersionAsync(tenantId, pin.DefinitionVersionId, cancellationToken).ConfigureAwait(false);
            var operation = AgentPlatform.AgentCatalog.Application.ProjectLinks.LinkOperationReader.Read(version?.ManifestJson).FirstOrDefault(o => string.Equals(o.Key, pin.OperationKey, StringComparison.Ordinal));
            return operation?.DisplayName ?? pin.OperationKey;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning("The operation name for a link refusal could not be read ({FailureType}); the key is shown instead.", ex.GetType().Name);
            return pin.OperationKey;
        }
    }

    /// <summary>The outcome of building the credential for one call: the credential, or the outcome to return instead.</summary>
    /// <param name="Credential">The credential ready to put on the wire, or null on failure.</param>
    /// <param name="Failure">The outcome to return when delivery was refused, or null.</param>
    private sealed record Delivery(ConnectorCredential? Credential, DefinitionToolOutcome? Failure);

    /// <summary>Turns the leased secret into the wire credential for the manifest's placement and records the delivery in the platform audit BEFORE any request is sent.</summary>
    /// <param name="call">The call.</param>
    /// <param name="session">The open session holding the lease.</param>
    /// <param name="auth">The manifest's auth block.</param>
    /// <param name="connectorLabel">The audit label of the connector.</param>
    /// <param name="scopeLabel">The credential scope name.</param>
    /// <param name="hostPolicy">The destination binding outcome of the call (Bound or Unbound), recorded with the delivery.</param>
    /// <param name="host">The normalised destination the decision was made for, recorded with the delivery.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The credential, or the outcome that refuses the call.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Read the delivered secret fields from the session (none means the Broker's lease carried no value: audited as an error, call refused).
    /// 2. Build the credential for the placement; a missing field is audited as an error and refused. The revealed copy of the fields is cleared at once.
    /// 3. Write the delivery audit record with required = true: if the write fails, nothing is sent and the caller's finally revokes the lease.
    /// </remarks>
    private async Task<Delivery> DeliverCredentialAsync(DefinitionToolCall call, IRuntimeSessionHandle? session, ManifestAuth auth, string connectorLabel, string scopeLabel, string? hostPolicy, string? host, CancellationToken cancellationToken)
    {
        var carrier = session as ICredentialSessionHandle;
        var placementLabel = auth.PlacementIn ?? auth.Type;
        var issuedLabel = carrier?.IssuedScopeName ?? scopeLabel; // SE-P12: the audit shows the ISSUED pair (the project link's login), with the link and its revision
        var fields = carrier?.LeasedSecret?.Reveal();
        if (fields is null || fields.Count == 0)
        {
            await RecordDeliveryAsync(call, connectorLabel, issuedLabel, carrier?.LeaseId, false, "NoSecretDelivered", placementLabel, false, cancellationToken, hostPolicy, host, carrier?.LinkId, carrier?.LinkRevisionId).ConfigureAwait(false);
            return new Delivery(null, new DefinitionToolOutcome(null, "credential_unavailable", "The credential for this tool could not be checked out.", false));
        }

        ConnectorCredentialResult created;
        try
        {
            created = ConnectorCredential.Create(auth, fields);
        }
        finally
        {
            fields.Clear();
        }

        if (!created.IsOk || created.Credential is null)
        {
            await RecordDeliveryAsync(call, connectorLabel, issuedLabel, carrier!.LeaseId, false, created.FailureCode == ConnectorCredentialResult.PlacementNotSupported ? "PlacementUnsupported" : "SecretFieldMissing", placementLabel, false, cancellationToken, hostPolicy, host, carrier.LinkId, carrier.LinkRevisionId).ConfigureAwait(false);
            return new Delivery(null, new DefinitionToolOutcome(null, "credential_unavailable", "The credential for this tool does not fit this connector's authentication, so nothing was run.", false));
        }

        try
        {
            await RecordDeliveryAsync(call, connectorLabel, issuedLabel, carrier!.LeaseId, true, null, KindLabel(created.Credential.Kind), true, cancellationToken, hostPolicy, host, carrier.LinkId, carrier.LinkRevisionId).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError("Node {NodeId}: the secret delivery audit record could not be written ({FailureType}); nothing was sent.", call.NodeId, ex.GetType().Name);
            return new Delivery(null, new DefinitionToolOutcome(null, CredentialAuditFailed, "The credential could not be delivered because its audit record could not be written, so nothing was run.", false));
        }

        return new Delivery(created.Credential, null);
    }

    /// <summary>Writes one secret-delivery audit record (ids, names and the placement only; never a value).</summary>
    /// <param name="call">The call.</param>
    /// <param name="connectorLabel">The audit label of the connector.</param>
    /// <param name="scopeLabel">The credential scope name.</param>
    /// <param name="leaseId">The lease id, or null when none was obtained.</param>
    /// <param name="delivered">True when the credential was applied.</param>
    /// <param name="reason">The fixed reason code of a failed delivery, or null.</param>
    /// <param name="placement">The placement label.</param>
    /// <param name="required">True when a failed write must throw.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <param name="hostPolicy">The binding outcome (Bound, or the refusal code when the destination is not the approved connection's), or null.</param>
    /// <param name="host">The normalised destination, or null.</param>
    /// <param name="linkId">The project link whose login was issued (SE-P12), or null.</param>
    /// <param name="linkRevisionId">The Approved link revision the issued pair came from, or null.</param>
    private Task RecordDeliveryAsync(DefinitionToolCall call, string connectorLabel, string scopeLabel, Guid? leaseId, bool delivered, string? reason, string? placement, bool required, CancellationToken cancellationToken, string? hostPolicy = null, string? host = null, Guid? linkId = null, Guid? linkRevisionId = null) =>
        _audit is null
            ? Task.CompletedTask
            : _audit.RecordAsync(new ConnectorSecretDelivery(call.TenantId, call.RunId, call.NodeId, connectorLabel, "http-api", scopeLabel, leaseId, delivered, reason, placement, HostPolicy: hostPolicy, Host: host, LinkId: linkId, LinkRevisionId: linkRevisionId), required, cancellationToken);

    /// <summary>The audit label of a credential placement.</summary>
    /// <param name="kind">The credential kind.</param>
    /// <returns>header, query, basic or bearer.</returns>
    private static string KindLabel(CredentialKind kind) => kind switch
    {
        CredentialKind.Header => "header",
        CredentialKind.Query => "query",
        CredentialKind.Basic => "basic",
        _ => "bearer",
    };

    /// <summary>Tells whether a tool's fixed-parameter JSON names the parameter the manifest's credential occupies (N1 at run time).</summary>
    /// <param name="fixedParametersJson">The fixed values (a JSON object).</param>
    /// <param name="auth">The manifest's auth block.</param>
    /// <returns>True when a fixed name is the credential's parameter; an unparsable text is also treated as a conflict (the call is refused).</returns>
    private static bool FixedNamesCredential(string fixedParametersJson, ManifestAuth auth)
    {
        try
        {
            using var document = JsonDocument.Parse(fixedParametersJson, new JsonDocumentOptions { MaxDepth = 4 });
            return document.RootElement.ValueKind != JsonValueKind.Object
                || document.RootElement.EnumerateObject().Any(p => DefinitionRequestBuilder.OccupiedByCredential(auth, p.Name));
        }
        catch (JsonException)
        {
            return true;
        }
    }
}
