// File: TcpSessionHandle.cs
// The concrete ISessionHandle for the "server-tcp" target type: wraps a real, live TcpClient
// connection plus the AgentSession domain entity that owns the actual lifecycle/expiry rules.
// This class deliberately does NOT re-implement "is this session still usable" logic itself -
// every command execution delegates to AgentSession.EnsureUsable, so the one rule that matters
// most ("a session can never outlive its credential lease") has exactly one implementation,
// shared by every future target-specific handle, not duplicated per transport.
//
// TECHNICAL ENFORCEMENT of the lease boundary (not just a documented rule): a background timer
// is armed at construction time to fire at CredentialExpiresAt and force-close the underlying
// socket if CloseAsync has not already done so - proven by SessionExpiryEnforcementTests. This
// is a LOCAL, same-process safety net; it is NOT what the chaos test relies on (a killed process
// takes this timer down with it) - the chaos test's own backstop is, correctly, the Credential
// Broker's own backend TTL, which lives in a separate process entirely.

namespace AgentPlatform.AgentRuntime.Infrastructure.SessionManagement;

using System.Net.Sockets;
using System.Text;

using AgentPlatform.AgentRuntime.Application.Interfaces;
using AgentPlatform.AgentRuntime.Application.Models;
using AgentPlatform.AgentRuntime.Domain.Entities;
using AgentPlatform.AgentRuntime.Domain.ValueObjects;

using Microsoft.Extensions.Logging;

/// <summary>Real <see cref="ISessionHandle"/> for a plain TCP connection to a "server-tcp" target.</summary>
public sealed class TcpSessionHandle : ISessionHandle, IAsyncDisposable
{
    private readonly AgentSession _session;
    private readonly TcpClient _tcpClient;
    private readonly NetworkStream _stream;
    private readonly ISessionRecorder _recorder;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger _logger;
    private readonly SemaphoreSlim _ioLock = new(1, 1);
    private readonly Timer _expiryTimer;
    private int _closed; // 0 = open, 1 = closed/expired - guarded via Interlocked, never a plain bool check-then-set (see CloseConnection/OnExpiryTimerFired)

    /// <summary>The credential lease this handle's connection is bound to - needed by the owning provider's CloseAsync to revoke it.</summary>
    internal CredentialLease Lease { get; }

    /// <summary>
    /// The capacity-governor release token acquired by <c>TcpLoopbackSessionProvider.OpenAsync</c>
    /// for this session - held here (rather than by the provider, which does not otherwise track
    /// open sessions) so <c>CloseAsync</c> can release exactly the slot this session acquired,
    /// exactly once, regardless of how many sessions of this target type are open concurrently.
    /// </summary>
    internal IDisposable CapacitySlot { get; }

    /// <inheritdoc/>
    public SessionId Id => _session.Id;

    /// <inheritdoc/>
    public RunId RunId => _session.RunId;

    /// <inheritdoc/>
    public string TargetType => _session.TargetType;

    /// <inheritdoc/>
    public DateTimeOffset CredentialExpiresAt => _session.CredentialExpiresAt;

    /// <inheritdoc/>
    public bool IsOpen => Volatile.Read(ref _closed) == 0 && _session.IsUsable(_timeProvider.GetUtcNow());

