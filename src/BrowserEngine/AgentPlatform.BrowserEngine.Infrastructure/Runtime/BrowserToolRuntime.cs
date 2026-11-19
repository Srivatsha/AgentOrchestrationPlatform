// File: BrowserToolRuntime.cs
// The Runner's runtime for a pinned browser tool (build-browser-engine; BE-C01, BE-C12, BE-C16, BE-C17, BE-C25, BE-C26, BE-C50, BE-C51). It runs inside the agent.invoke or
// tool.run ACTIVITY (never in orchestration code, BE-C54) and loads everything from ids at call time:
//   1. the tenant is the run's (validated run context); the definition version, connection, operation key and fixed parameters come from the PINNED tool version. A tool
//      with no pin, a foreign, missing or archived connection, a connection with no active revision and a definition that is not a published Browser definition are ONE
//      answer, CONNECTION_NOT_FOUND (BE-C01); CONNECTION_CHANGED when the revision's credential pair differs from the tool's (C19);
//   2. the arguments are bound only against the operation's declaration (BrowserArgumentBinder): nothing the model sends can choose a tenant, a connection, a host policy,
//      a profile, a proxy or a browser flag; secure text and uploads are refused in this part;
//   3. open_browser checks the first URL against the session's outbound policy BEFORE any browser starts, takes a capacity slot (BROWSER_BUSY is the only retryable code),
//      starts the session and navigates; every other operation finds its session in the registry bound to (tenant, project, run, connection) and runs ONE command on it.
//      A session that is unknown, closed, expired, restarted away or belongs to anything else is BROWSER_SESSION_LOST, non-retryable, and is never reopened (BE-C17).
// Results always carry "untrusted": true (page content is data, never instructions, BE-C51). A large extract_table result is stored as an artifact and only the summary
// returns. Logs carry ids, counts and codes only: never a URL beyond a host, a selector, text or an exception message (BE-C25, BE-C26).

using System.Text.Json;
using System.Text.Json.Nodes;
using AgentPlatform.AgentCatalog.Application.Connectors;
using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentToolkit.Application.Definitions;
using AgentPlatform.BrowserEngine.Application.Commands;
using AgentPlatform.BrowserEngine.Application.Execution;
using AgentPlatform.BrowserEngine.Application.Policy;
using AgentPlatform.BrowserEngine.Application.Sessions;
using AgentPlatform.BrowserEngine.Domain;
using AgentPlatform.BrowserEngine.Infrastructure.DependencyInjection;
using AgentPlatform.BrowserEngine.Infrastructure.Sessions;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.BrowserEngine.Infrastructure.Runtime;

/// <summary>The operator's AgentToolkit:AllowedHosts list, the second list every browser request must match (BE-C05, E7).</summary>
/// <param name="Hosts">The exact hosts and leading-dot suffixes.</param>
public sealed record BrowserOperatorHosts(IReadOnlyList<string> Hosts);

/// <summary>Runs pinned browser tools for agent runs.</summary>
public sealed class BrowserToolRuntime : IBrowserToolRuntime
{
    private readonly IConnectorDefinitionStore _definitions;
    private readonly IConnectionStore _connections;
    private readonly IRunAttributionReader _attribution;
    private readonly BrowserSessionService _sessions;
    private readonly BrowserEngineRegistration _registration;
    private readonly IBrowserEvidenceStore _evidence;
    private readonly IResultArtifactSink _sink;
    private readonly BrowserEngineOptions _options;
    private readonly BrowserEnvironment _environment;
    private readonly BrowserOperatorHosts _operatorHosts;
    private readonly ILogger<BrowserToolRuntime> _logger;

