// File: ProjectLinkViews.cs
// The wire shapes of the project connection link routes (build-project-connections A3) and the service contract the Gateway controller calls. The records serialise with the host's camelCase
// policy; a link's data scope is "all" or "selected" on the wire (the same words the request takes). No view holds a username, password, vault path, secret name, key id, e-mail address or
// request text: logins are shown by their asset name and kind label only, people by display name only ("Unknown user" for someone no longer in the tenant).
// Shapes (brief A3):
//   row               { linkId, project: {id,name}|null, origin, status, login: {assetId,name,scope,kindLabel}|null, dataScope, operationCount, pendingRevisionId, canChange, canWithdraw, canRemove, operations: string[], approvedRevisionId }
//   project-side row  the row plus connection {id,name,typeKey} and usedBy {workflows,intakes}
//   choices           { logins:[{assetId,name,scope,kindLabel,isConnectionLogin}], operations:[{key,displayName,kind}], needsLogin, canAddLogin, addLoginReason, ... }
//   approval view     { linkId, revisionId, status, changeKind, project, connection, destination, login, previousLogin, dataScope, previousDataScope, alsoReaches, requestedBy, requestedAt, canApprove, cannotApproveReason, ... }

namespace AgentPlatform.AgentCatalog.Application.ProjectLinks;

/// <summary>A project as a link shows it.</summary>
/// <param name="Id">The project id.</param>
/// <param name="Name">The project name.</param>
public sealed record LinkProjectView(Guid Id, string Name);

/// <summary>A connection as a project-side row shows it.</summary>
/// <param name="Id">The connection id.</param>
/// <param name="Name">The connection name.</param>
/// <param name="TypeKey">The type key (rest-api, sql-server, browser, mailbox).</param>
public sealed record LinkConnectionView(Guid Id, string Name, string TypeKey);

/// <summary>The facts the login routes need about a connection (revision 3): never a login value.</summary>
/// <param name="Id">The connection id.</param>
/// <param name="Name">The connection name.</param>
/// <param name="TypeKey">The type key (rest-api, sql-server, browser, mailbox).</param>
/// <param name="MailboxProtocol">imap or graph for a mailbox connection (Active revision), else null.</param>
public sealed record LinkConnectionLoginInfo(Guid Id, string Name, string TypeKey, string? MailboxProtocol);

/// <summary>A login (Credential asset) as shown to people: name, where it lives and its kind label. The asset id is null where the caller may not know which asset it is.</summary>
/// <param name="AssetId">The Credential asset id, or null (hidden from a caller without reach to the project).</param>
/// <param name="Name">The asset name, or "Project login" where hidden.</param>
/// <param name="Scope">project (an asset of the link's project) or shared (a tenant-level asset).</param>
/// <param name="KindLabel">SQL login, Website login, Mailbox login, Microsoft 365 app, API credential or Credential.</param>
public sealed record LinkLoginView(Guid? AssetId, string Name, string Scope, string KindLabel);

/// <summary>One link row of the connection side or the project side.</summary>
/// <param name="LinkId">The link.</param>
/// <param name="Project">The project, or null for workflows outside a project.</param>
/// <param name="Origin">Requested or CarriedOver.</param>
/// <param name="Status">Approved, WaitingForApproval or ChangeWaitingForApproval.</param>
/// <param name="Login">The login in force (the approved one; the requested one while the first approval is pending), or null for a connection without a login.</param>
/// <param name="DataScope">all or selected.</param>
/// <param name="OperationCount">How many operations a selected link lists (0 for all).</param>
/// <param name="PendingRevisionId">The open change, or null.</param>
/// <param name="CanChange">The caller may request a change of login or data.</param>
/// <param name="CanWithdraw">The caller may withdraw the open change.</param>
/// <param name="CanRemove">The caller may remove the link.</param>
/// <param name="Operations">The approved revision's Selected operation keys (empty for all, for a link with no approved revision, and for a hidden row, SE-A04).</param>
/// <param name="ApprovedRevisionId">The revision runs use, or null (also null for a hidden row).</param>
/// <param name="AllowSend">build-send-email-step: the shown revision's separate "Send email" permission (false for a hidden row).</param>
public sealed record ProjectLinkRowView(
    Guid LinkId, LinkProjectView? Project, string Origin, string Status, LinkLoginView? Login, string DataScope, int OperationCount, Guid? PendingRevisionId,
    bool CanChange, bool CanWithdraw, bool CanRemove, IReadOnlyList<string> Operations, Guid? ApprovedRevisionId, bool AllowSend = false);

