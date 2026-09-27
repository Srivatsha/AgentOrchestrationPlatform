// File: TcpLoopbackSessionProvider.cs
// SCOPE NOTE (per this chunk's dispatch brief): no real mainframe/thick-client/remote-server
// target exists in this development environment. This is a REAL, functionally complete
// ISessionProvider for a plain TCP server-style target ("server-tcp") - it opens an actual
// System.Net.Sockets.TcpClient connection to a real listener (a genuine TcpListener the test
// project stands up), not a fake or an assumption. It is deliberately NOT presented as
// mainframe (TN3270) or thick-client (RDP) support, which this environment has no way to
// exercise for real - see this chunk's own SKILL.md and the ledger entry for the honest scope
// this component actually proves: checkout credential -> open real session -> capacity governor
// -> close real session -> revoke credential, end to end, against a real target it can actually
// connect to and disconnect from.
//
// TargetType constant is "server-tcp" - the OCP seam a future mainframe/RDP ISessionProvider
// would plug into as its own, separate implementation, per component-technical-specification.md
// §6's SOLID text, without touching this class or Runtime's own dispatch code.

namespace AgentPlatform.AgentRuntime.Infrastructure.ExternalServices;

using System.Net.Sockets;

using AgentPlatform.AgentRuntime.Application.Interfaces;
using AgentPlatform.AgentRuntime.Application.Models;
using AgentPlatform.AgentRuntime.Domain.Entities;
using AgentPlatform.AgentRuntime.Domain.ValueObjects;
using AgentPlatform.AgentRuntime.Infrastructure.SessionManagement;

using Microsoft.Extensions.Logging;

/// <summary>
/// Real <see cref="ISessionProvider"/> implementation for a plain TCP "server-tcp" target -
/// see this file's header for the honest scope this stands in for.
/// </summary>
public sealed class TcpLoopbackSessionProvider : ISessionProvider
{
    /// <summary>The target type this provider bootstraps sessions for.</summary>
    public const string TargetTypeName = "server-tcp";

    private readonly ICredentialBrokerClient _credentialBrokerClient;
    private readonly ISessionCapacityGovernor _capacityGovernor;
    private readonly ISessionRecorder _recorder;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<TcpLoopbackSessionProvider> _logger;

    /// <inheritdoc/>
    public string TargetType => TargetTypeName;

