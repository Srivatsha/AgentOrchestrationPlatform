// File: ISessionProvider.cs
// Exact contract from component-technical-specification.md §6 - the interface Agent
// Runner/Executor (and, later, an Agent Toolkit connector reading the session this produces)
// depends on. Every concrete target type (TCP-style server, and eventually mainframe/thick
// client) is a new implementation of this same interface - Runtime's own dispatch code never
// grows a per-target branch (OCP, per §6's SOLID text).

namespace AgentPlatform.AgentRuntime.Application.Interfaces;

using AgentPlatform.AgentRuntime.Application.Models;
using AgentPlatform.AgentRuntime.Domain.Exceptions;

/// <summary>Opens and manages the lifecycle of one session on a target system.</summary>
public interface ISessionProvider
{
    /// <summary>The kind of target system this provider bootstraps sessions on (e.g. <c>"server-tcp"</c>).</summary>
    string TargetType { get; }

    /// <summary>
    /// Opens a new session: checks out a short-lived credential scoped to this specific run and
    /// target type, establishes the underlying connection, and starts session recording before
    /// returning if the target's policy requires it.
    /// </summary>
    /// <param name="request">The run, node, target type, scope, and connection details.</param>
    /// <param name="ct">Cancellation token covering credential checkout and connection establishment.</param>
    /// <returns>An open <see cref="ISessionHandle"/> ready for command execution.</returns>
    /// <exception cref="SessionCapacityExceededException">
    /// Thrown when the target system's concurrent-session limit is already reached; callers
    /// should queue and retry, never fail the run outright.
    /// </exception>
    /// <remarks>
    /// Steps:
    /// 1. Acquire a capacity slot from the per-target-system session-capacity governor; throw
    ///    SessionCapacityExceededException immediately (never block) if none is available.
    /// 2. Request a short-lived credential from ICredentialBrokerClient, scoped to this
    ///    specific RunId and TargetType.
    /// 3. Establish the underlying connection (protocol-specific).
    /// 4. Start session recording if the target's policy requires it - before returning, so no
    ///    command can ever be issued on the handle before recording has started.
    /// 5. Return an ISessionHandle wrapping the live connection and the credential lease, so
    ///    CloseAsync can revoke both together.
    /// </remarks>
    Task<ISessionHandle> OpenAsync(SessionRequest request, CancellationToken ct);

    /// <summary>
    /// Closes the session and revokes its credential lease, in that order. Always safe to call
    /// via <c>try/finally</c> even when the caller's own execution faulted, and idempotent -
    /// closing an already-closed handle is a no-op.
    /// </summary>
    /// <param name="handle">The session to close.</param>
    /// <remarks>
    /// Steps:
    /// 1. Close the underlying connection first.
    /// 2. Stop session recording, if it was started.
    /// 3. Revoke the credential lease via ICredentialBrokerClient - after the connection is
    ///    closed, never before (a live connection with a revoked credential underneath it is a
    ///    worse failure mode than a closed connection with a lease still technically active for
    ///    a few more milliseconds).
    /// 4. Release the capacity slot the matching OpenAsync call acquired.
    /// All four steps run even if an earlier one throws (see the concrete implementation's
    /// try/finally structure) - a failure revoking the credential must never leave the capacity
    /// slot permanently held, and vice versa.
    /// </remarks>
    Task CloseAsync(ISessionHandle handle);
}