/// <summary>What a project uses a connection for.</summary>
/// <param name="Workflows">Workflows of the project that use the connection.</param>
/// <param name="Intakes">Intakes of the project on the connection.</param>
public sealed record LinkUsedByView(int Workflows, int Intakes);

/// <summary>One row of a project's Connections tab: the link row's members (flat on the wire) plus its connection and usage.</summary>
/// <param name="LinkId">The link.</param>
/// <param name="Project">The project, or null for workflows outside a project.</param>
/// <param name="Origin">Requested or CarriedOver.</param>
/// <param name="Status">Approved, WaitingForApproval or ChangeWaitingForApproval.</param>
/// <param name="Login">The login in force, or null.</param>
/// <param name="DataScope">all or selected.</param>
/// <param name="OperationCount">How many operations a selected link lists.</param>
/// <param name="PendingRevisionId">The open change, or null.</param>
/// <param name="CanChange">The caller may request a change.</param>
/// <param name="CanWithdraw">The caller may withdraw the open change.</param>
/// <param name="CanRemove">The caller may remove the link.</param>
/// <param name="Connection">The connection.</param>
/// <param name="UsedBy">What uses it.</param>
/// <param name="Operations">The approved revision's Selected operation keys (empty for all).</param>
/// <param name="ApprovedRevisionId">The revision runs use, or null.</param>
/// <param name="AllowSend">build-send-email-step: the shown revision's separate "Send email" permission.</param>
public sealed record ProjectSideLinkView(
    Guid LinkId, LinkProjectView? Project, string Origin, string Status, LinkLoginView? Login, string DataScope, int OperationCount, Guid? PendingRevisionId,
    bool CanChange, bool CanWithdraw, bool CanRemove, LinkConnectionView Connection, LinkUsedByView UsedBy, IReadOnlyList<string> Operations, Guid? ApprovedRevisionId, bool AllowSend = false)
{
    /// <summary>Builds the project-side row from the shared row fields.</summary>
    /// <param name="row">The row fields.</param>
    /// <param name="connection">The connection.</param>
    /// <param name="usedBy">What uses it.</param>
    /// <returns>The flat row.</returns>
    public static ProjectSideLinkView From(ProjectLinkRowView row, LinkConnectionView connection, LinkUsedByView usedBy) =>
        new(row.LinkId, row.Project, row.Origin, row.Status, row.Login, row.DataScope, row.OperationCount, row.PendingRevisionId, row.CanChange, row.CanWithdraw, row.CanRemove, connection, usedBy, row.Operations, row.ApprovedRevisionId, row.AllowSend);
}

/// <summary>A connection a project may still be linked to.</summary>
/// <param name="ConnectionId">The connection.</param>
/// <param name="Name">Its name.</param>
/// <param name="TypeKey">Its type key.</param>
/// <param name="Target">Its target in plain words, or null.</param>
public sealed record LinkableConnectionView(Guid ConnectionId, string Name, string TypeKey, string? Target);

/// <summary>One login the picker offers.</summary>
/// <param name="AssetId">The Credential asset.</param>
/// <param name="Name">Its name.</param>
/// <param name="Scope">project or shared.</param>
/// <param name="KindLabel">Its kind label.</param>
/// <param name="IsConnectionLogin">True for the login the connection itself uses (offered first).</param>
public sealed record LinkChoiceLoginView(Guid AssetId, string Name, string Scope, string KindLabel, bool IsConnectionLogin);

