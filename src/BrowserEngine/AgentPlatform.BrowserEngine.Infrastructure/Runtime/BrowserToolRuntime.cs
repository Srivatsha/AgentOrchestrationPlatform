// File: BrowserToolRuntime.cs
// The Runner's runtime for a pinned browser tool (build-browser-engine; BE-C01, BE-C12, BE-C16..BE-C25, BE-C28, BE-C35..BE-C38, BE-C43, BE-C50, BE-C51, BE-C56). It runs inside the
// agent.invoke or tool.run ACTIVITY (never in orchestration code, BE-C54) and loads everything from ids at call time:
//   1. the tenant is the run's (validated run context); the definition version, connection, operation key and fixed parameters come from the PINNED tool version. A tool
//      with no pin, a foreign, missing or archived connection, a connection with no active revision and a definition that is not a published Browser definition are ONE
//      answer, CONNECTION_NOT_FOUND (BE-C01); CONNECTION_CHANGED when the revision's credential pair differs from the tool's (C19);
//   2. the arguments are bound only against the operation's declaration (BrowserArgumentBinder): nothing the model sends can choose a tenant, a connection, a host policy,
//      a profile, a proxy or a browser flag; a secure reference is accepted only from the tool's FIXED parameters (BE-C18);
//   3. open_browser checks the first URL against the session's outbound policy BEFORE any browser starts, takes a capacity slot (BROWSER_BUSY is the only retryable code),
//      starts the session and navigates; every other operation finds its session in the registry bound to (tenant, project, run, connection) and runs ONE command on it.
//      A session that is unknown, closed, expired, restarted away or belongs to anything else is BROWSER_SESSION_LOST, non-retryable, and is never reopened (BE-C17);
//   4. SECURE TEXT (type_into with a fixed secureTextRef): the scope must equal the tool's pinned scope; the lease comes from the Credential Broker for the run's tenant only,
//      the delivery is audited (required, before typing), the engine checks the page at the moment of typing, the lease is revoked in finally on every path, and the value
//      is never in an argument, an output, a log line, a step detail or an audit record (BE-C21, BE-C22, BE-C24);
//   5. UPLOADS come only from artifacts of this run (BE-C43); EVIDENCE (screenshots, trace, downloads) is stored in the run's scope and its ids are returned (BE-C34..BE-C38).
// Results always carry "untrusted": true (page content is data, never instructions, BE-C51). Logs carry ids, counts and codes only: never a URL beyond a host, a selector, text, a
// scope name or an exception message (BE-C25, BE-C26).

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

/// <summary>Gives the secure-text host gate of a connection revision: the ONE place the interim start-host source is chosen and the place the wizard's credential-host policy adapter plugs in.</summary>
public interface ISecureTextHostGateProvider
{
    /// <summary>Gets the gate for a revision's settings.</summary>
    /// <param name="settings">The active revision's settings.</param>
    /// <returns>The gate (fails closed on any doubt).</returns>
    ISecureTextHostGate For(BrowserConnectionSettings settings);
}

/// <summary>The interim provider: the revision's start host only (threat model 7.4).</summary>
public sealed class StartHostGateProvider : ISecureTextHostGateProvider
{
    /// <inheritdoc/>
    public ISecureTextHostGate For(BrowserConnectionSettings settings) => new ConnectionStartHostGate(settings.StartHost);
}

/// <summary>Runs pinned browser tools for agent runs.</summary>
public sealed class BrowserToolRuntime : IBrowserToolRuntime
{
    private static readonly TimeSpan LeaseMargin = TimeSpan.FromSeconds(30);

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
    private readonly IBrowserSessionAudit _audit;
    private readonly ISecureValueLeaser? _leaser;
    private readonly IConnectorSecretDeliveryAudit? _deliveryAudit;
    private readonly IBrowserUploadResolver? _uploads;
    private readonly ISecureTextHostGateProvider _gates;
    private readonly ILogger<BrowserToolRuntime> _logger;

