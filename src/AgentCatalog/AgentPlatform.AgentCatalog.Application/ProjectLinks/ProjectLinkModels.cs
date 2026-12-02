// File: ProjectLinkModels.cs
// The records and ports of project connection links (build-project-connections A3). A LINK joins one project (or "workflows outside a project") to one tenant connection; each link has a login
// (a Credential asset plus a frozen copy of its (target type, scope name) pair) and a data scope (all operations, or only the listed ones). Every change of a link is a new immutable REVISION
// that a second person approves. The store records below are what the SQL store reads; the view records are what the controller returns (the wire shapes of the brief, A3).
// Nothing here holds a username, password, vault path, secret name or key id: the pair is a pointer, never a value.
// Ports (implemented by the host or Infrastructure, never by this project): IProjectConnectionLinkStore (SQL), IProjectLinkProjectAccess (IProjectAccessPolicy), IProjectLinkAudit (the
// audited-endpoint pipeline) and IProjectLinkLoginStore (whether this platform can store a login).

using AgentPlatform.RelationalEngine.Domain;

namespace AgentPlatform.AgentCatalog.Application.ProjectLinks;

/// <summary>The facts about a connection that link rules need (tenant filtered by the store).</summary>
/// <param name="ConnectionId">The connection.</param>
/// <param name="Name">Its name.</param>
/// <param name="TypeKey">rest-api, sql-server, browser, mailbox or the engine name.</param>
/// <param name="IsArchived">True when archived.</param>
/// <param name="HasActiveRevision">True when it has an Active revision (approved once).</param>
/// <param name="PairTargetType">The Active revision's credential target type, or null.</param>
/// <param name="PairScopeName">The Active revision's credential scope name, or null.</param>
/// <param name="MailboxProtocol">imap or graph for a mailbox connection (Active revision), else null.</param>
/// <param name="Destination">The destination in plain words ("erp-sql.corp.local, database ErpMain" or the host), or null.</param>
/// <param name="MailboxCanSend">build-send-email-step: true when the Active revision of a mailbox connection is approved for sending (SMTP details present).</param>
/// <param name="PriorPairs">SE-A03: the credential pairs of the connection's Superseded and Discarded revisions that differ from the Active pair (a login the connection replaced); never offered or accepted for a link. Null or empty when none.</param>
public sealed record LinkConnectionFacts(
    Guid ConnectionId, string Name, string TypeKey, bool IsArchived, bool HasActiveRevision, string? PairTargetType, string? PairScopeName, string? MailboxProtocol, string? Destination,
    IReadOnlyList<(string TargetType, string ScopeName)>? PriorPairs = null, bool MailboxCanSend = false);

/// <summary>A Credential asset as the link rules see it: ids, names and the pair; never a value.</summary>
/// <param name="AssetId">The asset.</param>
/// <param name="Name">Its name.</param>
/// <param name="ProjectId">Its project, or null for a shared (tenant-level) asset.</param>
/// <param name="TargetType">The credential target type.</param>
/// <param name="ScopeName">The credential scope name.</param>
/// <param name="Kind">UsernamePassword, Microsoft365App, ApiCredential or null (not stated).</param>
public sealed record LinkAssetFacts(Guid AssetId, string Name, Guid? ProjectId, string TargetType, string ScopeName, string? Kind);

/// <summary>Whether the tenant's scope registry names a pair, and for which project.</summary>
/// <param name="Registered">True when a security.TenantCredentialScopes row of the tenant names the pair.</param>
/// <param name="ProjectId">That row's ProjectId (null for a tenant login).</param>
public sealed record ScopeRegistrationFacts(bool Registered, Guid? ProjectId);