/// <summary>One operation the data step offers.</summary>
/// <param name="Key">The operation key.</param>
/// <param name="DisplayName">The name shown.</param>
/// <param name="Kind">Table, View, Query or Operation.</param>
/// <param name="KindLabel">D6 (project connections b): Table, View, Indexed view, Materialized view, Query, "Table or view" (a legacy table or view), or the same as Kind for others.</param>
public sealed record LinkChoiceOperationView(string Key, string DisplayName, string Kind, string? KindLabel = null);

/// <summary>One operation a Selected scope lists in the link APPROVAL view (SE-B19): the choice fields plus what it returns and what it reads, so the approver knows what a granted key reads.</summary>
/// <param name="Key">The operation key.</param>
/// <param name="DisplayName">The name shown.</param>
/// <param name="Kind">Table, View, Query or Operation.</param>
/// <param name="KindLabel">Table, View, Indexed view, Materialized view, Query, "Table or view" (a legacy table or view), or the same as Kind for others.</param>
/// <param name="Description">What the operation returns (as the connection's author wrote it); null when none.</param>
/// <param name="ReadsFrom">For a Relational operation the names it reads (a table's own object, a query's parsed sources); null for others. A display aid, never an authority.</param>
public sealed record LinkScopeOperationView(string Key, string DisplayName, string Kind, string? KindLabel = null, string? Description = null, IReadOnlyList<string>? ReadsFrom = null);

/// <summary>One data item that exists only in the connection's Draft (D6): shown disabled with "(waiting for approval)"; never offered to a request.</summary>
/// <param name="Key">The operation key.</param>
/// <param name="DisplayName">The name shown.</param>
/// <param name="KindLabel">The kind label.</param>
public sealed record LinkWaitingOperationView(string Key, string DisplayName, string KindLabel);

/// <summary>The Link screen's choices for one (connection, project).</summary>
/// <param name="Logins">The project's and the shared Credential assets the kind rule accepts, the connection's own login first.</param>
/// <param name="Operations">The connection's operations (empty for Browser and Mailbox).</param>
/// <param name="NeedsLogin">True when the connection takes a login (it has a credential pair or implies a target type).</param>
/// <param name="CanAddLogin">True when "Add a new login" is possible for this connection type on this platform.</param>
/// <param name="AddLoginReason">The fixed code when it is not (LOGIN_TYPE_NOT_SUPPORTED), else null.</param>
/// <param name="ConnectionName">The connection name.</param>
/// <param name="ConnectionTypeKey">The connection type key.</param>
/// <param name="OfferedKindLabel">The kind label offered ("SQL login"), for "Only SQL login logins are offered, because this is a sql-server connection".</param>
/// <param name="Destination">The destination in plain words, or null.</param>
/// <param name="OfferedKind">The kind code a new login for this connection takes (UsernamePassword, Microsoft365App or ApiCredential), or null when the connection takes no login.</param>
/// <param name="WaitingOperations">D6: the keys that exist only in the connection's Draft version (waiting for approval), empty when none.</param>
public sealed record LinkChoicesView(
    IReadOnlyList<LinkChoiceLoginView> Logins, IReadOnlyList<LinkChoiceOperationView> Operations, bool NeedsLogin, bool CanAddLogin, string? AddLoginReason,
    string ConnectionName, string ConnectionTypeKey, string? OfferedKindLabel, string? Destination, string? OfferedKind = null, IReadOnlyList<LinkWaitingOperationView>? WaitingOperations = null);

/// <summary>The answer to a request or a change.</summary>
/// <param name="LinkId">The link.</param>
/// <param name="RevisionId">The new Pending revision.</param>
/// <param name="Status">WaitingForApproval.</param>
public sealed record LinkRequestedView(Guid LinkId, Guid RevisionId, string Status);

/// <summary>A data scope as the approval view shows it.</summary>
/// <param name="Mode">all or selected.</param>
/// <param name="Operations">The operations a selected scope lists (names and kinds; keys the connection no longer offers show with their key as name).</param>
/// <param name="TotalOperations">How many operations the connection offers now.</param>
public sealed record LinkDataScopeView(string Mode, IReadOnlyList<LinkScopeOperationView> Operations, int TotalOperations);