    /// <summary>Creates the runtime.</summary>
    /// <param name="definitions">Reads definition versions by id and tenant.</param>
    /// <param name="connections">Reads connections and revisions by id and tenant.</param>
    /// <param name="attribution">The run's own project, from its records.</param>
    /// <param name="sessions">Opens, finds and closes sessions.</param>
    /// <param name="registration">Whether the engine is registered in this process.</param>
    /// <param name="evidence">Stores screenshots, traces and downloads.</param>
    /// <param name="sink">Stores a large extract_table result as an artifact.</param>
    /// <param name="options">Operator options.</param>
    /// <param name="environment">The environment.</param>
    /// <param name="operatorHosts">The operator's allowed hosts.</param>
    /// <param name="audit">The engine audit seam.</param>
    /// <param name="logger">Logger (ids and codes only).</param>
    /// <param name="leaser">Leases the secure value from the Credential Broker; null means secure text is refused.</param>
    /// <param name="deliveryAudit">Records the credential delivery (required before typing); null means secure text is refused.</param>
    /// <param name="uploads">Resolves upload references to the run's artifacts; null means uploads are refused.</param>
    /// <param name="gates">The secure-text host gate provider; the start-host provider when null.</param>
    public BrowserToolRuntime(
        IConnectorDefinitionStore definitions, IConnectionStore connections, IRunAttributionReader attribution, BrowserSessionService sessions, BrowserEngineRegistration registration,
        IBrowserEvidenceStore evidence, IResultArtifactSink sink, BrowserEngineOptions options, BrowserEnvironment environment, BrowserOperatorHosts operatorHosts,
        IBrowserSessionAudit audit, ILogger<BrowserToolRuntime> logger, ISecureValueLeaser? leaser = null, IConnectorSecretDeliveryAudit? deliveryAudit = null,
        IBrowserUploadResolver? uploads = null, ISecureTextHostGateProvider? gates = null)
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
        _audit = audit;
        _logger = logger;
        _leaser = leaser;
        _deliveryAudit = deliveryAudit;
        _uploads = uploads;
        _gates = gates ?? new StartHostGateProvider();
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Refuse an operation with no runtime, and refuse ENGINE_NOT_AVAILABLE when the engine cannot launch.
    /// 2. Load the pinned Browser definition version and the connection with its Active revision by id and the run's tenant (one answer for every failure); check the credential pair (C19).
    /// 3. Parse the revision's settings (fail closed) and bind the arguments to a command, an open request, a secure text request or an upload request.
    /// 4. Read the run's project; open a session (open_browser) or find the bound session and run the command on it, one at a time per session; a session opened from another revision than the active one is closed (connectionChanged) and the step is refused CONNECTION_CHANGED.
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
        var audit = new BrowserAuditContext(call.TenantId, projectId, call.RunId, call.NodeId, connectionId, revision.RevisionId);

        if (bound.Open is { } open)
        {
            return await OpenAsync(call, binding, audit, settings, policy, open, cancellationToken).ConfigureAwait(false);
        }