/// <summary>An operation of a connection: the unit a link grants.</summary>
/// <param name="Key">The operation key (stored on a link, never a name).</param>
/// <param name="DisplayName">The name shown to people.</param>
/// <param name="Kind">Table, View, Query, Operation (with the method for HTTP) or another label from the manifest.</param>
/// <param name="KindLabel">D6 (project connections b): the label people see, from the readTable's objectKind: Table, View, Indexed view, Materialized view, Query, "Table or view" for a legacy readTable without objectKind; else the same as Kind. Null reads as Kind.</param>
/// <param name="Description">SE-B19: the operation's description (what it returns); null when the manifest has none.</param>
/// <param name="ReadsFrom">SE-B19: for a Relational operation the names it reads (a table's own object, or a query's parsed sources); null for others. A display aid only, never an authority.</param>
public sealed record ConnectionOperation(string Key, string DisplayName, string Kind, string? KindLabel = null, string? Description = null, IReadOnlyList<string>? ReadsFrom = null)
{
    /// <summary>The label to show: <see cref="KindLabel"/>, else <see cref="Kind"/>.</summary>
    public string Label => KindLabel ?? Kind;
}

/// <summary>One revision of a link as stored (with the login asset's display facts).</summary>
/// <param name="RevisionId">The revision.</param>
/// <param name="LinkId">The link.</param>
/// <param name="RevisionNumber">1, 2, ...</param>
/// <param name="ChangeKind">Create, ChangeLogin, ChangeData, ChangeLoginAndData or CarriedOver.</param>
/// <param name="Status">Pending, Approved, Superseded, Rejected or Withdrawn.</param>
/// <param name="AssetId">The Credential asset, or null for a link with no login.</param>
/// <param name="AssetName">The asset's name (null when no asset).</param>
/// <param name="AssetProjectId">The asset's project, or null for a shared asset.</param>
/// <param name="AssetKind">The asset's current kind, or null.</param>
/// <param name="TargetType">The FROZEN target type, or null.</param>
/// <param name="ScopeName">The FROZEN scope name, or null.</param>
/// <param name="DataScope">All or Selected.</param>
/// <param name="OperationCount">How many operation keys the revision lists (0 for All).</param>
/// <param name="RequestedBy">The requester, or null for a carried-over revision.</param>
/// <param name="RequestedAt">When it was requested.</param>
/// <param name="DecidedBy">The decider, or null.</param>
/// <param name="DecidedAt">When it was decided, or null.</param>
/// <param name="OperationKeys">The operation keys of a Selected revision when the store loaded them (link lists load them for the Approved revision only); null when not loaded.</param>
/// <param name="AllowSend">build-send-email-step: the revision's separate "Send email" permission (a mailbox connection only).</param>
public sealed record LinkRevisionRecord(
    Guid RevisionId, Guid LinkId, int RevisionNumber, string ChangeKind, string Status, Guid? AssetId, string? AssetName, Guid? AssetProjectId, string? AssetKind,
    string? TargetType, string? ScopeName, string DataScope, int OperationCount, Guid? RequestedBy, DateTime RequestedAt, Guid? DecidedBy, DateTime? DecidedAt, IReadOnlyList<string>? OperationKeys = null, bool AllowSend = false);

/// <summary>A link with its connection and project names and its Approved and Pending revisions.</summary>
/// <param name="LinkId">The link.</param>
/// <param name="TenantId">The tenant.</param>
/// <param name="ConnectionId">The connection.</param>
/// <param name="ConnectionName">The connection's name.</param>
/// <param name="ConnectionTypeKey">The connection's type key.</param>
/// <param name="ProjectId">The project, or null for workflows outside a project.</param>
/// <param name="ProjectName">The project's name, or null.</param>
/// <param name="Origin">Requested or CarriedOver.</param>
/// <param name="ApprovedRevisionId">The revision runs use, or null.</param>
/// <param name="CreatedAt">When the link was created.</param>
/// <param name="RemovedAt">When it was removed, or null while live.</param>
/// <param name="Approved">The approved revision, or null.</param>
/// <param name="Pending">The open change, or null.</param>
public sealed record LinkRecord(
    Guid LinkId, Guid TenantId, Guid ConnectionId, string ConnectionName, string ConnectionTypeKey, Guid? ProjectId, string? ProjectName, string Origin, Guid? ApprovedRevisionId,
    DateTime CreatedAt, DateTime? RemovedAt, LinkRevisionRecord? Approved, LinkRevisionRecord? Pending);

