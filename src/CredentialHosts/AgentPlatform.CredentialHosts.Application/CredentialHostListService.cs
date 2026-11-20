// File: CredentialHostListService.cs
// The Admin rules of "allowed hosts per credential scope" (threat model connection-wizard.md section 5.1.3; controls W6 and W7):
//   * add       an entry is PENDING and has no effect until a DIFFERENT user with credentials.hosts.manage approves it (two-person rule: one Admin must not be able to add a host
//               and point a Draft at it, which is the CC-F02 bypass this feature replaces); a wildcard is allowed only as "*.suffix" for HttpApi and Browser;
//   * approve   needs If-Match; the adder is refused (403 MAKER_CHECKER); the entry is re-validated against the platform network list under the row lock;
//   * remove    one person, immediately (it only narrows what may receive the secret); the binding stays, so a bound scope with no entries refuses every host;
//   * list      catalog scopes with the tenant's binding state; Pending entries older than 7 days are removed lazily here and audited as removed (EXPIRED).
// Permissions are checked by the host before this service is called (policy credentials.hosts.manage on the write routes). Tenant and user come in as a validated
// CredentialHostActor, never from a request body. A foreign or unknown entry id is the same NotFound.
//
// AUDIT ORDER (control W7): the Granted record is written FIRST and is REQUIRED: if it cannot be written, nothing is applied (the exception propagates, 500). Then the SQL change.
// If the change then fails, a best-effort second event with Outcome Error and the same entry id is written. A crash can over-record, never under-record. Every refusal is
// audited as Denied with its reason code (best effort: the refusal is still returned). The audit record holds only the NORMALISED host, never the raw input.

using AgentPlatform.CredentialHosts.Domain;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.CredentialHosts.Application;

/// <summary>Lists scopes and adds, approves and removes allowed-host entries.</summary>
public interface ICredentialHostListService
{
    /// <summary>The most entries one scope may hold (Pending and Active together).</summary>
    public const int MaxEntriesPerScope = 50;

    /// <summary>How long a Pending entry waits for approval before it is removed.</summary>
    public static readonly TimeSpan PendingLifetime = TimeSpan.FromDays(7);

    /// <summary>Lists the catalog scopes with the tenant's binding state and entries (never calls the Broker or a vault).</summary>
    /// <param name="actor">The validated caller.</param>
    /// <param name="targetType">Optional target type filter.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The scopes.</returns>
    Task<IReadOnlyList<CredentialScopeView>> ListAsync(CredentialHostActor actor, string? targetType, CancellationToken cancellationToken);

    /// <summary>Adds a Pending entry.</summary>
    /// <param name="actor">The validated caller.</param>
    /// <param name="targetType">The target type from the route.</param>
    /// <param name="scopeName">The scope name from the route.</param>
    /// <param name="host">The host text (optionally <c>:port</c>, or <c>*.suffix</c>).</param>
    /// <param name="port">An explicit port, or null for the target type's default.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The Pending entry.</returns>
    Task<CredentialHostEntryRecord> AddAsync(CredentialHostActor actor, string targetType, string scopeName, string host, int? port, CancellationToken cancellationToken);

    /// <summary>Approves a Pending entry (a different person than its adder).</summary>
    /// <param name="actor">The validated caller.</param>
    /// <param name="entryId">The entry id.</param>
    /// <param name="ifMatch">The If-Match token (the entry's row version) the approver reviewed.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The Active entry.</returns>
    Task<CredentialHostEntryRecord> ApproveAsync(CredentialHostActor actor, Guid entryId, string? ifMatch, CancellationToken cancellationToken);

    /// <summary>Removes an entry at once.</summary>
    /// <param name="actor">The validated caller.</param>
    /// <param name="entryId">The entry id.</param>
    /// <param name="ifMatch">The If-Match token.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>A task that completes when the entry is gone.</returns>
    Task RemoveAsync(CredentialHostActor actor, Guid entryId, string? ifMatch, CancellationToken cancellationToken);
}

