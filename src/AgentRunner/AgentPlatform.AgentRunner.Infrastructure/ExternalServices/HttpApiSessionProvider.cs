// File: HttpApiSessionProvider.cs
// A new AgentPlatform.AgentRuntime.Application.Interfaces.ISessionProvider implementation for the
// "HttpApi" target type - added here, in THIS chunk's own Infrastructure, rather than inside
// build-agent-runtime, per the pre-start review's explicit direction: "Do not edit any file under
// AgentPlatform.AgentToolkit.*or AgentPlatform.AgentRuntime.* - both chunks are already approved
// and committed." Runtime's own §6 SOLID text designs ISessionProvider precisely for this: "every
// concrete target type... is a new implementation of this same interface - Runtime's own dispatch
// code never grows a per-target branch (OCP)." Runtime today ships exactly one implementation,
// TcpLoopbackSessionProvider for "server-tcp" - this is the second, additive one, composed from
// Runtime's own real ICredentialBrokerClient/ISessionCapacityGovernor/ISessionRecorder ports
// (all real, already-Approved) exactly the way TcpLoopbackSessionProvider itself does.
//
// UPDATE (build-connector-credentials part 2): the lease the Broker issues now also carries the credential value (a redacted LeasedSecret). The session handle
// exposes it (ICredentialSessionHandle) to the DEFINITION path (DefinitionToolRuntime), which applies it per the manifest's auth placement for the one call and
// closes the session (revoking the lease) in a finally. This provider itself still never puts a value into HttpConnectionInfo, so the legacy request path
// (no manifest, no placement) stays unauthenticated; it leases only for the audited checkout. The note below describes that legacy path.
//
// HONEST SCOPE NOTE (mirroring TcpLoopbackSessionProvider's own header): Agent Runtime's real
// CredentialLease (Application/Models/CredentialLease.cs) carries lease METADATA only - LeaseId,
// IssuedAt, ExpiresAt, Scope - never a secret VALUE. That is Runtime's own,
// already-Approved design (see HttpCredentialBrokerClient.cs's wire shapes), not something this
// chunk can or should change. Consequently, HttpConnectionInfo.AuthorizationHeaderValue is left
// null here (a documented-valid case per HttpConnectionInfo's own header: "null if this target
// requires no authorization header") rather than fabricating a bearer token this environment's
// Credential Broker never returns. What this DOES prove for real, end to end, exactly like
// TcpLoopbackSessionProvider proves for "server-tcp": checkout credential -> open session ->
// capacity governor -> close session -> revoke credential, against a real HTTP target the
// HttpApiConnector can actually call.
namespace AgentPlatform.AgentRunner.Infrastructure.ExternalServices;

using AgentPlatform.AgentRuntime.Application.Interfaces;
using AgentPlatform.AgentRuntime.Application.Models;
using AgentPlatform.AgentRuntime.Domain.Entities;
using AgentPlatform.AgentRuntime.Domain.ValueObjects;
using AgentPlatform.AgentToolkit.Application.Dtos;

using Microsoft.Extensions.Logging;

/// <summary>Real <see cref="ISessionProvider"/> for the <c>"HttpApi"</c> target type - see this file's header for its honest scope.</summary>
public sealed class HttpApiSessionProvider : ISessionProvider
{
    /// <summary>The target type this provider bootstraps sessions for - matches <see cref="AgentPlatform.AgentToolkit.Infrastructure.ExternalServices.HttpApiConnector.TypeKey"/>.</summary>
    public const string TargetTypeName = "HttpApi";

    private readonly ICredentialBrokerClient _credentialBrokerClient;
    private readonly ISessionCapacityGovernor _capacityGovernor;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<HttpApiSessionProvider> _logger;

    /// <inheritdoc/>
    public string TargetType => TargetTypeName;