/// <summary>A link joined with one of its revisions (the approval view and the pending queue).</summary>
/// <param name="Link">The link.</param>
/// <param name="Revision">The revision.</param>
/// <param name="Operations">The operation keys the revision lists (empty for All).</param>
public sealed record LinkRevisionDetail(LinkRecord Link, LinkRevisionRecord Revision, IReadOnlyList<string> Operations);

/// <summary>Another place a login reaches (the approval view's "That login also reaches").</summary>
/// <param name="ConnectionName">The connection name.</param>
/// <param name="ProjectName">The project name for a link, or null for a connection's own login or an outside-project link.</param>
/// <param name="Via">link or connection.</param>
public sealed record AlsoReachesRow(string ConnectionName, string? ProjectName, string Via);

/// <summary>A connection a project could still be linked to.</summary>
/// <param name="ConnectionId">The connection.</param>
/// <param name="Name">Its name.</param>
/// <param name="TypeKey">Its type key.</param>
/// <param name="Target">Its target in plain words, or null.</param>
public sealed record LinkableConnectionRecord(Guid ConnectionId, string Name, string TypeKey, string? Target);

/// <summary>What a link's project uses: counts of workflows and intakes.</summary>
/// <param name="Workflows">Workflows of the project whose current draft or any promoted version pins a tool on the connection.</param>
/// <param name="Intakes">Intakes of the project on the connection.</param>
public sealed record LinkUsage(int Workflows, int Intakes);

/// <summary>Everything the approval re-check (SE-P10) reads while holding the locks of the approval transaction.</summary>
/// <param name="Detail">The link and the revision with its operation keys.</param>
/// <param name="Connection">The connection's current facts, or null when missing.</param>
/// <param name="Asset">The Credential asset the revision names (current facts), or null when it no longer exists or is no longer a Credential asset.</param>
/// <param name="Scope">The tenant scope registry's row for the frozen pair.</param>
/// <param name="CurrentOperationKeys">The operation keys the connection offers now.</param>
/// <param name="CurrentOperations">The operations (key, kind) the connection offers now: the read-only rule needs to know which keys are queries.</param>
/// <param name="LoginVerdict">Slice L3: the verdict of the newest matching link login check for the revision's pair and the connection's ACTIVE destination, read inside the approval transaction.</param>
public sealed record ApprovalSnapshot(
    LinkRevisionDetail Detail, LinkConnectionFacts? Connection, LinkAssetFacts? Asset, ScopeRegistrationFacts Scope, IReadOnlyList<string> CurrentOperationKeys,
    IReadOnlyList<ConnectionOperation>? CurrentOperations = null, LoginRightsVerdict LoginVerdict = LoginRightsVerdict.NoEvidence);

/// <summary>Slice L3: what the evidence lookup found for a link revision's login.</summary>
/// <param name="Verdict">ReadOnly, CanWrite, Unchecked or NoEvidence (the shared LoginWriteRights.Judge).</param>
/// <param name="CheckedAt">When the matching check finished (UTC), or null without a matching check.</param>
/// <param name="JobOpen">True when the connection has a Pending or Running job (only one open job per connection is allowed).</param>
public sealed record LinkLoginEvidence(LoginRightsVerdict Verdict, DateTime? CheckedAt, bool JobOpen);

/// <summary>Slice L3: what the store reads of a link login check job.</summary>
/// <param name="JobId">The job.</param>
/// <param name="Status">Pending, Running, Completed, Failed or Expired.</param>
/// <param name="OutcomeCode">OK or the stable code; null while open.</param>
/// <param name="CompletedAt">When it finished, or null.</param>
/// <param name="Verdict">The job's own verdict: judged against the hash the Runner stored (NoEvidence for a job that did not complete OK or stored no hash).</param>
public sealed record LinkLoginCheckJobRead(Guid JobId, string Status, string? OutcomeCode, DateTime? CompletedAt, LoginRightsVerdict Verdict);

