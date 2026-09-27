// File: AgentSession.cs
// The one entity with real behavior in this Domain: the rich, technology-agnostic lifecycle and
// business rules of a bootstrapped session, independent of whatever concrete transport
// (TCP, and eventually TN3270/RDP/SSH) actually carries it. Kept separate from the
// Infrastructure-level session handle (e.g. TcpSessionHandle) so the one rule that matters most
// to this whole chunk - "a session can never outlive its credential lease" - is enforced in one
// place, tested without any real socket in the loop, and reused by every future ISessionProvider
// implementation rather than re-implemented per target type.

namespace AgentPlatform.AgentRuntime.Domain.Entities;

using AgentPlatform.AgentRuntime.Domain.Enums;
using AgentPlatform.AgentRuntime.Domain.Exceptions;
using AgentPlatform.AgentRuntime.Domain.ValueObjects;

/// <summary>
/// The technology-agnostic lifecycle of one bootstrapped session: which run it serves, which
/// credential lease it is bound to, and whether it is still usable right now.
/// </summary>
public sealed class AgentSession
{
    /// <summary>This session's own identifier.</summary>
    public SessionId Id { get; }

    /// <summary>The run this session was opened on behalf of.</summary>
    public RunId RunId { get; }

    /// <summary>The kind of target system this session connects to.</summary>
    public string TargetType { get; }

    /// <summary>The credential scope this session's lease was issued for.</summary>
    public CredentialScope Scope { get; }

    /// <summary>When the underlying credential lease will expire regardless of anything this component does.</summary>
    public DateTimeOffset CredentialExpiresAt { get; }

    /// <summary>The current lifecycle state.</summary>
    public SessionState State { get; private set; }

    /// <summary>When this session transitioned to <see cref="SessionState.Open"/>.</summary>
    public DateTimeOffset? OpenedAt { get; private set; }

    /// <summary>When this session transitioned to <see cref="SessionState.Closed"/> or <see cref="SessionState.Expired"/>.</summary>
    public DateTimeOffset? EndedAt { get; private set; }

    /// <summary>
    /// Creates a new session in the <see cref="SessionState.Opening"/> state, immediately after
    /// a credential lease has been issued for it but before the underlying connection exists.
    /// </summary>
    /// <param name="id">This session's own identifier.</param>
    /// <param name="runId">The run this session serves.</param>
    /// <param name="targetType">The kind of target system.</param>
    /// <param name="scope">The credential scope this session's lease covers.</param>
    /// <param name="credentialExpiresAt">When the backing credential lease expires.</param>
    public AgentSession(SessionId id, RunId runId, string targetType, CredentialScope scope, DateTimeOffset credentialExpiresAt)
    {
        Id = id;
        RunId = runId;
        TargetType = targetType;
        Scope = scope;
        CredentialExpiresAt = credentialExpiresAt;
        State = SessionState.Opening;
    }

    /// <summary>
    /// Transitions this session to <see cref="SessionState.Open"/> once the underlying
    /// connection is live and recording (if required) has started.
    /// </summary>
    /// <param name="openedAt">When the connection became usable.</param>
    /// <exception cref="InvalidOperationException">Thrown if this session is not currently <see cref="SessionState.Opening"/>.</exception>
    public void MarkOpen(DateTimeOffset openedAt)
    {
        if (State != SessionState.Opening)
        {
            throw new InvalidOperationException($"Session {Id} cannot transition to Open from state {State}.");
        }

        if (openedAt >= CredentialExpiresAt)
        {
            // Fail-closed: a lease that is already expired (or expiring at the exact instant of
            // open) the moment the connection comes up must never be handed to a caller as a
            // usable session - this is the "never outlive the lease" rule applied at the
            // earliest possible moment, not just at first use.
            throw new SessionExpiredException(Id.Value, $"credential lease already expires at {CredentialExpiresAt:O}, at or before open time {openedAt:O}.");
        }

        State = SessionState.Open;
        OpenedAt = openedAt;
    }

