// File: CredentialHostListModels.cs
// The ports and data shapes of the Admin side of "allowed hosts per credential scope" (threat model connection-wizard.md section 5.1.3): listing scopes with their
// binding state, adding a Pending entry, approving it by a DIFFERENT person, removing an entry. The service (CredentialHostListService) holds the rules; SQL
// (Infrastructure) and the audit writer (the host's composition) implement the ports. Ids of the caller come from validated claims in the host, never a request body.

using AgentPlatform.CredentialHosts.Domain;

namespace AgentPlatform.CredentialHosts.Application;

/// <summary>The validated caller of an Admin operation: tenant and user come from the principal's claims (never a request field).</summary>
/// <param name="TenantId">The caller's tenant.</param>
/// <param name="UserId">The caller's user id.</param>
public sealed record CredentialHostActor(Guid TenantId, Guid UserId);

/// <summary>What kind of failure a <see cref="CredentialHostException"/> is (the host maps it to a status code).</summary>
public enum CredentialHostErrorKind
{
    /// <summary>400: the request is invalid (the code says why).</summary>
    Validation = 0,

    /// <summary>404: missing, or in another tenant (the same answer).</summary>
    NotFound = 1,

    /// <summary>403 with code MAKER_CHECKER: the adder cannot approve their own entry.</summary>
    MakerChecker = 2,

    /// <summary>409: stale If-Match, already exists, limit reached, or not in the expected state.</summary>
    Conflict = 3,

    /// <summary>428: If-Match is required.</summary>
    PreconditionRequired = 4,
}

/// <summary>A refused Admin operation: a stable code and fixed text (never the submitted host).</summary>
public sealed class CredentialHostException : Exception
{
    /// <summary>Creates the exception.</summary>
    /// <param name="kind">The failure kind.</param>
    /// <param name="code">The stable machine-readable code (HOST_INVALID, SCOPE_UNKNOWN, MAKER_CHECKER, STALE, ...).</param>
    /// <param name="message">Fixed human text with no submitted value.</param>
    public CredentialHostException(CredentialHostErrorKind kind, string code, string message)
        : base(message)
    {
        Kind = kind;
        Code = code;
    }

    /// <summary>The failure kind.</summary>
    public CredentialHostErrorKind Kind { get; }

    /// <summary>The stable code.</summary>
    public string Code { get; }
}

/// <summary>One stored list entry.</summary>
/// <param name="EntryId">The entry id.</param>
/// <param name="TenantId">The tenant.</param>
/// <param name="TargetType">The credential target type.</param>
/// <param name="ScopeName">The scope name.</param>
/// <param name="Pattern">The normalised pattern and port.</param>
/// <param name="Status">Pending or Active.</param>
/// <param name="AddedBy">The user who added it.</param>
/// <param name="AddedAt">When it was added (UTC).</param>
/// <param name="ApprovedBy">The approver, once Active.</param>
/// <param name="ApprovedAt">When it was approved (UTC).</param>
/// <param name="RowVersion">The concurrency token (16 hex characters) an approve or remove must send as If-Match.</param>
public sealed record CredentialHostEntryRecord(
    Guid EntryId, Guid TenantId, string TargetType, string ScopeName, CredentialHostPattern Pattern, string Status,
    Guid AddedBy, DateTime AddedAt, Guid? ApprovedBy, DateTime? ApprovedAt, string RowVersion);