    /// <summary>Creates the provider from its collaborators - all four are ports, never a concrete Vault/backend type (DIP).</summary>
    /// <param name="credentialBrokerClient">The real HTTP client onto the Credential Broker service.</param>
    /// <param name="capacityGovernor">The real, semaphore-backed per-target-type capacity governor.</param>
    /// <param name="recorder">The real session recorder (local file + security.SessionRecordingIndex).</param>
    /// <param name="timeProvider">The clock used for every timestamp this provider records - injected so tests control it.</param>
    /// <param name="logger">Logs open/close lifecycle events.</param>
    public TcpLoopbackSessionProvider(
        ICredentialBrokerClient credentialBrokerClient,
        ISessionCapacityGovernor capacityGovernor,
        ISessionRecorder recorder,
        TimeProvider timeProvider,
        ILogger<TcpLoopbackSessionProvider> logger)
    {
        _credentialBrokerClient = credentialBrokerClient;
        _capacityGovernor = capacityGovernor;
        _recorder = recorder;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps (identical to the interface's own Steps text, restated here because this is where
    /// each one is actually enforced):
    /// 1. Acquire a capacity slot for "server-tcp" from the governor - throws
    ///    SessionCapacityExceededException immediately, before any network call, if none is free.
    /// 2. Request a credential from the real Credential Broker, scoped to this RunId and
    ///    "server-tcp"/request.ScopeName. On any failure past this point, release the capacity
    ///    slot before rethrowing - a failed open must not permanently consume capacity.
    /// 3. Open a real TcpClient connection to the Host/Port named in request.Properties.
    /// 4. Construct the AgentSession domain entity and mark it Open - this is where "a session
    ///    can never outlive its credential lease" is checked for the first time (MarkOpen throws
    ///    if the lease is already at/past expiry).
    /// 5. Start recording (if request.RecordingRequired) BEFORE constructing the handle the
    ///    caller will use to issue commands - the handle literally cannot exist, and therefore no
    ///    command can be issued, until this line has completed.
    /// 6. Wrap everything in a TcpSessionHandle and return it.
    /// </remarks>
    public async Task<ISessionHandle> OpenAsync(SessionRequest request, CancellationToken ct)
    {
        var capacitySlot = _capacityGovernor.Acquire(TargetTypeName);
        CredentialLease? issuedLease = null;
        try
        {
            var lease = await _credentialBrokerClient.RequestAsync(
                new CredentialLeaseRequest(request.RunId, new CredentialScope(TargetTypeName, request.ScopeName), request.RequestedCredentialTtl),
                ct).ConfigureAwait(false);
            issuedLease = lease; // tracked from here so a later failure in this method can still revoke it - least privilege: never hold an issued credential we ended up not using.

            var host = request.Properties.TryGetValue("Host", out var h) ? h : "127.0.0.1";
            if (!request.Properties.TryGetValue("Port", out var portText) || !int.TryParse(portText, out var port))
            {
                throw new ArgumentException("SessionRequest.Properties must contain a numeric 'Port' for the 'server-tcp' target type.", nameof(request));
            }

            var tcpClient = new TcpClient();
            await tcpClient.ConnectAsync(host, port, ct).ConfigureAwait(false);

            var sessionId = SessionId.NewSessionId();
            var openedAt = _timeProvider.GetUtcNow();
            var session = new AgentSession(sessionId, request.RunId, TargetTypeName, lease.Scope, lease.ExpiresAt);
            session.MarkOpen(openedAt);

            if (request.RecordingRequired)
            {
                await _recorder.StartAsync(sessionId, request.RunId, request.NodeId, TargetTypeName, openedAt, ct).ConfigureAwait(false);
            }

            _logger.LogInformation("Opened server-tcp session {SessionId} for run {RunId} to {Host}:{Port}, credential expires {ExpiresAt}.", sessionId, request.RunId, host, port, lease.ExpiresAt);

            // Ownership of capacitySlot (and the lease) transfers to the handle from here on -
            // CloseConnection/CloseAsync (or the expiry-enforcement timer) is what releases/revokes
            // them, exactly once. The catch block below only runs for failures BEFORE this point,
            // where the handle was never constructed and this method must clean up both itself.
            return new TcpSessionHandle(session, tcpClient, lease, _recorder, capacitySlot, _timeProvider, _logger);
        }
        catch
        {
            if (issuedLease is not null)
            {
                // A credential was checked out but this session never became usable (e.g. the
                // TCP connect itself failed, or the lease was already expired by MarkOpen's own
                // check) - revoke it immediately rather than leaving it to expire on its own TTL,
                // per least-privilege. Best-effort: the Broker's own TTL remains the backstop if
                // this call itself fails too (e.g. the Broker is unreachable).
                await _credentialBrokerClient.RevokeAsync(issuedLease, CancellationToken.None).ConfigureAwait(false);
            }

            capacitySlot.Dispose();
            throw;
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps (identical to the interface's own Steps text, restated here because this is where
    /// each one is actually enforced):
    /// 1. Close the underlying TCP connection first - this also releases the capacity slot this
    ///    session's OpenAsync call acquired (see TcpSessionHandle.CloseConnection) and, being
    ///    idempotent, is safe even if the expiry-enforcement timer already fired first.
    /// 2. Stop session recording, if it was started - idempotent, safe even if it was never started.
    /// 3. Revoke the credential lease via the real Credential Broker - after the connection is closed.
    /// Each step is wrapped so a failure in one cannot skip the next - a failed revoke, in
    /// particular, must never prevent recording from being stopped.
    /// </remarks>
    public async Task CloseAsync(ISessionHandle handle)
    {
        if (handle is not TcpSessionHandle tcpHandle)
        {
            throw new ArgumentException($"TcpLoopbackSessionProvider can only close handles it created ({nameof(TcpSessionHandle)}).", nameof(handle));
        }

        var closedAt = _timeProvider.GetUtcNow();
        try
        {
            tcpHandle.CloseConnection(closedAt);
        }
        finally
        {
            try
            {
                await _recorder.StopAsync(tcpHandle.Id, closedAt, CancellationToken.None).ConfigureAwait(false);
            }
            finally
            {
                await _credentialBrokerClient.RevokeAsync(tcpHandle.Lease, CancellationToken.None).ConfigureAwait(false);
            }
        }
    }
}