/// <summary>The data to insert for a new link and its first revision.</summary>
/// <param name="TenantId">The tenant (validated principal).</param>
/// <param name="LinkId">The new link id.</param>
/// <param name="RevisionId">The new revision id.</param>
/// <param name="ConnectionId">The connection.</param>
/// <param name="ProjectId">The project, or null.</param>
/// <param name="UserId">The requester (validated principal).</param>
/// <param name="Asset">The login, or null for a connection without a pair.</param>
/// <param name="DataScope">All or Selected.</param>
/// <param name="OperationKeys">The keys of a Selected revision.</param>
/// <param name="AllowSend">The separate "Send email" permission of the first revision.</param>
public sealed record NewLinkRequest(Guid TenantId, Guid LinkId, Guid RevisionId, Guid ConnectionId, Guid? ProjectId, Guid UserId, LinkAssetFacts? Asset, string DataScope, IReadOnlyList<string> OperationKeys, bool AllowSend = false);

/// <summary>The data to insert for a change revision.</summary>
/// <param name="TenantId">The tenant.</param>
/// <param name="LinkId">The link.</param>
/// <param name="RevisionId">The new revision id.</param>
/// <param name="UserId">The requester.</param>
/// <param name="ChangeKind">ChangeLogin, ChangeData or ChangeLoginAndData.</param>
/// <param name="ExpectedApprovedRevisionId">The approved revision the request was computed against; a different current value is LINK_CHANGED.</param>
/// <param name="Asset">The login, or null.</param>
/// <param name="DataScope">All or Selected.</param>
/// <param name="OperationKeys">The keys of a Selected revision.</param>
/// <param name="AllowSend">The separate "Send email" permission of the new revision.</param>
public sealed record NewRevisionRequest(
    Guid TenantId, Guid LinkId, Guid RevisionId, Guid UserId, string ChangeKind, Guid? ExpectedApprovedRevisionId, LinkAssetFacts? Asset, string DataScope, IReadOnlyList<string> OperationKeys, bool AllowSend = false);

/// <summary>Persistence of project connection links (SQL). Every method takes the tenant explicitly and filters by it in SQL; a foreign row is a missing row.</summary>
public interface IProjectConnectionLinkStore
{
    /// <summary>Reads a connection's link facts, or null when missing or in another tenant.</summary>
    Task<LinkConnectionFacts?> FindConnectionAsync(Guid tenantId, Guid connectionId, CancellationToken cancellationToken);

    /// <summary>Reads a Credential asset's facts, or null when missing, in another tenant or not a Credential asset.</summary>
    Task<LinkAssetFacts?> FindAssetAsync(Guid tenantId, Guid assetId, CancellationToken cancellationToken);

    /// <summary>Reads the tenant scope registry for a pair.</summary>
    Task<ScopeRegistrationFacts> FindScopeRegistrationAsync(Guid tenantId, string targetType, string scopeName, CancellationToken cancellationToken);

    /// <summary>Lists the Credential assets a project's link may use: the project's own and the shared ones (all shared ones when <paramref name="projectId"/> is null).</summary>
    Task<IReadOnlyList<LinkAssetFacts>> ListCredentialAssetsAsync(Guid tenantId, Guid? projectId, CancellationToken cancellationToken);

    /// <summary>Reads the operations of the connection's definition (latest Published version), or an empty list when it has none.</summary>
    Task<IReadOnlyList<ConnectionOperation>> ListOperationsAsync(Guid tenantId, Guid connectionId, CancellationToken cancellationToken);

    /// <summary>D6: reads the operations that exist only in the connection's Draft definition version (keys not in the latest Published version), or an empty list when there is no Draft.</summary>
    Task<IReadOnlyList<ConnectionOperation>> ListWaitingOperationsAsync(Guid tenantId, Guid connectionId, CancellationToken cancellationToken);