    /// <summary>
    /// Verifies this session is still usable as of <paramref name="asOf"/> - open, and not past
    /// its credential lease's expiry. This is the enforcement point every command execution
    /// path must call before doing any real work against the target.
    /// </summary>
    /// <param name="asOf">The instant to evaluate against (injected, not <see cref="DateTimeOffset.UtcNow"/>, so callers control the clock in tests).</param>
    /// <exception cref="SessionExpiredException">
    /// Thrown when the session is not <see cref="SessionState.Open"/>, or when
    /// <paramref name="asOf"/> is at or after <see cref="CredentialExpiresAt"/> - the latter is
    /// the enforced (not just documented) form of "a session can never outlive its credential
    /// lease."
    /// </exception>
    /// <remarks>
    /// Steps:
    /// 1. If the session was never opened or has already ended, reject immediately.
    /// 2. If the credential lease's TTL has been reached, transition to Expired (if not already)
    ///    and reject - this both enforces the rule for THIS call and leaves the session
    ///    observably Expired for any subsequent caller, without waiting for a background sweep.
    /// 3. Otherwise the session is usable.
    /// </remarks>
    public void EnsureUsable(DateTimeOffset asOf)
    {
        if (State is SessionState.Closed or SessionState.Expired)
        {
            throw new SessionExpiredException(Id.Value, $"session is already {State}.");
        }

        if (State != SessionState.Open)
        {
            throw new SessionExpiredException(Id.Value, $"session has not finished opening (state {State}).");
        }

        if (asOf >= CredentialExpiresAt)
        {
            State = SessionState.Expired;
            EndedAt = asOf;
            throw new SessionExpiredException(Id.Value, $"credential lease expired at {CredentialExpiresAt:O}, checked at {asOf:O}.");
        }
    }

    /// <summary>
    /// Non-throwing check of whether this session is, right now, open and within its credential
    /// lease's lifetime. Used for read-only status reporting (e.g. <c>ISessionHandle.IsOpen</c>)
    /// where a caller wants a boolean rather than a caught exception - <see cref="EnsureUsable"/>
    /// remains the single source of truth both methods are built on.
    /// </summary>
    /// <param name="asOf">The instant to evaluate against.</param>
    /// <returns><see langword="true"/> if the session is Open and has not yet reached its credential lease's expiry.</returns>
    public bool IsUsable(DateTimeOffset asOf) => State == SessionState.Open && asOf < CredentialExpiresAt;

    /// <summary>
    /// Transitions this session to <see cref="SessionState.Closed"/> - the deterministic,
    /// caller-initiated close path (as opposed to <see cref="MarkExpired"/>).
    /// </summary>
    /// <param name="closedAt">When the close happened.</param>
    /// <remarks>
    /// Idempotent by design: closing an already-closed or already-expired session is a no-op,
    /// since <c>CloseAsync</c> is always run via try/finally and may legitimately be invoked
    /// more than once (e.g. once by the normal path, once by a compensation handler).
    /// </remarks>
    public void MarkClosed(DateTimeOffset closedAt)
    {
        if (State is SessionState.Closed or SessionState.Expired)
        {
            return;
        }

        State = SessionState.Closed;
        EndedAt = closedAt;
    }

    /// <summary>
    /// Transitions this session to <see cref="SessionState.Expired"/> - the enforcement path
    /// taken when the credential lease's TTL is reached before <c>CloseAsync</c> was ever called
    /// (e.g. a background timer forcing the underlying connection closed).
    /// </summary>
    /// <param name="expiredAt">When the expiry was observed/enforced.</param>
    public void MarkExpired(DateTimeOffset expiredAt)
    {
        if (State is SessionState.Closed or SessionState.Expired)
        {
            return;
        }

        State = SessionState.Expired;
        EndedAt = expiredAt;
    }
}
