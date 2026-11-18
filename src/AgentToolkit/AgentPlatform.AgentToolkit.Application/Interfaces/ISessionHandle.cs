// File: ISessionHandle.cs
// component-technical-specification.md §10 fixes IToolConnector.ConnectAsync's PARAMETER type as
// ISessionHandle, but only describes its produced-by side in prose (§6: "Return an ISessionHandle
// wrapping the live connection and the credential lease, so CloseAsync can revoke both
// together") - no member list for ISessionHandle itself appears anywhere in the spec text. Since
// build-agent-runtime (the chunk that will implement it for real) is a concurrent Tier 2 sibling
// rather than a finished dependency, this file fixes the minimal shape a connector actually
// needs to consume, inferred directly from that prose, so both sides can compile against it
// independently. This is a resolution within the given contract, not a redesign of it: nothing
// here contradicts §10's or §6's fixed method signatures, and if build-agent-runtime's own
// finished ISessionHandle needs additional members later, this interface only grows - it never
// needs to shrink or rename what's already here. Not escalated, per the same judgment call
// build-workflow-registry's and build-credential-broker's own ledger entries already recorded
// for equivalent in-contract gaps.
//
// CONFIRMED DIVERGENCE (found during this chunk's own build, while build-agent-runtime was a
// concurrent sibling in progress): AgentPlatform.AgentRuntime.Application.Interfaces.ISessionHandle
// (that chunk's own, independently-defined shape) does NOT match this file's shape. Runtime's
// version exposes Id (SessionId), RunId (its own RunId value object, not a bare Guid),
// TargetType (string, matching), CredentialExpiresAt (DateTimeOffset), IsOpen (bool, semantically
// equivalent to this file's IsActive), and one command-execution method,
// ExecuteCommandAsync(string command, CancellationToken): Task<string> — a raw, single-string
// command/response model. This file instead exposes GetConnection<TConnection>(): a generic,
// strongly-typed payload accessor (e.g. HttpConnectionInfo for this chunk's HTTP connector),
// chosen because a connector's "connection" is not always a single string command/response pair
// (an HTTP connector needs a base address + auth header; a future browser-automation connector
// would need a whole browser-context handle, not a string channel). Neither shape is wrong in
// isolation - each was a reasonable, independently-made design choice by a chunk that could not
// see the other's code yet, and component-technical-specification.md never fixed this interface's
// members in the first place (see this file's own header above). This is a genuine, disclosed
// integration gap for whichever chunk performs the real Runtime<->Toolkit wiring
// (build-agent-runner-executor, Tier 2.5) to reconcile - either by adapting Runtime's concrete
// session type to also implement this file's ISessionHandle (most likely: an adapter exposing
// GetConnection<HttpConnectionInfo>() by wrapping ExecuteCommandAsync/the session's own attached
// connection state), or by the two chunks converging on one shared definition before that
// integration point lands. Not silently worked around here, and not this chunk's scope to fix by
// editing build-agent-runtime's files directly (a concurrent sibling's own in-progress work).
// Flagged forward in this chunk's own ledger entry and already being propagated into
// build-agent-runner-executor's SKILL.md as a required reconciliation step for that Tier 2.5 chunk.

namespace AgentPlatform.AgentToolkit.Application.Interfaces;

/// <summary>
/// A live session Agent Runtime already opened on a target system for one run, handed to a
/// connector so it can ride that session rather than opening a parallel out-of-band connection
/// with its own credentials (see this component's "Do not" list).
/// </summary>
public interface ISessionHandle
{
    /// <summary>The run this session belongs to — used for correlation in logs and error messages, never for authorization decisions (those already happened when Runtime opened the session).</summary>
    Guid RunId { get; }

    /// <summary>The target type this session was opened against (e.g. "HttpApi", "mainframe-tn3270", "thick-client-rdp") — a connector should refuse to attach to a session whose TargetType it does not recognize.</summary>
    string TargetType { get; }

    /// <summary>
    /// Whether the session is still usable. A connector must check this before attempting to
    /// use the session and must fail closed (throw, never silently proceed) if it is <c>false</c>
    /// — the credential lease backing an inactive session may already be revoked or expired.
    /// </summary>
    bool IsActive { get; }

    /// <summary>
    /// Retrieves the connector-technology-specific connection payload Runtime attached to this
    /// session (e.g. an <c>HttpConnectionInfo</c> for an HTTP-based connector carrying a base
    /// address and an already-checked-out authorization header). Returns <c>null</c> if this
    /// session does not carry a payload of the requested shape.
    /// </summary>
    /// <typeparam name="TConnection">The connection payload type this connector expects.</typeparam>
    /// <returns>The payload, or <c>null</c> if absent — the caller decides whether that is fatal.</returns>
    TConnection? GetConnection<TConnection>() where TConnection : class;
}