/// <summary>One catalog scope with this tenant's binding state and entries (what the Console lists and the credential picker reads).</summary>
/// <param name="TargetType">The target type.</param>
/// <param name="ScopeName">The scope name.</param>
/// <param name="IsBound">True when an entry was ever approved: only listed hosts receive the credential, even if every entry was later removed.</param>
/// <param name="Entries">The Pending and Active entries.</param>
/// <param name="ActiveConnectionCount">How many Active connection revisions of this tenant use the scope (unbound scopes with users sort first).</param>
public sealed record CredentialScopeView(string TargetType, string ScopeName, bool IsBound, IReadOnlyList<CredentialHostEntryRecord> Entries, int ActiveConnectionCount)
{
    /// <summary>The warning shown for a scope with no allowed hosts set; null when the scope is bound. For a Relational scope (WB-F02) the text says that nothing can use it yet: a SQL login is never delivered for an unbound scope, whatever the purpose.</summary>
    public string? Warning => IsBound
        ? null
        : string.Equals(TargetType, "Relational", StringComparison.Ordinal)
            ? "No allowed hosts are set for credential " + ScopeName
              + ". SQL Server connections cannot Test, Discover or run with it until an Admin lists the server; nothing is sent without a list. Ask an Admin to set allowed hosts."
            : "No allowed hosts are set for credential " + ScopeName
              + ". Active connections still receive it on any permitted host; Draft tests run without it. Ask an Admin to set allowed hosts.";
}

/// <summary>Reads and writes the list tables (SQL in production).</summary>
public interface ICredentialHostListStore
{
    /// <summary>Lists the catalog scopes (registry.AllowedCredentialScopes) with this tenant's bindings and entries; unbound scopes that Active connections use come first.</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="targetType">Optional target type filter.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The scopes.</returns>
    Task<IReadOnlyList<CredentialScopeView>> ListScopesAsync(Guid tenantId, string? targetType, CancellationToken cancellationToken);

    /// <summary>True when (target type, scope name) is in the platform catalog.</summary>
    /// <param name="targetType">The target type.</param>
    /// <param name="scopeName">The scope name.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>True when listed.</returns>
    Task<bool> ScopeInCatalogAsync(string targetType, string scopeName, CancellationToken cancellationToken);

    /// <summary>Counts the scope's entries (Pending and Active) for the tenant.</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="targetType">The target type.</param>
    /// <param name="scopeName">The scope name.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The count.</returns>
    Task<int> CountEntriesAsync(Guid tenantId, string targetType, string scopeName, CancellationToken cancellationToken);

    /// <summary>True when the same pattern and port already exists for the scope.</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="targetType">The target type.</param>
    /// <param name="scopeName">The scope name.</param>
    /// <param name="pattern">The normalised pattern.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>True when it exists.</returns>
    Task<bool> EntryExistsAsync(Guid tenantId, string targetType, string scopeName, CredentialHostPattern pattern, CancellationToken cancellationToken);

    /// <summary>Inserts a Pending entry. A unique or limit violation at the database throws HOST_EXISTS or HOST_LIMIT_REACHED.</summary>
    /// <param name="entryId">The id chosen by the service (already in the audit record).</param>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="targetType">The target type.</param>
    /// <param name="scopeName">The scope name.</param>
    /// <param name="pattern">The normalised pattern.</param>
    /// <param name="addedBy">The adder.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The stored entry.</returns>
    Task<CredentialHostEntryRecord> InsertPendingAsync(Guid entryId, Guid tenantId, string targetType, string scopeName, CredentialHostPattern pattern, Guid addedBy, CancellationToken cancellationToken);

    /// <summary>Finds one entry of the tenant, or null.</summary>
    /// <param name="tenantId">The tenant (an entry of another tenant is the same null).</param>
    /// <param name="entryId">The entry id.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The entry or null.</returns>
    Task<CredentialHostEntryRecord?> FindEntryAsync(Guid tenantId, Guid entryId, CancellationToken cancellationToken);

    /// <summary>Under UPDLOCK: compares the row version, runs the validator on the locked entry, and approves a Pending entry (the first approval of a scope creates its binding via the trigger).</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="entryId">The entry.</param>
    /// <param name="approvedBy">The approver.</param>
    /// <param name="expectedRowVersion">The token the approver reviewed (16 hex characters).</param>
    /// <param name="validate">Returns a refusal code when the locked entry must not be approved (for example HOST_NOT_ON_PLATFORM_LIST), else null.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The approved entry. Throws NotFound, or Conflict STALE / ENTRY_NOT_PENDING, or the validator's refusal as a Validation error.</returns>
    Task<CredentialHostEntryRecord> ApproveAsync(Guid tenantId, Guid entryId, Guid approvedBy, string expectedRowVersion, Func<CredentialHostEntryRecord, string?> validate, CancellationToken cancellationToken);