/// <summary>One "That login also reaches" line.</summary>
/// <param name="ConnectionName">The connection.</param>
/// <param name="ProjectName">The project for a link, or null.</param>
/// <param name="Via">link or connection.</param>
public sealed record LinkAlsoReachesView(string ConnectionName, string? ProjectName, string Via);

/// <summary>A person as the approval view shows them: a display name only.</summary>
/// <param name="DisplayName">The display name, or "Unknown user".</param>
public sealed record LinkPersonView(string DisplayName);

/// <summary>The approval view of one revision.</summary>
/// <param name="LinkId">The link.</param>
/// <param name="RevisionId">The revision.</param>
/// <param name="Status">Pending, Approved, Superseded, Rejected or Withdrawn.</param>
/// <param name="ChangeKind">Create, ChangeLogin, ChangeData, ChangeLoginAndData or CarriedOver.</param>
/// <param name="Project">The project, or null for workflows outside a project.</param>
/// <param name="Connection">The connection.</param>
/// <param name="Destination">The destination in plain words, or null.</param>
/// <param name="Login">The requested login, or null.</param>
/// <param name="LoginOrigin">"Project login of &lt;project&gt;", "Shared login" or "This connection's own login" (SE-P01); null without a login.</param>
/// <param name="PreviousLogin">The login of the approved revision before this one, or null.</param>
/// <param name="DataScope">The requested data scope.</param>
/// <param name="PreviousDataScope">The approved revision's data scope, or null for a first request.</param>
/// <param name="AlsoReaches">Every other connection and link the login's pair reaches.</param>
/// <param name="RequestedBy">Who requested it.</param>
/// <param name="RequestedAt">When.</param>
/// <param name="CanApprove">The caller may approve it now.</param>
/// <param name="CannotApproveReason">A plain reason when not, else null.</param>
/// <param name="LoginCheck">Slice L3: the evidence of the revision's login (always present; a connection that is not Relational reports notChecked and cannotCheckCode NOT_RELATIONAL).</param>
/// <param name="ApprovalBlocked">Slice L3: true while approving would be refused because the login can change data or was never checked (only for a Pending revision of a Relational connection whose scope can use queries).</param>
/// <param name="ApprovalBlockedCode">WRITABLE_LOGIN_NOT_ALLOWED while blocked, else null.</param>
/// <param name="ApprovalBlockedMessage">The fixed sentence while blocked, else null.</param>
/// <param name="AllowSend">build-send-email-step: whether this revision lets the project send email through the connection.</param>
/// <param name="PreviousAllowSend">The approved revision's send permission before this one, or null for a first request.</param>
public sealed record LinkRevisionView(
    Guid LinkId, Guid RevisionId, string Status, string ChangeKind, LinkProjectView? Project, LinkConnectionView Connection, string? Destination, LinkLoginView? Login, string? LoginOrigin,
    LinkLoginView? PreviousLogin, LinkDataScopeView DataScope, LinkDataScopeView? PreviousDataScope, IReadOnlyList<LinkAlsoReachesView> AlsoReaches, LinkPersonView RequestedBy,
    DateTime RequestedAt, bool CanApprove, string? CannotApproveReason, LinkLoginCheckView? LoginCheck = null, bool ApprovalBlocked = false, string? ApprovalBlockedCode = null, string? ApprovalBlockedMessage = null, bool AllowSend = false, bool? PreviousAllowSend = null);

/// <summary>Slice L3: the evidence block of the link revision view.</summary>
/// <param name="Verdict">readOnly, canWrite, unchecked or notChecked.</param>
/// <param name="CheckedAt">When the matching check finished (UTC), or null.</param>
/// <param name="JobOpen">True when a test or check of the connection is running.</param>
/// <param name="CanCheck">True when a check can be requested now.</param>
/// <param name="CannotCheckCode">The fixed code when not (NOT_RELATIONAL, CONNECTION_ARCHIVED, CONNECTION_NOT_ACTIVE, LINK_LOGIN_NOT_AVAILABLE, JOB_OPEN), else null.</param>
public sealed record LinkLoginCheckView(string Verdict, DateTime? CheckedAt, bool JobOpen, bool CanCheck, string? CannotCheckCode);