    /// <summary>Reads a project's name, or null when missing or in another tenant.</summary>
    Task<string?> FindProjectNameAsync(Guid tenantId, Guid projectId, CancellationToken cancellationToken);

    /// <summary>Lists the live links of a connection (every project).</summary>
    Task<IReadOnlyList<LinkRecord>> ListByConnectionAsync(Guid tenantId, Guid connectionId, CancellationToken cancellationToken);

    /// <summary>Lists the live links of a project.</summary>
    Task<IReadOnlyList<LinkRecord>> ListByProjectAsync(Guid tenantId, Guid projectId, CancellationToken cancellationToken);

    /// <summary>Finds a link (removed ones too) with its Approved and Pending revisions, or null.</summary>
    Task<LinkRecord?> FindLinkAsync(Guid tenantId, Guid linkId, CancellationToken cancellationToken);

    /// <summary>Finds the live link of (connection, project), or null. A null project finds the "outside a project" link only.</summary>
    Task<LinkRecord?> FindLiveLinkAsync(Guid tenantId, Guid connectionId, Guid? projectId, CancellationToken cancellationToken);

    /// <summary>Finds a revision with its link and operation keys, or null.</summary>
    Task<LinkRevisionDetail?> FindRevisionAsync(Guid tenantId, Guid revisionId, CancellationToken cancellationToken);

    /// <summary>Lists the tenant's Pending revisions of live links, newest first.</summary>
    Task<IReadOnlyList<LinkRevisionDetail>> ListPendingAsync(Guid tenantId, CancellationToken cancellationToken);

    /// <summary>Counts the tenant's Pending revisions of live links that were not requested by <paramref name="excludeRequester"/> (the ones that person could decide).</summary>
    Task<int> CountPendingExcludingRequesterAsync(Guid tenantId, Guid excludeRequester, CancellationToken cancellationToken, Guid? projectId = null);

    /// <summary>Lists the connections a project is not yet linked to: Active, not archived.</summary>
    Task<IReadOnlyList<LinkableConnectionRecord>> ListLinkableConnectionsAsync(Guid tenantId, Guid projectId, CancellationToken cancellationToken);

    /// <summary>Lists what a pair reaches elsewhere, BY PAIR (SE-P01): every connection whose revision (Active or Draft) names it and every live link whose Pending or Approved revision froze it.</summary>
    Task<IReadOnlyList<AlsoReachesRow>> ListAlsoReachesAsync(Guid tenantId, string targetType, string scopeName, Guid? excludeLinkId, CancellationToken cancellationToken);

    /// <summary>Counts the live links of a connection whose Approved revision froze exactly this pair (SE-P07: they stop when the connection's own login changes).</summary>
    Task<int> CountLinksUsingPairAsync(Guid tenantId, Guid connectionId, string targetType, string scopeName, CancellationToken cancellationToken);

    /// <summary>Counts, per connection, the workflows and intakes of a project that use it.</summary>
    Task<IReadOnlyDictionary<Guid, LinkUsage>> ReadUsageAsync(Guid tenantId, Guid projectId, CancellationToken cancellationToken);

    /// <summary>Reads display names (never e-mail) of users who belong to the tenant, by id.</summary>
    Task<IReadOnlyDictionary<Guid, string>> ReadDisplayNamesAsync(Guid tenantId, IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken);

    /// <summary>Inserts a link and its first Pending revision (with operation rows) in one transaction. A live link already there is LINK_EXISTS.</summary>
    Task CreateLinkAsync(NewLinkRequest request, CancellationToken cancellationToken);

    /// <summary>Inserts the next Pending revision of a live link under the link lock. LINK_CHANGED when the link is gone or its approved revision moved; CHANGE_PENDING when one is open.</summary>
    Task AddRevisionAsync(NewRevisionRequest request, CancellationToken cancellationToken);