    /// <summary>Deletes an entry (the binding stays). With a token, a stale one throws Conflict STALE; without one (expired Pending entries) the delete is unconditional.</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="entryId">The entry.</param>
    /// <param name="expectedRowVersion">The token, or null.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>True when a row was deleted.</returns>
    Task<bool> DeleteAsync(Guid tenantId, Guid entryId, string? expectedRowVersion, CancellationToken cancellationToken);

    /// <summary>Deletes an entry only while it is STILL Pending and was added before the cutoff (WA-F04): an entry approved after it was found as expired is left alone.</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="entryId">The entry.</param>
    /// <param name="cutoffUtc">The cutoff (UTC): only a row added before it is deleted.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>True when a row was deleted.</returns>
    Task<bool> DeleteExpiredPendingAsync(Guid tenantId, Guid entryId, DateTime cutoffUtc, CancellationToken cancellationToken);

    /// <summary>Finds Pending entries added before <paramref name="cutoffUtc"/> (at most <paramref name="take"/>).</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="cutoffUtc">The cutoff (UTC).</param>
    /// <param name="take">The maximum number to return.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The expired Pending entries.</returns>
    Task<IReadOnlyList<CredentialHostEntryRecord>> FindExpiredPendingAsync(Guid tenantId, DateTime cutoffUtc, int take, CancellationToken cancellationToken);
}

/// <summary>Answers whether the platform's own network list permits an entry (fast feedback; the network policies stay authoritative at connect time).</summary>
public interface ICredentialHostPlatformList
{
    /// <summary>True when the pattern is inside the platform's list for the target type.</summary>
    /// <param name="targetType">HttpApi, Browser or Relational.</param>
    /// <param name="pattern">The normalised pattern.</param>
    /// <returns>True when permitted.</returns>
    bool Allows(string targetType, CredentialHostPattern pattern);
}

/// <summary>What happened to a list entry (the three audited actions).</summary>
public enum CredentialHostAuditAction
{
    /// <summary>An entry was added (Pending).</summary>
    Added = 0,

    /// <summary>An entry was approved (Active).</summary>
    Approved = 1,

    /// <summary>An entry was removed.</summary>
    Removed = 2,
}

/// <summary>The audit outcome.</summary>
public enum CredentialHostAuditOutcome
{
    /// <summary>The change was applied.</summary>
    Granted = 0,

    /// <summary>The change was refused (the reason code says why).</summary>
    Denied = 1,

    /// <summary>The change was authorised and audited but then failed.</summary>
    Error = 2,
}

/// <summary>One audited list change: ids, normalised host and port; never a secret, token or vault path.</summary>
/// <param name="Action">added, approved or removed.</param>
/// <param name="Outcome">Granted, Denied or Error.</param>
/// <param name="ReasonCode">The reason code of a refusal or failure; null when granted.</param>
/// <param name="TenantId">The tenant.</param>
/// <param name="TargetType">The target type.</param>
/// <param name="ScopeName">The scope name.</param>
/// <param name="EntryId">The entry id when known.</param>
/// <param name="Host">The NORMALISED pattern text; null when the input could not be normalised (the raw text is never recorded).</param>
/// <param name="Port">The port when known.</param>
/// <param name="Wildcard">True for a wildcard pattern.</param>
public sealed record CredentialHostAuditEvent(
    CredentialHostAuditAction Action, CredentialHostAuditOutcome Outcome, string? ReasonCode, Guid TenantId, string TargetType, string ScopeName,
    Guid? EntryId, string? Host, int? Port, bool? Wildcard);

/// <summary>Writes the audit record of a list change (over IAuditWriter in the host).</summary>
public interface ICredentialHostAudit
{
    /// <summary>Records one change.</summary>
    /// <param name="auditEvent">The facts.</param>
    /// <param name="required">True: a failed write throws so the caller applies nothing. False: a failed write is logged and swallowed.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>A task that completes when the record is durable.</returns>
    Task RecordAsync(CredentialHostAuditEvent auditEvent, bool required, CancellationToken cancellationToken);
}