    /// <summary>
    /// Creates a handle over an already-open <see cref="TcpClient"/> and an already-opened
    /// <see cref="AgentSession"/> (i.e. <see cref="AgentSession.MarkOpen"/> has already been
    /// called by the provider before constructing this handle).
    /// </summary>
    /// <param name="session">The domain session this handle fronts - must already be Open.</param>
    /// <param name="tcpClient">The live, connected TCP client.</param>
    /// <param name="lease">The credential lease this session's connection is bound to.</param>
    /// <param name="recorder">Where executed commands are recorded.</param>
    /// <param name="capacitySlot">The capacity-governor release token this session's OpenAsync call acquired.</param>
    /// <param name="timeProvider">The clock used for expiry checks and the enforcement timer.</param>
    /// <param name="logger">Logs the expiry-enforcement force-close path.</param>
    public TcpSessionHandle(AgentSession session, TcpClient tcpClient, CredentialLease lease, ISessionRecorder recorder, IDisposable capacitySlot, TimeProvider timeProvider, ILogger logger)
    {
        _session = session;
        _tcpClient = tcpClient;
        _stream = tcpClient.GetStream();
        Lease = lease;
        _recorder = recorder;
        CapacitySlot = capacitySlot;
        _timeProvider = timeProvider;
        _logger = logger;

        var delay = lease.ExpiresAt - timeProvider.GetUtcNow();
        // Clamp to zero rather than a negative TimeSpan - Timer throws on a negative due time,
        // and a lease that is somehow already at/after expiry the instant the handle is built
        // should fire the enforcement path immediately, not be silently skipped.
        if (delay < TimeSpan.Zero)
        {
            delay = TimeSpan.Zero;
        }

        _expiryTimer = new Timer(OnExpiryTimerFired, state: null, dueTime: delay, period: Timeout.InfiniteTimeSpan);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Ensure the session is still usable (open, and within its credential lease's lifetime) -
    ///    throws SessionExpiredException otherwise, enforced on every single call, not just once.
    /// 2. Send the command over the live TCP stream, terminated by a newline.
    /// 3. Read one line of response back.
    /// 4. Record the command and its output via ISessionRecorder - always AFTER the recording
    ///    was already started by OpenAsync, never before (structurally impossible for this to
    ///    happen before OpenAsync returns, since no ISessionHandle exists until it does).
    /// </remarks>
    public async Task<string> ExecuteCommandAsync(string command, CancellationToken ct)
    {
        _session.EnsureUsable(_timeProvider.GetUtcNow());

        await _ioLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var requestBytes = Encoding.UTF8.GetBytes(command + "\n");
            await _stream.WriteAsync(requestBytes, ct).ConfigureAwait(false);

            var response = await ReadLineAsync(ct).ConfigureAwait(false);
            await _recorder.RecordCommandAsync(_session.Id, command, response, _timeProvider.GetUtcNow(), ct).ConfigureAwait(false);
            return response;
        }
        finally
        {
            _ioLock.Release();
        }
    }

    /// <summary>
    /// Reads one newline-terminated line from the underlying stream - a minimal framing
    /// sufficient for this environment's real loopback test target; a real protocol-specific
    /// target type (mainframe TN3270, RDP) would replace this with its own framing entirely,
    /// which is exactly the point of ISessionProvider being per-target-type (OCP).
    /// </summary>
    /// <param name="ct">Cancellation token for the read.</param>
    /// <returns>The line read, without its trailing newline.</returns>
    private async Task<string> ReadLineAsync(CancellationToken ct)
    {
        var buffer = new List<byte>();
        var singleByte = new byte[1];
        while (true)
        {
            var read = await _stream.ReadAsync(singleByte, ct).ConfigureAwait(false);
            if (read == 0)
            {
                break; // connection closed by the remote side
            }

            if (singleByte[0] == (byte)'\n')
            {
                break;
            }

            buffer.Add(singleByte[0]);
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    /// <summary>
    /// Deterministically closes the underlying connection - called by
    /// <c>TcpLoopbackSessionProvider.CloseAsync</c>, never anywhere else.
    /// </summary>
    /// <param name="closedAt">When the close happened.</param>
    internal void CloseConnection(DateTimeOffset closedAt)
    {
        if (Interlocked.CompareExchange(ref _closed, 1, 0) != 0)
        {
            return;
        }

        _expiryTimer.Dispose();
        _session.MarkClosed(closedAt);
        _stream.Dispose();
        _tcpClient.Dispose();
        CapacitySlot.Dispose();
    }

    /// <summary>
    /// The lease-expiry enforcement callback - fires exactly once, at <see cref="CredentialExpiresAt"/>,
    /// if <see cref="CloseConnection"/> has not already run by then. Proves "a session can never
    /// outlive its credential lease" is enforced technically within this process, not merely documented.
    /// </summary>
    /// <param name="state">Unused (required by the <see cref="Timer"/> callback signature).</param>
    private void OnExpiryTimerFired(object? state)
    {
        if (Interlocked.CompareExchange(ref _closed, 1, 0) != 0)
        {
            return;
        }

        var now = _timeProvider.GetUtcNow();
        _logger.LogWarning("Session {SessionId} force-closed: credential lease expired at {ExpiresAt} without CloseAsync having been called.", _session.Id, CredentialExpiresAt);
        _session.MarkExpired(now);
        _stream.Dispose();
        _tcpClient.Dispose();
        CapacitySlot.Dispose();
    }

    /// <summary>Disposes the expiry timer and underlying connection if still open - a safety net, not the primary close path (see <see cref="CloseConnection"/>).</summary>
    public ValueTask DisposeAsync()
    {
        CloseConnection(_timeProvider.GetUtcNow());
        _ioLock.Dispose();
        return ValueTask.CompletedTask;
    }
}