    /// <summary>Creates the provider from Agent Runtime's own real, already-Approved collaborators.</summary>
    /// <param name="credentialBrokerClient">The real HTTP client onto the Credential Broker service.</param>
    /// <param name="capacityGovernor">The real, semaphore-backed per-target-type capacity governor.</param>
    /// <param name="timeProvider">The clock used for every timestamp this provider records.</param>
    /// <param name="logger">Logs open/close lifecycle events.</param>
    public HttpApiSessionProvider(ICredentialBrokerClient credentialBrokerClient, ISessionCapacityGovernor capacityGovernor, TimeProvider timeProvider, ILogger<HttpApiSessionProvider> logger)
    {
        _credentialBrokerClient = credentialBrokerClient;
        _capacityGovernor = capacityGovernor;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps (mirrors TcpLoopbackSessionProvider.OpenAsync's own structure exactly):
    /// 1. Acquire a capacity slot for "HttpApi" - throws SessionCapacityExceededException
    ///    immediately if none is free, never blocking.
    /// 2. Request a credential lease from the real Credential Broker, scoped to this RunId and
    ///    "HttpApi"/request.ScopeName - this is the real, audited (security.CredentialAuditLog)
    ///    checkout this session's connector call is authorized under.
    /// 3. Build the HttpConnectionInfo payload from request.Properties["BaseAddress"] (optional -
    ///    a node may always supply an absolute URL instead) - see this file's header for why
    ///    AuthorizationHeaderValue is null.
    /// 4. Construct the AgentSession domain entity and mark it Open - enforces "never outlive the
    ///    lease" the same way every other target type's session does.
    /// 5. This target type's policy never requires recording (no interactive terminal session
    ///    exists to record - a discrete HTTP call is already fully captured by the Toolkit
    ///    connector's own structured ToolInvocationResult/logging), so RecordingRequired is not
    ///    honored here even if requested - matching §6's own "if the target's policy requires it" qualifier.
    /// 6. Wrap everything in an HttpApiSessionHandle and return it.
    /// </remarks>
    public async Task<ISessionHandle> OpenAsync(SessionRequest request, CancellationToken ct)
    {
        var capacitySlot = _capacityGovernor.Acquire(TargetTypeName);
        CredentialLease? issuedLease = null;
        try
        {
            var lease = await _credentialBrokerClient.RequestAsync(
                new CredentialLeaseRequest(request.RunId, new CredentialScope(TargetTypeName, request.ScopeName), request.RequestedCredentialTtl, request.ConnectionId, request.OperationKey),
                ct).ConfigureAwait(false);
            issuedLease = lease;

            Uri? baseAddress = null;
            if (request.Properties.TryGetValue("BaseAddress", out var baseAddressText) && !string.IsNullOrWhiteSpace(baseAddressText))
            {
                baseAddress = new Uri(baseAddressText, UriKind.Absolute);
            }

            var connectionInfo = new HttpConnectionInfo(BaseAddress: baseAddress, AuthorizationHeaderValue: null);

            var sessionId = SessionId.NewSessionId();
            var openedAt = _timeProvider.GetUtcNow();
            var session = new AgentSession(sessionId, request.RunId, TargetTypeName, lease.Scope, lease.ExpiresAt);
            session.MarkOpen(openedAt);

            _logger.LogInformation(
                "Opened HttpApi session {SessionId} for run {RunId} (base address host {BaseAddressHost}), credential expires {ExpiresAt}.",
                sessionId, request.RunId, baseAddress?.Host ?? "(none - node supplies absolute URLs)", lease.ExpiresAt);

            return new HttpApiSessionHandle(session, connectionInfo, lease, capacitySlot, _timeProvider);
        }
        catch
        {
            if (issuedLease is not null)
            {
                await _credentialBrokerClient.RevokeAsync(issuedLease, CancellationToken.None).ConfigureAwait(false);
            }

            capacitySlot.Dispose();
            throw;
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Mark the session closed (releases its capacity slot).
    /// 2. Revoke the credential lease via the real Credential Broker - after the session is marked
    ///    closed, matching every other target type's ordering.
    /// </remarks>
    public async Task CloseAsync(ISessionHandle handle)
    {
        if (handle is not HttpApiSessionHandle httpHandle)
        {
            throw new ArgumentException($"HttpApiSessionProvider can only close handles it created ({nameof(HttpApiSessionHandle)}).", nameof(handle));
        }

        var closedAt = _timeProvider.GetUtcNow();
        try
        {
            httpHandle.MarkClosed(closedAt);
        }
        finally
        {
            await _credentialBrokerClient.RevokeAsync(httpHandle.Lease, CancellationToken.None).ConfigureAwait(false);
        }
    }
}
