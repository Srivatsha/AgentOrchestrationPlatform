// File: IBrowserSessionAudit.cs
// The audit seam of the Browser engine (BE-C21, BE-C43, BE-C36, BE-C56; threat model section 10). The engine calls it at the points where the audit events belong; the Runner's
// implementation writes them through IAuditWriter (src/Audit): OPENED before the handle is returned (REQUIRED: a failure closes the session and fails the step), CLOSED on every
// close with the fixed reason (best effort), SECURE TEXT ASSET RESOLVED and LEASE GRANTED (REQUIRED, build-destination-simplification deliverable 4: the Credential asset and the
// Broker lease bound to the browser connection), SECURE TEXT USED before the first character is typed (REQUIRED: a failure means nothing is typed), SECURE TEXT REFUSED on every
// refusal (best effort), FILE UPLOADED before the files are set (REQUIRED: data leaves the platform), DOWNLOAD STORED after the store (best effort) and OUTBOUND REFUSED once per
// session and host (coalesced, best effort). No record carries a value, a URL path or query, a selector, a lease id, a vault path or a key id; the handle only by its first
// 8 characters. The logging implementation in this project keeps the same facts as operational log lines for hosts that compose no audit writer.

using AgentPlatform.BrowserEngine.Application.Commands;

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
/// <param name="Capability">build-capabilities-17b: the capability key when a capability action opened the session, else null.</param>
public sealed record BrowserSessionOpened(Guid TenantId, Guid ProjectId, Guid RunId, string NodeId, Guid ConnectionId, Guid RevisionId, string HandlePrefix, BrowserSessionMode Mode, string? Capability = null);

/// <summary>What was recorded when a session closed.</summary>
/// <param name="TenantId">The tenant.</param>
/// <param name="ProjectId">The project from the session's binding (empty when the run has none).</param>
/// <param name="RunId">The run.</param>
/// <param name="ConnectionId">The connection.</param>
/// <param name="HandlePrefix">The first 8 characters of the handle.</param>
/// <param name="Reason">explicit, closeOnFinish, nodeEnd, runEnd, cancel, failure, idle, lifetime, resourceLimit, connectionChanged or shutdown.</param>
/// <param name="DurationMs">How long the session lived.</param>
/// <param name="PageCount">Pages open at close.</param>
/// <param name="RefusedRequestCount">Outbound requests refused during the session.</param>
public sealed record BrowserSessionClosed(Guid TenantId, Guid ProjectId, Guid RunId, Guid ConnectionId, string HandlePrefix, string Reason, long DurationMs, int PageCount, long RefusedRequestCount);

/// <summary>Who and where an engine audit event belongs to (typed audit columns).</summary>
/// <param name="TenantId">The run's tenant.</param>
/// <param name="ProjectId">The run's project (empty when none).</param>
/// <param name="RunId">The run.</param>
/// <param name="NodeId">The node.</param>
/// <param name="ConnectionId">The pinned connection.</param>
/// <param name="RevisionId">The active revision.</param>
/// <param name="Capability">build-capabilities-17b: the capability key when the call is a capability action, else null; the audit writer adds it as the "capability" attribute.</param>
public sealed record BrowserAuditContext(Guid TenantId, Guid ProjectId, Guid RunId, string NodeId, Guid ConnectionId, Guid RevisionId, string? Capability = null);

/// <summary>An outbound refusal, once per session and host.</summary>
/// <param name="Context">The audit context (node is the opening node).</param>
/// <param name="HandlePrefix">The first 8 characters of the handle.</param>
/// <param name="Host">The refused host (host only).</param>
/// <param name="ReasonCode">The refusal reason.</param>
public sealed record BrowserOutboundRefusal(BrowserAuditContext Context, string HandlePrefix, string Host, string ReasonCode);