/// <summary>Slice L3: the answer of POST login-checks: <c>{ jobId }</c>.</summary>
/// <param name="JobId">The Pending job.</param>
public sealed record LinkLoginCheckAccepted(Guid JobId);

/// <summary>Slice L3: the answer of GET login-checks/{jobId}: <c>{ status, outcomeCode, message, checkedAt, verdict }</c>.</summary>
/// <param name="Status">Pending, Running, Completed, Failed or Expired.</param>
/// <param name="OutcomeCode">OK or the stable code; null while open.</param>
/// <param name="Message">Fixed text for a failure code; null for OK and while open.</param>
/// <param name="CheckedAt">When the job finished (UTC), or null.</param>
/// <param name="Verdict">readOnly, canWrite, unchecked or none (the job did not complete OK for a target).</param>
public sealed record LinkLoginCheckStatusView(string Status, string? OutcomeCode, string? Message, DateTime? CheckedAt, string Verdict);

/// <summary>One entry of the approvals queue.</summary>
/// <param name="LinkId">The link.</param>
/// <param name="RevisionId">The revision.</param>
/// <param name="ChangeKind">The change kind.</param>
/// <param name="Project">The project, or null.</param>
/// <param name="Connection">The connection.</param>
/// <param name="Login">The requested login, or null.</param>
/// <param name="RequestedBy">Who requested it.</param>
/// <param name="RequestedAt">When.</param>
/// <param name="IsOwnRequest">True when the caller requested it (they cannot approve it).</param>
public sealed record LinkPendingView(
    Guid LinkId, Guid RevisionId, string ChangeKind, LinkProjectView? Project, LinkConnectionView Connection, LinkLoginView? Login, LinkPersonView RequestedBy, DateTime RequestedAt, bool IsOwnRequest);

/// <summary>A request to create a link.</summary>
/// <param name="ConnectionId">The connection.</param>
/// <param name="ProjectId">The project, or null for workflows outside a project (tenant Admin only).</param>
/// <param name="CredentialAssetId">The login, or null for a connection without a login.</param>
/// <param name="DataScope">all or selected.</param>
/// <param name="Operations">The operation keys of a selected scope.</param>
/// <param name="AllowSend">build-send-email-step: also allow the project to SEND email through the connection (a mailbox connection that can send); omitted means false.</param>
public sealed record CreateLinkCommand(Guid ConnectionId, Guid? ProjectId, Guid? CredentialAssetId, string? DataScope, IReadOnlyList<string?>? Operations, bool? AllowSend = null);

/// <summary>A request to change a link's login and/or data.</summary>
/// <param name="CredentialAssetId">The login after the change (the same asset when only data changes), or null for a connection without a login.</param>
/// <param name="DataScope">all or selected.</param>
/// <param name="Operations">The operation keys of a selected scope.</param>
/// <param name="AllowSend">build-send-email-step: the send permission after the change; omitted keeps the approved revision's value.</param>
public sealed record ChangeLinkCommand(Guid? CredentialAssetId, string? DataScope, IReadOnlyList<string?>? Operations, bool? AllowSend = null);

/// <summary>The service the Gateway controller calls. Every method takes tenant and user from the validated principal (never from the request) and refuses with <see cref="Domain.Exceptions.ProjectConnectionLinkException"/>.</summary>
public interface IProjectConnectionLinkService
{
    /// <summary>The connection side: every link of a connection (404 for a caller with neither connectors.manage nor connectors.publish).</summary>
    Task<IReadOnlyList<ProjectLinkRowView>> ListForConnectionAsync(Guid connectionId, CancellationToken cancellationToken);

    /// <summary>The project side: the project's links with connection and usage (404 for an unreachable project).</summary>
    Task<IReadOnlyList<ProjectSideLinkView>> ListForProjectAsync(Guid projectId, CancellationToken cancellationToken);