        return await RunOnSessionAsync(call, binding, audit, settings, revision.MaxRecordsPerCall, policy, bound, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Opens a session and loads its first page.</summary>
    private async Task<BrowserToolOutcome> OpenAsync(
        BrowserToolCall call, BrowserSessionBinding binding, BrowserAuditContext audit, BrowserConnectionSettings settings, BrowserEgressPolicy policy, OpenBrowserRequest open, CancellationToken cancellationToken)
    {
        if (!BrowserNavigationRules.IsAcceptableTarget(open.Url, policy))
        {
            return Refused(call, BrowserErrorCodes.OutboundBlocked);
        }

        foreach (var stale in _sessions.Registry.ForRun(binding.RunId).Where(e => e.Binding == binding && e.RevisionId != audit.RevisionId))
        {
            await _sessions.CloseAsync(stale.Handle, "connectionChanged").ConfigureAwait(false); // an older revision's session never survives a new open of the same connection
        }

        var scope = new BrowserEvidenceScope(call.TenantId, call.RunId, call.NodeId, call.ToolVersionId);
        var hooks = new BrowserSessionHooks
        {
            Evidence = settings.Evidence,
            ByteBudget = _options.EffectiveSessionByteBudget(),
            StoreArtifact = (kind, bytes, ct) => _evidence.StoreAsync(scope, kind, bytes, ct),
            DownloadAudit = (artifactId, size, host, reason) => _audit.DownloadStoredAsync(audit, artifactId, size, host, reason),
        };

        OpenedBrowserSession? opened;
        try
        {
            opened = await _sessions.OpenAsync(binding, audit.RevisionId, call.NodeId, open.CloseOnFinish ? BrowserSessionMode.PerNode : settings.Mode, open.Kind, policy, settings.AcceptDownloads, hooks, audit, cancellationToken).ConfigureAwait(false);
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
            await _sessions.CloseAsync(entry.Handle, first.ErrorCode == BrowserErrorCodes.ResourceLimit ? "resourceLimit" : "failure").ConfigureAwait(false);
            return Failed(call, first.ErrorCode!, first.Data);
        }

        var data = first.Data ?? new JsonObject();
        var result = new JsonObject { ["sessionId"] = entry.Handle, ["title"] = data["title"]?.DeepClone() ?? string.Empty, ["finalUrl"] = data["finalUrl"]?.DeepClone() ?? string.Empty, ["untrusted"] = true };
        CopyEvidence(data, result);
        _logger.LogInformation("Browser session {Session} opened for run {RunId} connection {ConnectionId}.", entry.LogLabel, call.RunId, binding.ConnectionId);
        return new BrowserToolOutcome(result.ToJsonString(), null, null, false);
    }

    /// <summary>Runs one command on the session the call is bound to.</summary>
    private async Task<BrowserToolOutcome> RunOnSessionAsync(
        BrowserToolCall call, BrowserSessionBinding binding, BrowserAuditContext audit, BrowserConnectionSettings settings, int revisionCap, BrowserEgressPolicy policy, BoundBrowserCall bound, CancellationToken cancellationToken)
    {
        var found = bound.SessionId is null
            ? _sessions.Registry.TryGetOnlyForContext(binding, out var only) ? only : null
            : _sessions.Registry.TryGet(bound.SessionId, binding, out var byHandle) ? byHandle : null;
        if (found is null)
        {
            return Refused(call, BrowserErrorCodes.SessionLost);
        }

        if (found.RevisionId != audit.RevisionId)
        {
            // BE-C16: a session belongs to the connection revision it was opened from; once another revision is active (new base URL, hosts or credential scope) it is closed and never reused.
            await _sessions.CloseAsync(found.Handle, "connectionChanged").ConfigureAwait(false);
            return Refused(call, BrowserErrorCodes.ConnectionChanged);
        }

        if (bound.Secure is { } secure)
        {
            return await RunSecureTextAsync(call, audit, settings, found, secure, cancellationToken).ConfigureAwait(false);
        }

        BrowserCommand command;
        if (bound.Upload is { } upload)
        {
            var prepared = await PrepareUploadAsync(call, audit, upload, cancellationToken).ConfigureAwait(false);
            if (prepared.Outcome is not null)
            {
                return prepared.Outcome;
            }

            command = prepared.Command!;
        }
        else
        {
            command = bound.Command!;
        }

        if (command is NavigateCommand navigate && !BrowserNavigationRules.IsAcceptableTarget(navigate.Url, policy))
        {
            return Refused(call, BrowserErrorCodes.OutboundBlocked);
        }

        if (command is ExtractTableCommand table)
        {
            command = table with { MaxRows = ResultLimits.EffectiveCap(revisionCap, call.ToolMaxRecordsPerCall, table.MaxRows) };
        }

        var result = await ExecuteOnSessionAsync(found, command, call, audit, cancellationToken).ConfigureAwait(false);
        return await FinishAsync(call, found, command, result, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Runs a command under the session's gate (one command at a time) and tracks its last use.</summary>
    /// <remarks>
    /// Steps:
    /// 1. Wait for the session's gate.
    /// 2. Re-check that the revision the session was opened from is STILL the connection's active one (a revision may have been activated while this call waited); on a mismatch run nothing.
    /// 3. Otherwise run the command and track the last use; release the gate in finally.
    /// 4. After the gate is released, a mismatch closes the session ("connectionChanged") and answers CONNECTION_CHANGED.
    /// </remarks>
    private async Task<BrowserCommandResult> ExecuteOnSessionAsync(BrowserSessionEntry found, BrowserCommand command, BrowserToolCall call, BrowserAuditContext audit, CancellationToken cancellationToken)
    {
        var changed = false;
        BrowserCommandResult result;
        await found.Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!await IsRevisionActiveAsync(call, audit, cancellationToken).ConfigureAwait(false))
            {
                changed = true;
                result = BrowserCommandResult.Fail(BrowserErrorCodes.ConnectionChanged);
            }
            else
            {
                found.LastUsedUtc = DateTime.UtcNow;
                result = await found.Session.ExecuteAsync(command, cancellationToken).ConfigureAwait(false);
                found.LastUsedUtc = DateTime.UtcNow;
            }
        }
        finally
        {
            found.Gate.Release();
        }

        if (changed)
        {
            await _sessions.CloseAsync(found.Handle, "connectionChanged").ConfigureAwait(false);
        }

        return result;
    }

    /// <summary>Tells whether the revision a call runs under is still the connection's active revision (and the connection is not archived).</summary>
    /// <remarks>
    /// Steps:
    /// 1. Read the connection; a missing or archived connection, or an active revision other than the call's, is false.
    /// 2. A read failure is false (fail closed); it is logged by exception type only.
    /// </remarks>
    private async Task<bool> IsRevisionActiveAsync(BrowserToolCall call, BrowserAuditContext audit, CancellationToken cancellationToken)
    {
        try
        {
            var detail = await _connections.FindAsync(call.TenantId, audit.ConnectionId, cancellationToken).ConfigureAwait(false);
            return detail is not null && !detail.Connection.IsArchived && detail.Connection.ActiveRevisionId == audit.RevisionId
                && detail.Revisions.Any(r => r.RevisionId == audit.RevisionId && r.Status == "Active");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning("Node {NodeId}: the active revision could not be re-checked ({FailureType}); the step is refused.", call.NodeId, ex.GetType().Name);
            return false;
        }
    }

    /// <summary>Turns a command result into the tool outcome: a failure (closing a lost or limited session) or the shaped output.</summary>
    private async Task<BrowserToolOutcome> FinishAsync(BrowserToolCall call, BrowserSessionEntry found, BrowserCommand command, BrowserCommandResult result, CancellationToken cancellationToken)
    {
        if (!result.IsOk)
        {
            if (result.ErrorCode == BrowserErrorCodes.ConnectionChanged)
            {
                return Refused(call, BrowserErrorCodes.ConnectionChanged);
            }

            if (result.ErrorCode == BrowserErrorCodes.SessionLost || result.ErrorCode == BrowserErrorCodes.ResourceLimit)
            {
                await _sessions.CloseAsync(found.Handle, result.ErrorCode == BrowserErrorCodes.ResourceLimit ? "resourceLimit" : "failure").ConfigureAwait(false);
            }

            return Failed(call, result.ErrorCode!, result.Data);
        }

        return await ShapeAsync(call, command, result, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Runs a secure typing step (see the file header, point 4).</summary>
    /// <remarks>
    /// Steps:
    /// 1. The fixed scope must equal the tool's pinned scope (SECURE_TEXT_SCOPE_MISMATCH, refused and audited); a host with no leaser or no delivery audit refuses (nothing leased); a page host the gate refuses is refused before any lease (S12).
    /// 2. Lease the secret for the run's tenant with the step's time budget plus a margin; a failed lease is CREDENTIAL_UNAVAILABLE (refused, nothing typed).
    /// 3. Build the command with the host gate and the callbacks: before typing the delivery audit and the secure-text audit are written (both required), a refusal is audited.
    /// 4. Run it on the session; clear the holder and revoke the lease in finally on every path (success, refusal, failure, cancellation).
    /// 5. Return only {succeeded} (the engine's result carries nothing else).
    /// </remarks>
    private async Task<BrowserToolOutcome> RunSecureTextAsync(BrowserToolCall call, BrowserAuditContext audit, BrowserConnectionSettings settings, BrowserSessionEntry found, SecureTextRequest request, CancellationToken cancellationToken)
    {
        var scope = call.ToolCredentialScopeName;
        if (scope is null || !string.Equals(request.CredentialScope, scope, StringComparison.Ordinal))
        {
            await _audit.SecureTextRefusedAsync(audit, scope ?? "none", "none", BrowserErrorCodes.SecureTextScopeMismatch).ConfigureAwait(false);
            return Refused(call, BrowserErrorCodes.SecureTextScopeMismatch);
        }

        if (_leaser is null || _deliveryAudit is null)
        {
            await _audit.SecureTextRefusedAsync(audit, scope, "none", BrowserErrorCodes.EngineNotAvailable).ConfigureAwait(false);
            return Refused(call, BrowserErrorCodes.EngineNotAvailable);
        }

        if (found.Session.CurrentUrl is { } currentUrl)
        {
            // S12: ask the host gate about the page the session is on BEFORE leasing; a refusal never leases (the check at the moment of typing stays the authority).
            var preGate = _gates.For(settings);
            var allowed = BrowserUrlNormaliser.TryNormaliseUrl(currentUrl, out var pageUrl) && pageUrl.Host.Kind == HostKind.Name
                && await preGate.IsAllowedAsync(call.TenantId, audit.ConnectionId, scope, pageUrl.Host.Text, cancellationToken).ConfigureAwait(false);
            if (!allowed)
            {
                var preHost = pageUrl is not null && pageUrl.Host.Kind == HostKind.Name ? pageUrl.Host.Text : "none";
                await _audit.SecureTextRefusedAsync(audit, scope, preHost, BrowserErrorCodes.SecureTextHostNotAllowed).ConfigureAwait(false);
                return Refused(call, BrowserErrorCodes.SecureTextHostNotAllowed);
            }
        }

        ISecureValueLease lease;
        try
        {
            lease = await _leaser.LeaseAsync(call.TenantId, call.RunId, call.NodeId, scope, TimeSpan.FromMilliseconds(request.TimeoutMs) + LeaseMargin, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning("Node {NodeId}: the secure text credential could not be leased ({FailureType}).", call.NodeId, ex.GetType().Name);
            await RecordDeliveryAsync(call, scope, null, false, "LeaseFailed", false, cancellationToken).ConfigureAwait(false);
            await _audit.SecureTextRefusedAsync(audit, scope, "none", BrowserErrorCodes.CredentialUnavailable).ConfigureAwait(false);
            return Refused(call, BrowserErrorCodes.CredentialUnavailable);
        }

        SecretText? secret = null;
        try
        {
            secret = lease.Reveal(request.Field);
            if (secret is null)
            {
                await RecordDeliveryAsync(call, scope, null, false, "SecretFieldMissing", false, cancellationToken).ConfigureAwait(false);
                await _audit.SecureTextRefusedAsync(audit, scope, "none", BrowserErrorCodes.CredentialUnavailable).ConfigureAwait(false);
                return Refused(call, BrowserErrorCodes.CredentialUnavailable);
            }

            var gate = _gates.For(settings);
            var revisionChanged = false;
            var context = new SecureTextContext
            {
                HostAllowedAsync = async (host, ct) =>
                {
                    // asked at the moment of typing: the revision must still be the active one, then the host gate decides
                    if (!await IsRevisionActiveAsync(call, audit, ct).ConfigureAwait(false))
                    {
                        revisionChanged = true;
                        return false;
                    }

                    return await gate.IsAllowedAsync(call.TenantId, audit.ConnectionId, scope, host, ct).ConfigureAwait(false);
                },
                AllowPlainHttp = _environment.AllowsPlainHttp,
                BeforeTypingAsync = async (facts, ct) =>
                {
                    await RecordDeliveryAsync(call, scope, null, true, null, true, ct).ConfigureAwait(false);
                    await _audit.SecureTextUsedAsync(audit, scope, facts, ct).ConfigureAwait(false);
                },
                RefusedAsync = async (engineReason, host, ct) =>
                {
                    var reason = revisionChanged && engineReason == BrowserErrorCodes.SecureTextHostNotAllowed ? BrowserErrorCodes.ConnectionChanged : engineReason;
                    if (reason != BrowserErrorCodes.ActionFailed)
                    {
                        await RecordDeliveryAsync(call, scope, null, false, reason, false, ct).ConfigureAwait(false); // an ACTION_FAILED record follows a delivery that already happened
                    }

                    await _audit.SecureTextRefusedAsync(audit, scope, host, reason).ConfigureAwait(false);
                },
            };

            var command = new SecureTypeCommand(request.Target, secret, request.Field, context, request.TimeoutMs, request.Wait);
            var result = await ExecuteOnSessionAsync(found, command, call, audit, cancellationToken).ConfigureAwait(false);
            if (revisionChanged && !result.IsOk)
            {
                await _sessions.CloseAsync(found.Handle, "connectionChanged").ConfigureAwait(false); // the revision was switched between the lease and the typing: nothing was typed
                return Refused(call, BrowserErrorCodes.ConnectionChanged);
            }

            if (result.IsOk)
            {
                // The output of a secure step is exactly {succeeded} (and evidence ids); nothing the page or the engine produced is returned (BE-C23).
                var output = new JsonObject { ["succeeded"] = true, ["untrusted"] = true };
                CopyEvidence(result.Data, output);
                return new BrowserToolOutcome(output.ToJsonString(), null, null, false);
            }

            if (result.ErrorCode == BrowserErrorCodes.ConnectionChanged)
            {
                await _audit.SecureTextRefusedAsync(audit, scope, "none", BrowserErrorCodes.ConnectionChanged).ConfigureAwait(false); // the gate re-check refused before the engine ran
            }

            if (result.ErrorCode == BrowserErrorCodes.SessionLost || result.ErrorCode == BrowserErrorCodes.ResourceLimit)
            {
                await _sessions.CloseAsync(found.Handle, result.ErrorCode == BrowserErrorCodes.ResourceLimit ? "resourceLimit" : "failure").ConfigureAwait(false);
            }

            return IsSecureRefusal(result.ErrorCode) ? Refused(call, result.ErrorCode!) : Failed(call, result.ErrorCode!, result.Data);
        }
        finally
        {
            secret?.Clear();
            try
            {
                await lease.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _logger.LogWarning("Node {NodeId}: closing the secure text credential session failed ({FailureType}).", call.NodeId, ex.GetType().Name);
            }
        }
    }

    /// <summary>The engine codes that mean nothing was typed because of a check, not a failure after typing began.</summary>
    private static bool IsSecureRefusal(string? code) =>
        code is BrowserErrorCodes.ConnectionChanged or BrowserErrorCodes.SecureTextHostNotAllowed or BrowserErrorCodes.SecureTextFrameNotAllowed or BrowserErrorCodes.SecureTextTargetNotAllowed or BrowserErrorCodes.AuditFailed;

    /// <summary>Writes the credential delivery audit record (ids and names only; never a value).</summary>
    private async Task RecordDeliveryAsync(BrowserToolCall call, string scope, Guid? leaseId, bool delivered, string? reason, bool required, CancellationToken cancellationToken)
    {
        if (_deliveryAudit is null)
        {
            return;
        }

        await _deliveryAudit.RecordAsync(new ConnectorSecretDelivery(call.TenantId, call.RunId, call.NodeId, "browser", "browser", scope, leaseId, delivered, reason, "secure-text"), required, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Resolves an upload's references to this run's artifacts and builds the command.</summary>
    /// <remarks>
    /// Steps:
    /// 1. Refuse when the host composes no resolver, or when any reference is not an artifact of this run (UPLOAD_NOT_FOUND, one answer for every case).
    /// 2. Build the command with the REQUIRED audit callback that runs before the files are set.
    /// </remarks>
    private async Task<(BrowserToolOutcome? Outcome, BrowserCommand? Command)> PrepareUploadAsync(BrowserToolCall call, BrowserAuditContext audit, UploadRequest upload, CancellationToken cancellationToken)
    {
        if (_uploads is null)
        {
            return (Refused(call, BrowserErrorCodes.UploadNotFound), null);
        }

        var files = await _uploads.ResolveAsync(call.TenantId, call.RunId, upload.FileRefs, cancellationToken).ConfigureAwait(false);
        if (files is null || files.Count == 0)
        {
            return (Refused(call, BrowserErrorCodes.UploadNotFound), null);
        }

        var total = files.Sum(f => (long)f.Content.Length);
        var command = new UploadFilesCommand(upload.Target, files, (host, ct) => _audit.FileUploadedAsync(audit, files.Count, total, host, ct), upload.TimeoutMs, upload.Wait);
        return (null, command);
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
            CopyEvidence(data, output);
        }
        else if (command is TakeScreenshotCommand screenshot && result.Binary is { } image)
        {
            var stored = await _evidence.StoreAsync(new BrowserEvidenceScope(call.TenantId, call.RunId, call.NodeId, call.ToolVersionId), screenshot.Jpeg ? BrowserArtifactKind.Jpeg : BrowserArtifactKind.Png, image, cancellationToken).ConfigureAwait(false);
            output = new JsonObject { ["format"] = screenshot.Jpeg ? "jpeg" : "png", ["bytes"] = image.Length };
            output["imageRef"] = stored.ArtifactId is { } id ? id.ToString("D") : null;
            if (stored.ArtifactId is null)
            {
                output["artifactUnavailable"] = stored.UnavailableCode ?? "ARTIFACT_WRITE_FAILED";
            }

            CopyEvidence(data, output);
        }
        else
        {
            output = data.DeepClone().AsObject();
        }

        output["untrusted"] = true;
        return new BrowserToolOutcome(output.ToJsonString(), null, null, false);
    }

    /// <summary>Copies the evidence ids and download outcomes (ids, sizes and fixed codes only) from an engine result into an output.</summary>
    private static void CopyEvidence(JsonObject? data, JsonObject output)
    {
        foreach (var name in new[] { "evidence", "downloads", "screenshotSkipped", "traceRef" })
        {
            if (data is not null && data[name] is { } value && !output.ContainsKey(name))
            {
                output[name] = value.DeepClone();
            }
        }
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

    /// <summary>Builds a failure (a browser action was attempted) and logs it by code and ids; the evidence ids of the failure go into the fixed message.</summary>
    private BrowserToolOutcome Failed(BrowserToolCall call, string code, JsonObject? data = null)
    {
        _logger.LogWarning("Browser operation {Operation} failed with {Code} for run {RunId}.", call.OperationKey, code, call.RunId);
        var outcome = BrowserToolOutcome.Fail(code);
        if (data?["evidence"] is JsonArray ids && ids.Count > 0)
        {
            outcome = outcome with { ErrorMessage = outcome.ErrorMessage + " Evidence: " + string.Join(", ", ids.Select(i => i?.GetValue<string>())) + "." };
        }

        return outcome;
    }
}