/// <summary>Records the Browser engine's audit events.</summary>
public interface IBrowserSessionAudit
{
    /// <summary>Records an open. REQUIRED: a thrown failure closes the session and fails the step BROWSER_AUDIT_FAILED.</summary>
    /// <param name="record">The facts.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>A task that completes when the record is written.</returns>
    Task OpenedAsync(BrowserSessionOpened record, CancellationToken cancellationToken);

    /// <summary>Records a close. Best effort: never throws.</summary>
    /// <param name="record">The facts.</param>
    /// <returns>A task that completes when the record is written or given up on.</returns>
    Task ClosedAsync(BrowserSessionClosed record);

    /// <summary>Records that the step's Credential asset was resolved for the run's tenant and project (deliverable 4). REQUIRED: a thrown failure refuses the step before any lease.</summary>
    /// <param name="context">Who and where.</param>
    /// <param name="asset">The asset id and the scope it points at (never a value, a vault path or a key id).</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>A task that completes when the record is durably written.</returns>
    Task SecureTextAssetResolvedAsync(BrowserAuditContext context, Execution.CredentialAssetPointer asset, CancellationToken cancellationToken);

    /// <summary>Records that the Broker granted the lease for the step, bound to the browser connection (deliverable 4). REQUIRED: a thrown failure revokes the lease and nothing is typed.</summary>
    /// <param name="context">Who and where.</param>
    /// <param name="asset">The asset id and the scope it points at (never a value, a lease id, a vault path or a key id).</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>A task that completes when the record is durably written.</returns>
    Task SecureTextLeaseGrantedAsync(BrowserAuditContext context, Execution.CredentialAssetPointer asset, CancellationToken cancellationToken);

    /// <summary>Records a secure typing BEFORE it happens. REQUIRED: a thrown failure refuses the step and nothing is typed.</summary>
    /// <param name="context">Who and where.</param>
    /// <param name="scopeName">The credential scope name (a name, never a value).</param>
    /// <param name="facts">Target host, field kind and frame depth.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>A task that completes when the record is durably written.</returns>
    Task SecureTextUsedAsync(BrowserAuditContext context, string scopeName, SecureTextFacts facts, CancellationToken cancellationToken);

    /// <summary>Records a secure-text refusal. Best effort: never throws.</summary>
    /// <param name="context">Who and where.</param>
    /// <param name="scopeName">The credential scope name.</param>
    /// <param name="targetHost">The page host, or "none".</param>
    /// <param name="reasonCode">The refusal code.</param>
    /// <returns>A task.</returns>
    Task SecureTextRefusedAsync(BrowserAuditContext context, string scopeName, string targetHost, string reasonCode);

    /// <summary>Records an upload BEFORE the files are set. REQUIRED: a thrown failure refuses the step.</summary>
    /// <param name="context">Who and where.</param>
    /// <param name="fileCount">How many files.</param>
    /// <param name="totalBytes">Their total size.</param>
    /// <param name="targetHost">The page host the files go to.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>A task that completes when the record is durably written.</returns>
    Task FileUploadedAsync(BrowserAuditContext context, int fileCount, long totalBytes, string targetHost, CancellationToken cancellationToken);

    /// <summary>Records a download after it was stored or refused. Best effort: never throws.</summary>
    /// <param name="context">Who and where.</param>
    /// <param name="artifactId">The stored artifact, or null when refused.</param>
    /// <param name="sizeBytes">The size.</param>
    /// <param name="sourceHost">The host the file came from.</param>
    /// <param name="reasonCode">The refusal code, or null when stored.</param>
    /// <returns>A task.</returns>
    Task DownloadStoredAsync(BrowserAuditContext context, Guid? artifactId, long sizeBytes, string sourceHost, string? reasonCode);

    /// <summary>Records the first outbound refusal of a host in a session (coalesced). Best effort: never throws.</summary>
    /// <param name="refusal">The facts.</param>
    /// <returns>A task.</returns>
    Task OutboundRefusedAsync(BrowserOutboundRefusal refusal);
}