    /// <summary>SE-A05: the name and type key of a connection of the caller's tenant, read server-side (the login routes derive a project login's scope from them); null when unknown or archived.</summary>
    Task<LinkConnectionView?> FindConnectionIdentityAsync(Guid connectionId, CancellationToken cancellationToken);

    /// <summary>Revision 3: the name, type key and (for a mailbox) protocol of a connection of the caller's tenant, read server-side (the login routes derive the scope and check the kind from them); null when unknown or archived.</summary>
    Task<LinkConnectionLoginInfo?> FindConnectionLoginInfoAsync(Guid connectionId, CancellationToken cancellationToken);

    /// <summary>The connections a project may still link to (project admins only).</summary>
    Task<IReadOnlyList<LinkableConnectionView>> ListLinkableConnectionsAsync(Guid projectId, CancellationToken cancellationToken);

    /// <summary>The Link screen's logins and operations (project admins only; no project means a tenant Admin).</summary>
    Task<LinkChoicesView> GetChoicesAsync(Guid connectionId, Guid? projectId, CancellationToken cancellationToken);

    /// <summary>Requests a new link (a Pending first revision).</summary>
    Task<LinkRequestedView> RequestAsync(CreateLinkCommand command, CancellationToken cancellationToken);

    /// <summary>Requests a change of a link's login and/or data (a Pending revision; the approved one stays in force).</summary>
    Task<LinkRequestedView> ChangeAsync(Guid linkId, ChangeLinkCommand command, CancellationToken cancellationToken);

    /// <summary>
    /// build-simple-approvals: validates the first project link a maker asks for while submitting a Draft connection (project admin through the one project-access policy, login and data scope by the same
    /// rules as <see cref="RequestAsync"/>, against the Draft connection's facts) and returns the new link with its Pending first revision for the submission's transaction to insert. Writes nothing.
    /// </summary>
    Task<NewLinkRequest> PrepareDraftLinkAsync(Guid connectionId, DraftLinkContext draft, AgentPlatform.AgentCatalog.Application.Connectors.Wizard.SubmissionLinkRequest request, CancellationToken cancellationToken);

    /// <summary>The approval view of a revision (connectors.publish).</summary>
    Task<LinkRevisionView> GetRevisionAsync(Guid revisionId, CancellationToken cancellationToken);

    /// <summary>The tenant's Pending revisions (connectors.publish).</summary>
    Task<IReadOnlyList<LinkPendingView>> ListPendingAsync(CancellationToken cancellationToken);

    /// <summary>How many Pending revisions the caller could decide: zero without connectors.publish, otherwise the tenant's Pending revisions the caller did not request themselves (approval counts).</summary>
    Task<int> CountPendingForMeAsync(CancellationToken cancellationToken, Guid? projectId = null);

    /// <summary>Slice L3: requests a write-rights check of a link revision's own login (connectors.publish); the Runner connects with that login and reads rights only.</summary>
    Task<LinkLoginCheckAccepted> RequestLoginCheckAsync(Guid revisionId, CancellationToken cancellationToken);

    /// <summary>Slice L3: reads a login check job of a link revision (connectors.publish); any miss is the one 404.</summary>
    Task<LinkLoginCheckStatusView> GetLoginCheckAsync(Guid revisionId, Guid jobId, CancellationToken cancellationToken);

    /// <summary>Approves a revision (connectors.publish, never the requester).</summary>
    Task ApproveAsync(Guid revisionId, string? comment, CancellationToken cancellationToken);

    /// <summary>Rejects a revision (connectors.publish, never the requester).</summary>
    Task RejectAsync(Guid revisionId, string? comment, CancellationToken cancellationToken);

    /// <summary>Withdraws a Pending revision (its requester or a tenant Admin).</summary>
    Task WithdrawAsync(Guid revisionId, CancellationToken cancellationToken);

    /// <summary>Removes a link (a project admin of the project, a tenant Admin or a connectors.publish holder); no approval.</summary>
    Task RemoveAsync(Guid linkId, CancellationToken cancellationToken);
}