/// <summary>Implements <see cref="ICredentialHostListService"/>.</summary>
public sealed class CredentialHostListService : ICredentialHostListService
{
    private readonly ICredentialHostListStore _store;
    private readonly ICredentialHostPlatformList _platformList;
    private readonly ICredentialHostAudit _audit;
    private readonly TimeProvider _clock;
    private readonly ILogger<CredentialHostListService> _logger;

    /// <summary>Creates the service.</summary>
    /// <param name="store">The list tables.</param>
    /// <param name="platformList">The platform network list used for fast feedback.</param>
    /// <param name="audit">Writes the audit record of every change and refusal.</param>
    /// <param name="clock">The clock (tests control it).</param>
    /// <param name="logger">Logs ids and codes only.</param>
    public CredentialHostListService(ICredentialHostListStore store, ICredentialHostPlatformList platformList, ICredentialHostAudit audit, TimeProvider clock, ILogger<CredentialHostListService> logger)
    {
        _store = store;
        _platformList = platformList;
        _audit = audit;
        _clock = clock;
        _logger = logger;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Remove Pending entries older than seven days (each audited as removed with reason EXPIRED, audit first), best effort: a failure here never hides the list.
    /// 2. Read the catalog scopes with bindings and entries.
    /// </remarks>
    public async Task<IReadOnlyList<CredentialScopeView>> ListAsync(CredentialHostActor actor, string? targetType, CancellationToken cancellationToken)
    {
        await ExpirePendingAsync(actor.TenantId, cancellationToken).ConfigureAwait(false);
        return await _store.ListScopesAsync(actor.TenantId, targetType, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. The scope must be in the platform catalog and its name well-formed (SCOPE_UNKNOWN).
    /// 2. Normalise the entry for the target type (HOST_INVALID and the normaliser's own codes); never echo the input.
    /// 3. The entry must be inside the platform network list for the target type (HOST_NOT_ON_PLATFORM_LIST).
    /// 4. At most 50 entries per scope (HOST_LIMIT_REACHED); the same pattern and port only once (HOST_EXISTS).
    /// 5. Write the required Granted audit record, then insert the Pending entry; a failed insert records an Error event with the same entry id.
    /// Every refusal in 1 to 4 is audited Denied (best effort) and thrown.
    /// </remarks>
    public async Task<CredentialHostEntryRecord> AddAsync(CredentialHostActor actor, string targetType, string scopeName, string host, int? port, CancellationToken cancellationToken)
    {
        var tenant = actor.TenantId;
        if (!CredentialHostRules.IsValidScopeName(scopeName) || !CredentialHostRules.IsValidTargetType(targetType)
            || !await _store.ScopeInCatalogAsync(targetType, scopeName, cancellationToken).ConfigureAwait(false))
        {
            await DenyAsync(CredentialHostAuditAction.Added, "SCOPE_UNKNOWN", tenant, Safe(targetType), Safe(scopeName), null, null, cancellationToken).ConfigureAwait(false);
            throw new CredentialHostException(CredentialHostErrorKind.NotFound, "SCOPE_UNKNOWN", "That credential scope is not on this platform's list.");
        }

        var parsed = CredentialHostNormalizer.FromEntry(host, port, targetType);
        if (!parsed.IsOk)
        {
            await DenyAsync(CredentialHostAuditAction.Added, parsed.ReasonCode!, tenant, targetType, scopeName, null, null, cancellationToken).ConfigureAwait(false);
            throw new CredentialHostException(CredentialHostErrorKind.Validation, "HOST_INVALID", "The host is not acceptable (" + parsed.ReasonCode + ").");
        }

        var pattern = parsed.Value!;
        if (!_platformList.Allows(targetType, pattern))
        {
            await DenyAsync(CredentialHostAuditAction.Added, "HOST_NOT_ON_PLATFORM_LIST", tenant, targetType, scopeName, null, pattern, cancellationToken).ConfigureAwait(false);
            throw new CredentialHostException(CredentialHostErrorKind.Validation, "HOST_NOT_ON_PLATFORM_LIST", "That host is not on this platform's network list, so no credential could ever be sent to it.");
        }

        if (await _store.CountEntriesAsync(tenant, targetType, scopeName, cancellationToken).ConfigureAwait(false) >= ICredentialHostListService.MaxEntriesPerScope)
        {
            await DenyAsync(CredentialHostAuditAction.Added, "HOST_LIMIT_REACHED", tenant, targetType, scopeName, null, pattern, cancellationToken).ConfigureAwait(false);
            throw new CredentialHostException(CredentialHostErrorKind.Conflict, "HOST_LIMIT_REACHED", "A credential scope can hold at most 50 allowed hosts.");
        }

        if (await _store.EntryExistsAsync(tenant, targetType, scopeName, pattern, cancellationToken).ConfigureAwait(false))
        {
            await DenyAsync(CredentialHostAuditAction.Added, "HOST_EXISTS", tenant, targetType, scopeName, null, pattern, cancellationToken).ConfigureAwait(false);
            throw new CredentialHostException(CredentialHostErrorKind.Conflict, "HOST_EXISTS", "That host and port are already on the list.");
        }

        var entryId = Guid.NewGuid();
        await _audit.RecordAsync(Event(CredentialHostAuditAction.Added, CredentialHostAuditOutcome.Granted, null, tenant, targetType, scopeName, entryId, pattern), required: true, cancellationToken).ConfigureAwait(false);
        try
        {
            var stored = await _store.InsertPendingAsync(entryId, tenant, targetType, scopeName, pattern, actor.UserId, cancellationToken).ConfigureAwait(false);
            _logger.LogInformation("Credential hosts: entry {EntryId} added (Pending) to scope {Scope} by {UserId}.", entryId, scopeName, actor.UserId);
            return stored;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await ErrorAsync(CredentialHostAuditAction.Added, ex is CredentialHostException c ? c.Code : "WriteFailed", tenant, targetType, scopeName, entryId, pattern).ConfigureAwait(false);
            throw;
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Parse If-Match (missing 428, malformed 400). Find the entry in the caller's tenant (same 404 otherwise); it must be Pending (409 ENTRY_NOT_PENDING).
    /// 2. The adder cannot approve (403 MAKER_CHECKER, audited Denied). A stale token is a 409 STALE (audited Denied).
    /// 3. Re-check the platform network list; write the required Granted audit record; approve under UPDLOCK (the store compares the token again and re-validates).
    /// 4. A failure after the audit record writes an Error event with the same entry id.
    /// </remarks>
    public async Task<CredentialHostEntryRecord> ApproveAsync(CredentialHostActor actor, Guid entryId, string? ifMatch, CancellationToken cancellationToken)
    {
        var expected = ParseIfMatch(ifMatch);
        var entry = await _store.FindEntryAsync(actor.TenantId, entryId, cancellationToken).ConfigureAwait(false)
            ?? throw new CredentialHostException(CredentialHostErrorKind.NotFound, "ENTRY_NOT_FOUND", "The requested item was not found.");

        if (!string.Equals(entry.Status, "Pending", StringComparison.Ordinal))
        {
            throw new CredentialHostException(CredentialHostErrorKind.Conflict, "ENTRY_NOT_PENDING", "Only a Pending entry can be approved.");
        }

        if (entry.AddedBy == actor.UserId)
        {
            await DenyAsync(CredentialHostAuditAction.Approved, "MAKER_CHECKER", actor.TenantId, entry.TargetType, entry.ScopeName, entry.EntryId, entry.Pattern, cancellationToken).ConfigureAwait(false);
            throw new CredentialHostException(CredentialHostErrorKind.MakerChecker, "MAKER_CHECKER", "The person who added a host cannot approve it: a different person with the credential-hosts permission must.");
        }

        if (!string.Equals(entry.RowVersion, expected, StringComparison.OrdinalIgnoreCase))
        {
            await DenyAsync(CredentialHostAuditAction.Approved, "STALE", actor.TenantId, entry.TargetType, entry.ScopeName, entry.EntryId, entry.Pattern, cancellationToken).ConfigureAwait(false);
            throw new CredentialHostException(CredentialHostErrorKind.Conflict, "STALE", "The entry changed since it was read; reload and review it again.");
        }

        string? Validate(CredentialHostEntryRecord locked) => _platformList.Allows(locked.TargetType, locked.Pattern) ? null : "HOST_NOT_ON_PLATFORM_LIST";
        if (Validate(entry) is { } refusal)
        {
            await DenyAsync(CredentialHostAuditAction.Approved, refusal, actor.TenantId, entry.TargetType, entry.ScopeName, entry.EntryId, entry.Pattern, cancellationToken).ConfigureAwait(false);
            throw new CredentialHostException(CredentialHostErrorKind.Validation, refusal, "That host is no longer on this platform's network list, so it cannot be approved.");
        }

        await _audit.RecordAsync(Event(CredentialHostAuditAction.Approved, CredentialHostAuditOutcome.Granted, null, actor.TenantId, entry.TargetType, entry.ScopeName, entry.EntryId, entry.Pattern), required: true, cancellationToken).ConfigureAwait(false);
        try
        {
            var approved = await _store.ApproveAsync(actor.TenantId, entryId, actor.UserId, expected, Validate, cancellationToken).ConfigureAwait(false);
            _logger.LogInformation("Credential hosts: entry {EntryId} approved by {UserId}.", entryId, actor.UserId);
            return approved;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await ErrorAsync(CredentialHostAuditAction.Approved, ex is CredentialHostException c ? c.Code : "WriteFailed", actor.TenantId, entry.TargetType, entry.ScopeName, entry.EntryId, entry.Pattern).ConfigureAwait(false);
            throw;
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps: parse If-Match; find the entry (same 404); stale token is 409 (audited Denied); write the required Granted audit record; delete (the binding is not touched);
    /// a failed delete writes an Error event with the same entry id.
    /// </remarks>
    public async Task RemoveAsync(CredentialHostActor actor, Guid entryId, string? ifMatch, CancellationToken cancellationToken)
    {
        var expected = ParseIfMatch(ifMatch);
        var entry = await _store.FindEntryAsync(actor.TenantId, entryId, cancellationToken).ConfigureAwait(false)
            ?? throw new CredentialHostException(CredentialHostErrorKind.NotFound, "ENTRY_NOT_FOUND", "The requested item was not found.");
        if (!string.Equals(entry.RowVersion, expected, StringComparison.OrdinalIgnoreCase))
        {
            await DenyAsync(CredentialHostAuditAction.Removed, "STALE", actor.TenantId, entry.TargetType, entry.ScopeName, entry.EntryId, entry.Pattern, cancellationToken).ConfigureAwait(false);
            throw new CredentialHostException(CredentialHostErrorKind.Conflict, "STALE", "The entry changed since it was read; reload and review it again.");
        }

        await _audit.RecordAsync(Event(CredentialHostAuditAction.Removed, CredentialHostAuditOutcome.Granted, null, actor.TenantId, entry.TargetType, entry.ScopeName, entry.EntryId, entry.Pattern), required: true, cancellationToken).ConfigureAwait(false);
        try
        {
            if (!await _store.DeleteAsync(actor.TenantId, entryId, expected, cancellationToken).ConfigureAwait(false))
            {
                throw new CredentialHostException(CredentialHostErrorKind.NotFound, "ENTRY_NOT_FOUND", "The requested item was not found.");
            }

            _logger.LogInformation("Credential hosts: entry {EntryId} removed by {UserId}.", entryId, actor.UserId);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await ErrorAsync(CredentialHostAuditAction.Removed, ex is CredentialHostException c ? c.Code : "WriteFailed", actor.TenantId, entry.TargetType, entry.ScopeName, entry.EntryId, entry.Pattern).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Removes Pending entries older than the pending lifetime, each audited as removed (EXPIRED) first; never throws.</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    private async Task ExpirePendingAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        try
        {
            var cutoff = _clock.GetUtcNow().UtcDateTime - ICredentialHostListService.PendingLifetime;
            foreach (var expired in await _store.FindExpiredPendingAsync(tenantId, cutoff, 50, cancellationToken).ConfigureAwait(false))
            {
                await _audit.RecordAsync(Event(CredentialHostAuditAction.Removed, CredentialHostAuditOutcome.Granted, "EXPIRED", tenantId, expired.TargetType, expired.ScopeName, expired.EntryId, expired.Pattern), required: true, cancellationToken).ConfigureAwait(false);
                // WA-F04: delete only while the row is still Pending and older than the cutoff. An entry approved in between stays; the record just written is then followed by an Error record
                // so the trail never claims a removal that did not happen.
                if (!await _store.DeleteExpiredPendingAsync(tenantId, expired.EntryId, cutoff, cancellationToken).ConfigureAwait(false))
                {
                    await ErrorAsync(CredentialHostAuditAction.Removed, "NOT_EXPIRED", tenantId, expired.TargetType, expired.ScopeName, expired.EntryId, expired.Pattern).ConfigureAwait(false);
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning("Credential hosts: removing expired pending entries failed ({FailureType}); the list is still returned.", ex.GetType().Name);
        }
    }

    /// <summary>Parses the If-Match value: 16 hexadecimal characters.</summary>
    /// <param name="ifMatch">The header value without quotes, or null.</param>
    /// <returns>The token, lower-case.</returns>
    /// <exception cref="CredentialHostException">428 when missing, 400 when malformed.</exception>
    private static string ParseIfMatch(string? ifMatch)
    {
        if (string.IsNullOrWhiteSpace(ifMatch))
        {
            throw new CredentialHostException(CredentialHostErrorKind.PreconditionRequired, "IF_MATCH_REQUIRED", "If-Match is required: send the entry's row version.");
        }

        if (ifMatch.Length != 16 || !ifMatch.All(Uri.IsHexDigit))
        {
            throw new CredentialHostException(CredentialHostErrorKind.Validation, "IF_MATCH_INVALID", "The If-Match value must be the entry's row version: 16 hexadecimal characters.");
        }

        return ifMatch.ToLowerInvariant();
    }

    /// <summary>Text of a caller-chosen route value that is safe to put in a typed audit column (clipped; the audit writer still guards it).</summary>
    /// <param name="value">The route value.</param>
    /// <returns>The clipped text.</returns>
    private static string Safe(string? value) => string.IsNullOrEmpty(value) ? "-" : value.Length <= 100 ? value : value[..100];

    /// <summary>Builds an audit event for a (possibly absent) pattern.</summary>
    private static CredentialHostAuditEvent Event(
        CredentialHostAuditAction action, CredentialHostAuditOutcome outcome, string? reason, Guid tenant, string targetType, string scopeName, Guid? entryId, CredentialHostPattern? pattern) =>
        new(action, outcome, reason, tenant, targetType, scopeName, entryId, pattern?.Name, pattern?.Port, pattern?.IsWildcard);

    /// <summary>Audits a refusal best effort (the refusal is returned whether or not the write works).</summary>
    private async Task DenyAsync(CredentialHostAuditAction action, string reason, Guid tenant, string targetType, string scopeName, Guid? entryId, CredentialHostPattern? pattern, CancellationToken cancellationToken)
    {
        try
        {
            await _audit.RecordAsync(Event(action, CredentialHostAuditOutcome.Denied, reason, tenant, targetType, scopeName, entryId, pattern), required: false, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError("Credential hosts: a denial audit record could not be written ({FailureType}); the refusal stands.", ex.GetType().Name);
        }
    }

    /// <summary>Audits a failure after the Granted record, best effort.</summary>
    private async Task ErrorAsync(CredentialHostAuditAction action, string reason, Guid tenant, string targetType, string scopeName, Guid entryId, CredentialHostPattern pattern)
    {
        try
        {
            await _audit.RecordAsync(Event(action, CredentialHostAuditOutcome.Error, reason, tenant, targetType, scopeName, entryId, pattern), required: false, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError("Credential hosts: an error audit record could not be written ({FailureType}).", ex.GetType().Name);
        }
    }
}
