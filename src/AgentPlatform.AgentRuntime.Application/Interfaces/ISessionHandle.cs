// File: ISessionHandle.cs
// The live handle an ISessionProvider hands back from OpenAsync, per
// component-technical-specification.md §6: "wrapping the live connection and the credential
// lease, so CloseAsync can revoke both together." The spec's Core contracts block does not
// enumerate ISessionHandle's own members (only ISessionProvider's), so this shape is this
// chunk's own, minimal port: enough for (a) Agent Runner/Executor and a future Toolkit
// connector to identify and use the session, and (b) this chunk's own tests to prove the two
// ordering guarantees the Definition of Done requires (recording-before-command,
// session-can-never-outlive-its-lease) without needing a real target-specific protocol in the
// loop.

namespace AgentPlatform.AgentRuntime.Application.Interfaces;

using AgentPlatform.AgentRuntime.Domain.ValueObjects;

/// <summary>
/// A live, open session on a target system. Obtained from <see cref="ISessionProvider.OpenAsync"/>,
/// closed via <see cref="ISessionProvider.CloseAsync"/> - never disposed or torn down any other way.
/// </summary>
public interface ISessionHandle
{
    /// <summary>This session's own identifier.</summary>
    SessionId Id { get; }

    /// <summary>The run this session serves.</summary>
    RunId RunId { get; }

    /// <summary>The kind of target system this session connects to.</summary>
    string TargetType { get; }

    /// <summary>When the underlying credential lease will expire, regardless of anything this component does.</summary>
    DateTimeOffset CredentialExpiresAt { get; }

    /// <summary>Whether this session is currently open and usable (not yet closed, not expired).</summary>
    bool IsOpen { get; }

    /// <summary>
    /// Issues one command against the connected target and returns its raw output. This is the
    /// method a future Toolkit connector calls to do real work over the session this component
    /// established - see this file's header for why the full connector protocol itself is out
    /// of this chunk's scope.
    /// </summary>
    /// <param name="command">The raw command/payload to send over the underlying connection.</param>
    /// <param name="ct">Cancellation token for the send/receive round trip.</param>
    /// <returns>The target's raw response.</returns>
    /// <exception cref="Domain.Exceptions.SessionExpiredException">
    /// Thrown if the session is not open, or if its credential lease has already expired -
    /// enforced on every call, not just checked once at open time.
    /// </exception>
    Task<string> ExecuteCommandAsync(string command, CancellationToken ct);
}