    /// <summary>
    /// Approves a Pending revision in ONE transaction. Under UPDLOCK it reads the snapshot, runs <paramref name="validate"/> (null = fine, else a LINK_CHANGED reason), then supersedes the previous
    /// Approved revision, marks this one Approved and moves ApprovedRevisionId, in that order. ALREADY_DECIDED when the revision is no longer Pending.
    /// </summary>
    Task ApproveAsync(Guid tenantId, Guid revisionId, Guid deciderId, string? comment, Guid? expectedApprovedRevisionId, Func<ApprovalSnapshot, string?> validate, CancellationToken cancellationToken);

    /// <summary>Rejects a Pending revision (conditional update). The first revision of a link, once rejected, removes the link. ALREADY_DECIDED for the loser of a race.</summary>
    Task RejectAsync(Guid tenantId, Guid revisionId, Guid deciderId, string? comment, CancellationToken cancellationToken);

    /// <summary>Withdraws a Pending revision. The first revision of a link, once withdrawn, removes the link. ALREADY_DECIDED when it is no longer Pending.</summary>
    Task WithdrawAsync(Guid tenantId, Guid revisionId, Guid userId, CancellationToken cancellationToken);

    /// <summary>Removes a live link (sets RemovedBy and RemovedAt) and withdraws its Pending revision in the same transaction. Idempotent for a removed link: returns false.</summary>
    Task<bool> RemoveAsync(Guid tenantId, Guid linkId, Guid userId, CancellationToken cancellationToken);

    /// <summary>Slice L3: reads the evidence for a link revision's login: the newest Completed link login check of ANY revision of the link whose stored hash equals the hash of (this pair, the connection's ACTIVE destination), judged by LoginWriteRights.Judge; and whether the connection has an open job. NoEvidence when the connection is not Relational, has no Active destination or the pair is null.</summary>
    Task<LinkLoginEvidence> ReadLoginEvidenceAsync(Guid tenantId, Guid linkId, Guid connectionId, string? targetType, string? scopeName, CancellationToken cancellationToken);

    /// <summary>Slice L3: ADVISORY check of the link login check limits (per minute: TEST_RATE_LIMITED; per rolling hour: LINK_LOGIN_CHECK_RATE_LIMITED), read once without a lock. The insert repeats them and stays the authority.</summary>
    /// <returns>The limit code when a limit is already reached, otherwise null.</returns>
    Task<string?> CheckLoginCheckLimitsAsync(Guid tenantId, Guid userId, CancellationToken cancellationToken);

    /// <summary>Slice L3: inserts a LinkLoginCheck job for a link revision on the connection's ACTIVE revision in ONE transaction under the connection lock and the limits.</summary>
    /// <exception cref="AgentCatalog.Domain.Exceptions.ProjectConnectionLinkException">404 for a foreign or missing revision; 409 CONNECTION_ARCHIVED, NOT_RELATIONAL, CONNECTION_NOT_ACTIVE, NO_DETAILS, LINK_LOGIN_NOT_AVAILABLE or JOB_OPEN; 429 TEST_RATE_LIMITED or LINK_LOGIN_CHECK_RATE_LIMITED.</exception>
    Task InsertLoginCheckAsync(Guid tenantId, Guid userId, Guid linkRevisionId, Guid jobId, CancellationToken cancellationToken);

    /// <summary>Slice L3: reads a link login check job of the tenant by the link revision it names; null when foreign, missing, of another revision or another kind.</summary>
    Task<LinkLoginCheckJobRead?> ReadLoginCheckJobAsync(Guid tenantId, Guid linkRevisionId, Guid jobId, CancellationToken cancellationToken);
}

/// <summary>Project reach of the caller, answered by the host over the ONE IProjectAccessPolicy (a second membership check is never written here).</summary>
public interface IProjectLinkProjectAccess
{
    /// <summary>Whether the caller may reach the project (a member or a tenant Admin); missing, foreign and not-a-member are all false.</summary>
    Task<bool> CanAccessAsync(Guid tenantId, Guid userId, Guid projectId, CancellationToken cancellationToken);

