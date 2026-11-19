// File: IBrowserSessionAudit.cs
// The audit seam of the browser session lifecycle (BE-C56; part 2 writes the platform audit records through IAuditWriter). In this part the only implementation is the
// logging one: it records the same facts as a coalesced operational log line, with ids and counts only (never a URL, selector, text or handle beyond its first 8
// characters). The calls sit where the audit events belong: OPENED before the handle is returned (required: a failure closes the session and fails the step), CLOSED on
// every close with the fixed reason, and OUTBOUND REFUSED once per host. Part 2 plugs the IAuditWriter implementation in here without touching the callers.

namespace AgentPlatform.BrowserEngine.Application.Sessions;

/// <summary>What was recorded when a session opened.</summary>
/// <param name="TenantId">The tenant.</param>
/// <param name="ProjectId">The project (empty when the run has none).</param>
/// <param name="RunId">The run.</param>
/// <param name="NodeId">The node that opened the session.</param>
/// <param name="ConnectionId">The connection.</param>
/// <param name="RevisionId">The revision.</param>
/// <param name="HandlePrefix">The first 8 characters of the handle.</param>
/// <param name="Mode">The session mode.</param>
public sealed record BrowserSessionOpened(Guid TenantId, Guid ProjectId, Guid RunId, string NodeId, Guid ConnectionId, Guid RevisionId, string HandlePrefix, BrowserSessionMode Mode);

/// <summary>What was recorded when a session closed.</summary>
/// <param name="TenantId">The tenant.</param>
/// <param name="RunId">The run.</param>
/// <param name="ConnectionId">The connection.</param>
/// <param name="HandlePrefix">The first 8 characters of the handle.</param>
/// <param name="Reason">explicit, closeOnFinish, nodeEnd, runEnd, cancel, failure, idle, lifetime, resourceLimit or shutdown.</param>
/// <param name="DurationMs">How long the session lived.</param>
/// <param name="PageCount">Pages open at close.</param>
/// <param name="RefusedRequestCount">Outbound requests refused during the session.</param>
public sealed record BrowserSessionClosed(Guid TenantId, Guid RunId, Guid ConnectionId, string HandlePrefix, string Reason, long DurationMs, int PageCount, long RefusedRequestCount);

/// <summary>Records the session lifecycle.</summary>
public interface IBrowserSessionAudit
{
    /// <summary>Records an open. Part 2: required; a thrown failure closes the session and fails the step BROWSER_AUDIT_FAILED.</summary>
    /// <param name="record">The facts.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>A task that completes when the record is written.</returns>
    Task OpenedAsync(BrowserSessionOpened record, CancellationToken cancellationToken);

    /// <summary>Records a close. Best effort: never throws.</summary>
    /// <param name="record">The facts.</param>
    /// <returns>A task that completes when the record is written or given up on.</returns>
    Task ClosedAsync(BrowserSessionClosed record);
}