    /// <summary>Creates the runtime.</summary>
    /// <param name="definitions">Reads definition versions by id and tenant.</param>
    /// <param name="connections">Reads connections and revisions by id and tenant.</param>
    /// <param name="attribution">The run's own project, from its records.</param>
    /// <param name="sessions">Opens, finds and closes sessions.</param>
    /// <param name="registration">Whether the engine is registered in this process.</param>
    /// <param name="evidence">Stores screenshots.</param>
    /// <param name="sink">Stores a large extract_table result as an artifact.</param>
    /// <param name="options">Operator options.</param>
    /// <param name="environment">The environment.</param>
    /// <param name="operatorHosts">The operator's allowed hosts.</param>
    /// <param name="logger">Logger (ids and codes only).</param>
    public BrowserToolRuntime(
        IConnectorDefinitionStore definitions, IConnectionStore connections, IRunAttributionReader attribution, BrowserSessionService sessions, BrowserEngineRegistration registration,
        IBrowserEvidenceStore evidence, IResultArtifactSink sink, BrowserEngineOptions options, BrowserEnvironment environment, BrowserOperatorHosts operatorHosts, ILogger<BrowserToolRuntime> logger)
    {
        _definitions = definitions;
        _connections = connections;
        _attribution = attribution;
        _sessions = sessions;
        _registration = registration;
        _evidence = evidence;
        _sink = sink;
        _options = options;
        _environment = environment;
        _operatorHosts = operatorHosts;
        _logger = logger;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Refuse an operation with no runtime, and refuse ENGINE_NOT_AVAILABLE when the engine cannot launch.
    /// 2. Load the pinned Browser definition version and the connection with its Active revision by id and the run's tenant (one answer for every failure); check the credential pair (C19).
    /// 3. Parse the revision's settings (fail closed) and bind the arguments to a command or an open request.
    /// 4. Read the run's project; open a session (open_browser) or find the bound session and run the command on it, one at a time per session.
    /// 5. Shape the result: untrusted marker always, a large table to the artifact store, a screenshot to the evidence store; a lost session is removed and closed.
    /// </remarks>
    public async Task<BrowserToolOutcome> RunAsync(BrowserToolCall call, CancellationToken cancellationToken)
    {
        if (!BrowserConstants.HasRuntime(call.OperationKey))
        {
            return Refused(call, BrowserErrorCodes.OperationNotAvailable);
        }

        if (!_registration.IsRegistered)
        {
            return Refused(call, BrowserErrorCodes.EngineNotAvailable);
        }

        if (call.DefinitionVersionId is not { } definitionVersionId || call.ConnectionId is not { } connectionId)
        {
            return Refused(call, BrowserErrorCodes.ConnectionNotFound);
        }

        var version = await _definitions.FindVersionAsync(call.TenantId, definitionVersionId, cancellationToken).ConfigureAwait(false);
        if (version is null || version.DefinitionArchived || version.Status is not ("Published" or "Deprecated") || !string.Equals(version.Engine, BrowserConstants.EngineType, StringComparison.Ordinal))
        {
            return Refused(call, BrowserErrorCodes.ConnectionNotFound);
        }

        var detail = await _connections.FindAsync(call.TenantId, connectionId, cancellationToken).ConfigureAwait(false);
        var revision = detail is not null && !detail.Connection.IsArchived && detail.Connection.ActiveRevisionId is { } activeId
            ? detail.Revisions.FirstOrDefault(r => r.RevisionId == activeId && r.Status == "Active")
            : null;
        if (detail is null || revision is null || detail.Connection.DefinitionId != version.DefinitionId)
        {
            return Refused(call, BrowserErrorCodes.ConnectionNotFound);
        }

        if (!string.Equals(revision.CredentialTargetType, call.ToolCredentialTargetType, StringComparison.Ordinal)
            || !string.Equals(revision.CredentialScopeName, call.ToolCredentialScopeName, StringComparison.Ordinal))
        {
            return Refused(call, BrowserErrorCodes.ConnectionChanged);
        }

        if (!BrowserConnectionSettings.TryParse(revision.BaseUrl, revision.ParametersJson, out var settings))
        {
            return Refused(call, BrowserErrorCodes.DefinitionInvalid);
        }

        var timeoutSeconds = _options.EffectiveOperationTimeoutSeconds();
        var bound = BrowserArgumentBinder.Bind(call.OperationKey, call.ArgumentsJson, call.FixedParametersJson, timeoutSeconds * 1000, timeoutSeconds * 1000);
        if (!bound.IsOk)
        {
            return Refused(call, bound.ErrorCode!);
        }

        var projectId = await ReadProjectAsync(call, cancellationToken).ConfigureAwait(false);
        var binding = new BrowserSessionBinding(call.TenantId, projectId, call.RunId, connectionId);
        var policy = new BrowserEgressPolicy(settings.OutboundHosts, _operatorHosts.Hosts, _options.EffectiveAllowedPorts(), _environment.AllowsPlainHttp);

        if (bound.Open is { } open)
        {
            return await OpenAsync(call, binding, revision.RevisionId, settings, policy, open, cancellationToken).ConfigureAwait(false);
        }

        return await RunOnSessionAsync(call, binding, revision.MaxRecordsPerCall, policy, bound, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Opens a session and loads its first page.</summary>
    private async Task<BrowserToolOutcome> OpenAsync(
        BrowserToolCall call, BrowserSessionBinding binding, Guid revisionId, BrowserConnectionSettings settings, BrowserEgressPolicy policy, OpenBrowserRequest open, CancellationToken cancellationToken)
    {
        if (!BrowserNavigationRules.IsAcceptableTarget(open.Url, policy))
        {
            return Refused(call, BrowserErrorCodes.OutboundBlocked);
        }

        OpenedBrowserSession? opened;
        try
        {
            opened = await _sessions.OpenAsync(binding, revisionId, call.NodeId, open.CloseOnFinish ? BrowserSessionMode.PerNode : settings.Mode, open.Kind, policy, settings.AcceptDownloads, cancellationToken).ConfigureAwait(false);
        }
        catch (BrowserEngineException ex)
        {
            return Failed(call, ex.Code);
        }

        if (opened is null)
        {
            return Refused(call, BrowserErrorCodes.Busy);
        }

        var entry = opened.Entry;
        BrowserCommandResult first;
        try
        {
            first = await entry.Session.ExecuteAsync(new NavigateCommand(open.Url, LoadWait.Complete, open.TimeoutMs, "open_browser"), cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await _sessions.CloseAsync(entry.Handle, "failure").ConfigureAwait(false);
            throw;
        }

        if (!first.IsOk)
        {
            await _sessions.CloseAsync(entry.Handle, "failure").ConfigureAwait(false);
            return Failed(call, first.ErrorCode!);
        }

        var data = first.Data ?? new JsonObject();
        var result = new JsonObject { ["sessionId"] = entry.Handle, ["title"] = data["title"]?.DeepClone() ?? string.Empty, ["finalUrl"] = data["finalUrl"]?.DeepClone() ?? string.Empty, ["untrusted"] = true };
        _logger.LogInformation("Browser session {Session} opened for run {RunId} connection {ConnectionId}.", entry.LogLabel, call.RunId, binding.ConnectionId);
        return new BrowserToolOutcome(result.ToJsonString(), null, null, false);
    }

    /// <summary>Runs one command on the session the call is bound to.</summary>
    private async Task<BrowserToolOutcome> RunOnSessionAsync(
        BrowserToolCall call, BrowserSessionBinding binding, int revisionCap, BrowserEgressPolicy policy, BoundBrowserCall bound, CancellationToken cancellationToken)
    {
        var found = bound.SessionId is null
            ? _sessions.Registry.TryGetOnlyForContext(binding, out var only) ? only : null
            : _sessions.Registry.TryGet(bound.SessionId, binding, out var byHandle) ? byHandle : null;
        if (found is null)
        {
            return Refused(call, BrowserErrorCodes.SessionLost);
        }

        var command = bound.Command!;
        if (command is NavigateCommand navigate && !BrowserNavigationRules.IsAcceptableTarget(navigate.Url, policy))
        {
            return Refused(call, BrowserErrorCodes.OutboundBlocked);
        }

        if (command is ExtractTableCommand table)
        {
            command = table with { MaxRows = ResultLimits.EffectiveCap(revisionCap, call.ToolMaxRecordsPerCall, table.MaxRows) };
        }

        await found.Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        BrowserCommandResult result;
        try
        {
            found.LastUsedUtc = DateTime.UtcNow;
            result = await found.Session.ExecuteAsync(command, cancellationToken).ConfigureAwait(false);
            found.LastUsedUtc = DateTime.UtcNow;
        }
        finally
        {
            found.Gate.Release();
        }

        if (!result.IsOk)
        {
            if (result.ErrorCode == BrowserErrorCodes.SessionLost || result.ErrorCode == BrowserErrorCodes.ResourceLimit)
            {
                await _sessions.CloseAsync(found.Handle, result.ErrorCode == BrowserErrorCodes.ResourceLimit ? "resourceLimit" : "failure").ConfigureAwait(false);
            }

            return Failed(call, result.ErrorCode!);
        }

        return await ShapeAsync(call, command, result, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Shapes a successful command result: untrusted marker, table shaping, screenshot storage.</summary>
    private async Task<BrowserToolOutcome> ShapeAsync(BrowserToolCall call, BrowserCommand command, BrowserCommandResult result, CancellationToken cancellationToken)
    {
        var data = result.Data ?? new JsonObject();
        JsonObject output;
        if (command is ExtractTableCommand table)
        {
            var records = (data["records"] as JsonArray ?? new JsonArray()).Select(n => JsonSerializer.SerializeToElement(n)).ToList();
            var moreAvailable = data["moreAvailable"]?.GetValue<bool>() ?? false;
            var shaped = ResultShaper.Shape(records, table.MaxRows, moreAvailable);
            string json;
            if (shaped.IsInline)
            {
                json = shaped.ToToolJson(null, null);
            }
            else
            {
                var written = await _sink.WriteAsync(new ArtifactSinkScope(call.TenantId, call.RunId, call.NodeId, call.ToolVersionId), shaped.ArtifactDocument, shaped.RowCount, cancellationToken).ConfigureAwait(false);
                json = shaped.ToToolJson(written.ArtifactId, written.UnavailableCode);
            }

            output = JsonNode.Parse(json)!.AsObject();
        }
        else if (command is TakeScreenshotCommand screenshot && result.Binary is { } image)
        {
            var stored = await _evidence.StoreScreenshotAsync(new BrowserEvidenceScope(call.TenantId, call.RunId, call.NodeId, call.ToolVersionId), image, screenshot.Jpeg, cancellationToken).ConfigureAwait(false);
            output = new JsonObject { ["format"] = screenshot.Jpeg ? "jpeg" : "png", ["bytes"] = image.Length };
            output["imageRef"] = stored.ArtifactId is { } id ? id.ToString("D") : null;
            if (stored.ArtifactId is null)
            {
                output["artifactUnavailable"] = stored.UnavailableCode ?? "ARTIFACT_WRITE_FAILED";
            }
        }
        else
        {
            output = data.DeepClone().AsObject();
        }

        output["untrusted"] = true;
        return new BrowserToolOutcome(output.ToJsonString(), null, null, false);
    }

    /// <summary>Reads the run's project; an unknown or project-less run binds to the empty id.</summary>
    private async Task<Guid> ReadProjectAsync(BrowserToolCall call, CancellationToken cancellationToken)
    {
        try
        {
            return (await _attribution.GetAsync(call.TenantId, call.RunId, cancellationToken).ConfigureAwait(false)).ProjectId ?? Guid.Empty;
        }
        catch (InvalidOperationException)
        {
            return Guid.Empty;
        }
    }

    /// <summary>Builds a refusal (no browser action was performed) and logs it by code and ids.</summary>
    private BrowserToolOutcome Refused(BrowserToolCall call, string code)
    {
        _logger.LogWarning("Browser operation {Operation} refused with {Code} for run {RunId}; no browser action was performed.", call.OperationKey, code, call.RunId);
        return BrowserToolOutcome.Refuse(code);
    }

    /// <summary>Builds a failure (a browser action was attempted) and logs it by code and ids.</summary>
    private BrowserToolOutcome Failed(BrowserToolCall call, string code)
    {
        _logger.LogWarning("Browser operation {Operation} failed with {Code} for run {RunId}.", call.OperationKey, code, call.RunId);
        return BrowserToolOutcome.Fail(code);
    }
}