    /// <summary>Whether the caller may administer the project (a tenant Admin or a Project Owner member).</summary>
    Task<bool> CanAdministerAsync(Guid tenantId, Guid userId, Guid projectId, CancellationToken cancellationToken);

    /// <summary>Whether the caller is a tenant Admin.</summary>
    Task<bool> IsTenantAdministratorAsync(Guid tenantId, Guid userId, CancellationToken cancellationToken);
}

/// <summary>Whether this platform has a login store that can take a new login (the host answers it over the write-only login vault).</summary>
public interface IProjectLinkLoginStore
{
    /// <summary>Gets a value indicating whether a login can be stored from the Console.</summary>
    bool CanStore { get; }
}

/// <summary>The facts one audited link request carries (ids and fixed vocabulary only; never a name, comment, username or secret).</summary>
/// <param name="LinkId">The link.</param>
/// <param name="RevisionId">The revision.</param>
/// <param name="ConnectionId">The connection.</param>
/// <param name="ProjectId">The project, or null.</param>
/// <param name="AssetId">The login asset, or null.</param>
/// <param name="TargetType">The frozen target type, or null.</param>
/// <param name="ScopeName">The frozen scope name, or null.</param>
/// <param name="DataScope">All or Selected, or null.</param>
/// <param name="OperationCount">The number of operation keys, or null.</param>
/// <param name="ChangeKind">The change kind, or null.</param>
/// <param name="JobId">Slice L3: the link login check job (a login check request only), or null.</param>
/// <param name="SelfApproved">build-simple-approvals: true when the decider is the requester and the tenant does not require a second person; recorded as the "selfApproved" flag of an approval.</param>
public sealed record ProjectLinkAuditFacts(
    Guid? LinkId = null, Guid? RevisionId = null, Guid? ConnectionId = null, Guid? ProjectId = null, Guid? AssetId = null, string? TargetType = null, string? ScopeName = null,
    string? DataScope = null, int? OperationCount = null, string? ChangeKind = null, Guid? JobId = null, bool? SelfApproved = null);

/// <summary>build-simple-approvals: what the link rules need to know about a connection that is still a Draft in the wizard (its first project link is validated against these facts at submission).</summary>
/// <param name="Name">The connection's name.</param>
/// <param name="TypeKey">The type key (rest-api, sql-server, browser, mailbox).</param>
/// <param name="PairTargetType">The Draft revision's credential target type, or null.</param>
/// <param name="PairScopeName">The Draft revision's credential scope name, or null.</param>
/// <param name="MailboxProtocol">imap or graph for a mailbox draft, else null.</param>
/// <param name="Operations">The operations of the Draft definition version's manifest (what a Selected data scope may pick).</param>
public sealed record DraftLinkContext(string Name, string TypeKey, string? PairTargetType, string? PairScopeName, string? MailboxProtocol, IReadOnlyList<ConnectionOperation> Operations);

/// <summary>Collects the audit facts of the current request and writes the REQUIRED record before a change (the host implements it over the audited-endpoint pipeline).</summary>
public interface IProjectLinkAudit
{
    /// <summary>Adds facts to the request's audit record (non-null values only), so a refusal's Denied row and the Granted row carry them.</summary>
    void Describe(ProjectLinkAuditFacts facts);

    /// <summary>Writes the Granted record BEFORE the effect; a failure propagates (nothing is applied; the host answers 503).</summary>
    Task RequireAsync(CancellationToken cancellationToken);
}

/// <summary>Counts requests and changes per user (20 per 10 minutes, in memory per process).</summary>
public interface IProjectLinkRateLimiter
{
    /// <summary>Counts one request or change.</summary>
    /// <param name="userId">The caller.</param>
    /// <returns>False when the user is over the limit (the attempt is not counted).</returns>
    bool TryAcquire(Guid userId);
}
