// File: WizardModels.cs
// The records and the persistence PORTS of the connection wizard's authoring side (build-connection-wizard part A2):
//   * the one-transaction SAVE of an owned definition, its Draft version and the connection's Draft revision (IConnectionWizardStore);
//   * the ONE APPROVAL: submissions with their content hashes, the locked approval transaction, the withdraw and the read model with the generated definition diff, the revision
//     diff, the credential host line and the contributors (IConnectionApprovalStore);
//   * import by URL: the job rows the Runner claims (ISpecImportStore);
//   * the audit port of the wizard's Platform API events (IConnectionWizardAudit).
// The records are also the JSON bodies of the Gateway routes, so none holds a secret: a revision holds a base URL, parameters and a credential target and scope NAME only.

using System.Text.Json;

namespace AgentPlatform.AgentCatalog.Application.Connectors.Wizard;

/// <summary>What the wizard saves: the connection facts and the Discover choices (or an explicit manifest).</summary>
/// <param name="ConnectionId">The connection to update, or null to create one.</param>
/// <param name="TypeKey">The connection type key (rest-api).</param>
/// <param name="Name">The connection name (tenant-unique); also the display name of the generated definition.</param>
/// <param name="Description">The description.</param>
/// <param name="BaseUrl">The base URL (C21).</param>
/// <param name="CredentialTargetType">HttpApi when a credential is picked, else null.</param>
/// <param name="CredentialScopeName">The picked credential scope NAME, or null.</param>
/// <param name="MaxRecordsPerCall">The record cap, or null for 1,000.</param>
/// <param name="ParametersJson">Connection parameters as JSON text, or null for {}.</param>
/// <param name="Auth">The manifest auth block chosen in Details (type and placement), or null for none.</param>
/// <param name="Operations">The operations ticked in Discover; empty is allowed while the user is still on Details.</param>
/// <param name="ManifestJson">An explicit manifest (an import result or an Advanced edit) used INSTEAD of generating one from <paramref name="Operations"/>; null to generate.</param>
/// <param name="Relational">SQL Server (relational engine): the connection details (server, port, database, encryption, cost guard). BaseUrl, parameters and record cap do not apply. No secret member exists.</param>
/// <param name="DiscoverySelection">SQL Server: the completed Discover job and the operation keys the user ticked; the manifest is generated from that job's proposal.</param>
/// <param name="Mailbox">Mailbox (build-email-intake): the mailbox details (protocol, server, port, security, Graph mailbox address). BaseUrl, parameters and record cap do not apply. No secret member exists.</param>
/// <param name="Browser">Browser (build-browser-connection-wizard): the start URL, session mode and evidence settings; the service derives the revision base URL and parameters from them (BaseUrl and ParametersJson of the request are ignored). No secret member exists.</param>
public sealed record WizardSaveRequest(
    Guid? ConnectionId, string TypeKey, string Name, string? Description, string BaseUrl, string? CredentialTargetType, string? CredentialScopeName,
    int? MaxRecordsPerCall, string? ParametersJson, JsonElement? Auth, IReadOnlyList<WizardOperation>? Operations, string? ManifestJson,
    RelationalDetailsInput? Relational = null, RelationalDiscoverySelection? DiscoverySelection = null, MailboxDetailsInput? Mailbox = null, BrowserDetailsInput? Browser = null);

/// <summary>What a wizard save returns.</summary>
/// <param name="ConnectionId">The connection.</param>
/// <param name="RevisionId">Its Draft revision.</param>
/// <param name="DefinitionId">The owned definition.</param>
/// <param name="DefinitionVersionId">The Draft definition version, or null when the definition did not change (the published manifest already matches).</param>
/// <param name="RevisionRowVersion">The Draft revision's concurrency token.</param>
/// <param name="Created">True when the call created the connection.</param>
/// <param name="CredentialApprovedForDestination">True when the Draft names a credential scope that is already approved for EXACTLY this revision's destination, so a Test or Discover needs no early submission (the shared binding rule's ApprovedDestination case). Set by the service after the save; false otherwise and when no policy is composed.</param>
public sealed record WizardSaveResult(Guid ConnectionId, Guid RevisionId, Guid DefinitionId, Guid? DefinitionVersionId, string RevisionRowVersion, bool Created, bool CredentialApprovedForDestination = false);

/// <summary>What the service hands the store for one transactional save (already validated).</summary>
/// <param name="ConnectionId">The connection to update, or null to create one.</param>
/// <param name="Name">The trimmed name.</param>
/// <param name="Description">The description (never null).</param>
/// <param name="NewDefinition">The identity of the definition to create (only when <paramref name="ConnectionId"/> is null).</param>
/// <param name="Engine">The engine type the manifest declares (an owned definition keeps the engine it was created with: a mismatch is a conflict).</param>
/// <param name="Provider">The provider the manifest declares.</param>
/// <param name="ManifestJson">The validated manifest.</param>
/// <param name="Content">The validated revision content.</param>
/// <param name="RelationalDetails">SQL Server: the validated details written to the revision in the same transaction (null for other engines).</param>
/// <param name="MailboxDetails">Mailbox: the validated details written to the revision in the same transaction (null for other engines).</param>
public sealed record WizardSaveCommand(
    Guid? ConnectionId, string Name, string Description, NewDefinition? NewDefinition, string Engine, string Provider, string ManifestJson, ConnectionRevisionContent Content,
    RelationalDetailsRecord? RelationalDetails = null, MailboxDetailsRecord? MailboxDetails = null);

/// <summary>Persistence of the wizard save: one SQL transaction over definition, version, connection and revision.</summary>
public interface IConnectionWizardStore
{
    /// <summary>
    /// In ONE transaction: for a new connection insert the definition, its first Draft version, the connection, its first Draft revision and set the definition's owner; for an
    /// existing one lock the connection, require that its definition is OWNED by it (else conflict DEFINITION_NOT_OWNED), update the name and description, save the owned Draft
    /// version (or insert the next one) when the manifest differs from the published one, and save the Draft revision. A taken name or key is a conflict; anything that fails
    /// rolls the whole save back.
    /// </summary>
    Task<WizardSaveResult> SaveDraftAsync(Guid tenantId, Guid userId, WizardSaveCommand command, CancellationToken cancellationToken);
}

/// <summary>One approval request of a connection.</summary>
/// <param name="SubmissionId">The submission.</param>
/// <param name="ConnectionId">The connection.</param>
/// <param name="RevisionId">The Draft revision submitted.</param>
/// <param name="DefinitionVersionId">The owned definition's Draft version submitted, or null when the definition did not change.</param>
/// <param name="ManifestSha256">SHA-256 of the manifest that will be in force after approval.</param>
/// <param name="RevisionSha256">SHA-256 of the canonical revision content.</param>
/// <param name="SubmittedBy">The submitter.</param>
/// <param name="SubmittedAt">When.</param>
/// <param name="Status">Pending, Approved, Superseded or Withdrawn.</param>
/// <param name="DecidedBy">The approver, the withdrawing user, or (Superseded) the submitter.</param>
/// <param name="DecidedAt">When decided.</param>
public sealed record SubmissionRecord(
    Guid SubmissionId, Guid ConnectionId, Guid RevisionId, Guid? DefinitionVersionId, string ManifestSha256, string RevisionSha256, Guid SubmittedBy, DateTime SubmittedAt,
    string Status, Guid? DecidedBy, DateTime? DecidedAt);

/// <summary>The rows a submission, its approval and its read model are computed from, read together.</summary>
/// <param name="Submission">The submission, or null when computing a NEW submission (no row yet).</param>
/// <param name="Connection">The connection.</param>
/// <param name="Revision">The Draft revision (or the submitted one).</param>
/// <param name="ActiveRevision">The connection's Active revision, or null.</param>
/// <param name="DraftVersion">The owned definition's Draft version, or null.</param>
/// <param name="PublishedVersion">The owned definition's newest Published version, or null.</param>
/// <param name="Contributors">Every user who saved any part of the Draft revision.</param>
/// <param name="DefinitionOwned">True when the connection's definition is owned by this connection.</param>
/// <param name="PersonNames">Display names (never e-mail addresses) of the submitter and the contributors who belong to the caller's tenant, by user id; null when not read.</param>
/// <param name="RelationalDetails">The relational details of <paramref name="Revision"/> (part of the revision content and of its hash), or null for a non-relational connection.</param>
/// <param name="ActiveRelationalDetails">The relational details of <paramref name="ActiveRevision"/>, for the approver's diff, or null.</param>
/// <param name="MailboxDetails">The mailbox details of <paramref name="Revision"/> (part of the revision content and of its hash), or null for a non-mailbox connection.</param>
/// <param name="ActiveMailboxDetails">The mailbox details of <paramref name="ActiveRevision"/>, for the approver's diff, or null.</param>
/// <param name="EverPublishedManifests">SE-B10: the manifests of every version of the owned definition with PublishedAt set, oldest first, read in the same transaction as the bundle (under the definition lock at approval); null when there is no Draft version to check.</param>
/// <param name="WriteRights">SE-B11: the newest known write-rights result for the revision being activated (a Connection Test of the revision, or a query test on the Active revision when it has the same login and server); null when there is none.</param>
public sealed record SubmissionBundle(
    SubmissionRecord? Submission, ConnectionSummary Connection, ConnectionRevisionRecord Revision, ConnectionRevisionRecord? ActiveRevision,
    DefinitionVersionRecord? DraftVersion, DefinitionVersionRecord? PublishedVersion, IReadOnlyList<Guid> Contributors, bool DefinitionOwned,
    IReadOnlyDictionary<Guid, string>? PersonNames = null, RelationalDetailsRecord? RelationalDetails = null, RelationalDetailsRecord? ActiveRelationalDetails = null,
    MailboxDetailsRecord? MailboxDetails = null, MailboxDetailsRecord? ActiveMailboxDetails = null,
    IReadOnlyList<string>? EverPublishedManifests = null, WriteRightsFact? WriteRights = null);

/// <summary>A person in the approver's view: the user id and the display name.</summary>
/// <param name="UserId">The user id.</param>
/// <param name="DisplayName">The display name; "Unknown user" when the person is no longer in the tenant.</param>
public sealed record PersonRef(Guid UserId, string DisplayName);

/// <summary>The hashes of a bundle's content.</summary>
/// <param name="ManifestSha256">Of the manifest in force after approval.</param>
/// <param name="RevisionSha256">Of the canonical revision content.</param>
public sealed record SubmissionHashes(string ManifestSha256, string RevisionSha256);

/// <summary>Persistence of submissions and the atomic approval.</summary>
public interface IConnectionApprovalStore
{
    /// <summary>Reads the bundle of the connection's current Draft (no submission), or null when the connection is missing, foreign, or has no Draft revision.</summary>
    Task<SubmissionBundle?> ReadDraftBundleAsync(Guid tenantId, Guid connectionId, CancellationToken cancellationToken);

    /// <summary>Reads the bundle of one submission (tenant filtered), or null.</summary>
    Task<SubmissionBundle?> ReadSubmissionBundleAsync(Guid tenantId, Guid submissionId, CancellationToken cancellationToken);

    /// <summary>The newest submission of the connection (any status), or null.</summary>
    Task<Guid?> FindLatestSubmissionIdAsync(Guid tenantId, Guid connectionId, CancellationToken cancellationToken);

    /// <summary>
    /// Under the connection lock: re-read the Draft bundle, require the definition to be owned (DEFINITION_NOT_OWNED), no Pending submission (SUBMISSION_ALREADY_PENDING, naming who
    /// submitted it) and that <paramref name="verify"/> still accepts the locked rows (the hashes the caller audited), then insert the Pending submission.
    /// When <paramref name="replaceSubmissionId"/> names the Pending submission and <paramref name="mayReplace"/> still accepts it over the LOCKED rows, that submission is marked
    /// Superseded (decided by <paramref name="userId"/>) in the same transaction as the insert, so there is never a moment with none or two Pending.
    /// </summary>
    /// <remarks>
    /// build-simple-approvals: when <paramref name="link"/> is given, the link row and its Pending first revision (requested by <paramref name="userId"/>) are inserted in the SAME transaction and tied to the new
    /// submission (connectors.ConnectionSubmissionLinks); one Approve activates both, and withdrawing or superseding the submission withdraws the link revision (trigger).
    /// </remarks>
    Task<SubmissionRecord> InsertSubmissionAsync(
        Guid tenantId, Guid userId, Guid connectionId, Guid submissionId, Func<SubmissionBundle, bool> verify, Func<SubmissionBundle, SubmissionHashes> hash,
        Guid? replaceSubmissionId, Func<SubmissionBundle, bool> mayReplace, CancellationToken cancellationToken, AgentPlatform.AgentCatalog.Application.ProjectLinks.NewLinkRequest? link = null);

    /// <summary>build-simple-approvals: reads the project link tied to a submission (tenant filtered), or null when the submission carries none.</summary>
    Task<SubmissionLinkView?> FindSubmissionLinkAsync(Guid tenantId, Guid submissionId, CancellationToken cancellationToken);

    /// <summary>The tenant's users who hold <paramref name="permissionCode"/> through their personas (the grant chain the permission checker reads), with display names only; never e-mail.</summary>
    Task<IReadOnlyList<PersonRef>> ListUsersWithPermissionAsync(Guid tenantId, string permissionCode, CancellationToken cancellationToken);

    /// <summary>
    /// ONE transaction: lock the connection, then the definition version, then the revision; compare the revision row version (stale conflict); run <paramref name="validate"/> over
    /// the locked rows (it throws on any refusal); then publish the definition version (when the submission names one), supersede the old Active revision, activate the revision,
    /// move the pointer and mark the submission Approved by <paramref name="approverId"/>.
    /// build-simple-approvals: when the submission carries a tied project link, the same transaction then approves that link revision (the link rules re-check, <paramref name="linkValidate"/>, run over the rows
    /// the activation just wrote); any refusal rolls back the whole approval (409 LINK_CHANGED or the link's own code).
    /// </summary>
    Task ApproveAsync(
        Guid tenantId, Guid approverId, Guid submissionId, byte[] expectedRowVersion, Action<SubmissionBundle> validate, CancellationToken cancellationToken,
        Func<AgentPlatform.AgentCatalog.Application.ProjectLinks.ApprovalSnapshot, string?>? linkValidate = null);

    /// <summary>Marks a Pending submission Withdrawn by <paramref name="userId"/>. Not found when missing or foreign; conflict when it is not Pending.</summary>
    Task WithdrawAsync(Guid tenantId, Guid userId, Guid submissionId, CancellationToken cancellationToken);

    /// <summary>
    /// Reads the extra facts of the approver's view (build-project-connections-b D7): the connection's finished query tests, how many live links list each of <paramref name="linkKeys"/>, and the
    /// published tools pinned to each of <paramref name="removedKeys"/>. Tenant filtered; names and numbers only.
    /// </summary>
    Task<ApprovalViewFacts> ReadViewFactsAsync(Guid tenantId, Guid connectionId, IReadOnlyCollection<string> linkKeys, IReadOnlyCollection<string> removedKeys, CancellationToken cancellationToken);
}

/// <summary>One operation of a generated definition, for the diff.</summary>
/// <param name="Key">The operation key.</param>
/// <param name="Method">GET or HEAD.</param>
/// <param name="Path">The path template.</param>
/// <param name="Change">added, removed, changed or unchanged.</param>
/// <param name="Kind">Relational only (null for HTTP): readTable, approvedQuery or describeSchema.</param>
/// <param name="ObjectKind">Relational readTable only: table, view, indexedView or materializedView; null for a legacy table or view.</param>
/// <param name="SchemaObject">readTable only: schema.name.</param>
/// <param name="Sql">approvedQuery only: the full SQL text; null for callers without connectors.manage or connectors.publish (SE-B14).</param>
/// <param name="Parameters">approvedQuery only: the declared inputs.</param>
/// <param name="Columns">Relational: the declared result columns (name, type, sensitive).</param>
/// <param name="ReadsFrom">approvedQuery only: names the query reads; null for callers without connectors.manage or connectors.publish (SE-B14).</param>
/// <param name="TestedAt">approvedQuery only: when this exact SQL text with these exact declarations last ran OK as a query test on this connection (by anyone); null = never. Display only.</param>
/// <param name="ColumnsAdded">readTable only: the columns this version adds under an unchanged key and how many project links picked the key (SE-B10).</param>
/// <param name="PinnedTools">Removed Relational operations only (SE-B18): the published tools pinned to the key; they keep running after approval.</param>
/// <param name="DisplayName">Relational: the name agents and steps see.</param>
/// <param name="Description">Relational: what it returns.</param>
/// <param name="KindLabel">Relational: Table, View, Indexed view, Materialized view, Table or view (legacy) or Query.</param>
public sealed record OperationDiff(
    string Key, string Method, string Path, string Change, string? Kind = null, string? ObjectKind = null, string? SchemaObject = null, string? Sql = null,
    IReadOnlyList<Data.DataItemInput>? Parameters = null, IReadOnlyList<Data.DataItemColumn>? Columns = null, IReadOnlyList<string>? ReadsFrom = null, DateTime? TestedAt = null,
    ColumnsAddedDiff? ColumnsAdded = null, IReadOnlyList<PinnedToolRef>? PinnedTools = null, string? DisplayName = null, string? Description = null, string? KindLabel = null);

/// <summary>The columns a readTable gains under an unchanged key (SE-B10) and how many project links picked that key.</summary>
/// <param name="Columns">The added column names.</param>
/// <param name="LinkCount">Live Selected link revisions (Pending or Approved) that list the key.</param>
public sealed record ColumnsAddedDiff(IReadOnlyList<string> Columns, int LinkCount);

/// <summary>SE-B11: the write-rights fact the approver sees next to queries.</summary>
/// <param name="Checked">True when the probe ran and answered.</param>
/// <param name="LoginCanWrite">True when the login can change data (write, alter, execute or sysadmin).</param>
/// <param name="CheckedAt">When the check finished (UTC).</param>
public sealed record SubmissionWriteRights(bool Checked, bool LoginCanWrite, DateTime CheckedAt);

/// <summary>The generated definition as the approver sees it: the whole manifest when new, otherwise the difference against the current Published version.</summary>
/// <param name="Kind">new (no Published version yet), changed, unchanged (the Draft equals the Published one) or none (the definition did not change).</param>
/// <param name="AuthBefore">The auth type of the Published version, or null.</param>
/// <param name="AuthAfter">The auth type that will be in force.</param>
/// <param name="Operations">Every operation with its change, removed ones included (their methods shown).</param>
/// <param name="ManifestJson">The manifest that will be in force (the Draft's, or the Published one).</param>
public sealed record DefinitionDiff(string Kind, string? AuthBefore, string? AuthAfter, IReadOnlyList<OperationDiff> Operations, string ManifestJson);

/// <summary>One changed field of a revision.</summary>
/// <param name="Field">baseUrl, credentialScope, parameters or maxRecordsPerCall.</param>
/// <param name="Before">The Active revision's value, or null when there is none.</param>
/// <param name="After">The submitted value.</param>
public sealed record RevisionChange(string Field, string? Before, string? After);

/// <summary>The line about the credential the approver reads.</summary>
/// <param name="Scope">The credential scope name, or null for none.</param>
/// <param name="Host">The host and port the credential would be sent to.</param>
/// <param name="HostStatus">listed (the credential goes only to this connection's destination), notListed (cannot be bound to this destination, or already approved for a different one) or noCredential.</param>
/// <param name="Text">The sentence the Console shows.</param>
/// <param name="ServerApproved">True when the shared binding rule says the credential scope is already approved for exactly this revision's destination (information only: the second-person approval stays required).</param>
/// <param name="LoginReplacedAt">SE-L01: when the stored login behind the credential was last replaced after its first write; null when never replaced (or not a login registered from the Console).</param>
/// <param name="LoginReplacedByName">SE-L01: the display name (never an e-mail address) of the person who replaced it; null with <paramref name="LoginReplacedAt"/>.</param>
/// <param name="LoginOrigin">build-project-connections SE-P16: "Project login of &lt;project&gt;" when the submitted pair is a login added for a project; otherwise null.</param>
/// <param name="ProjectLinksAffected">build-project-connections SE-P07: how many live project links use the connection's CURRENT login and will stop when this revision (which changes the pair) is approved; 0 otherwise.</param>
/// <param name="ProjectLinksText">The sentence for <paramref name="ProjectLinksAffected"/> ("N project links use the current login and will stop until re-linked."), or null when 0.</param>
public sealed record CredentialLine(string? Scope, string? Host, string HostStatus, string Text, bool ServerApproved = false, DateTime? LoginReplacedAt = null, string? LoginReplacedByName = null, string? LoginOrigin = null, int ProjectLinksAffected = 0, string? ProjectLinksText = null);

/// <summary>The approver's view of one submission.</summary>
/// <param name="Submission">The submission.</param>
/// <param name="ChangedSinceSubmitted">True when the current Draft no longer hashes to what was submitted (the submission is Superseded or about to be).</param>
/// <param name="Definition">The generated definition diff.</param>
/// <param name="Revision">The revision differences against the Active revision (every field when there is none).</param>
/// <param name="Credential">The credential host line.</param>
/// <param name="Contributors">User ids of everyone who saved any part, plus the submitter.</param>
/// <param name="ManifestSha256">The manifest hash the approver must echo.</param>
/// <param name="RevisionSha256">The revision hash the approver must echo.</param>
/// <param name="RevisionRowVersion">The Draft revision's token (the If-Match of the approval).</param>
/// <param name="SubmitterName">The submitter's display name.</param>
/// <param name="ContributorNames">The same people as <paramref name="Contributors"/>, in the same order, with display names.</param>
/// <param name="AwaitingDiscovery">
/// True when a Pending SQL Server submission still carries the discovery placeholder (no table or view chosen yet). Such a submission exists only so the Draft's login can be
/// used for Test and Discover (build-destination-simplification, D1); approval refuses it (DISCOVERY_REQUIRED), so the Console shows "waiting for Discover" and never asks a
/// second person to approve it. Choosing tables saves a new Draft and supersedes the submission.
/// </param>
/// <param name="ReadyForApproval">True only when a second person can approve now: the submission is Pending, unchanged since submitted, and not <paramref name="AwaitingDiscovery"/>.</param>
/// <param name="Approval">What the CALLER can do about approving this submission and why (computed on the server; the Console only shows it). Null only for a view built without a caller.</param>
/// <param name="WriteRights">SE-B11: the newest write-rights result for the revision being activated, or null when none exists (the login was never checked).</param>
/// <param name="QueryApprovalBlocked">SE-B11 (owner change 2026-11-27): true on a Pending submission that adds or changes a query while the login can write or was never checked: approval is refused 409 WRITABLE_LOGIN_NOT_ALLOWED.</param>
/// <param name="QueryApprovalBlockedCode">WRITABLE_LOGIN_NOT_ALLOWED while blocked, else null.</param>
/// <param name="QueryApprovalBlockedMessage">The fixed sentence to show while blocked, else null.</param>
/// <param name="QueriesAdded">Keys of the queries this submission adds (empty for none).</param>
/// <param name="QueriesRemoved">Keys of the queries this submission removes (empty for none).</param>
/// <param name="ItemsAdded">How many tables or views this submission adds.</param>
public sealed record SubmissionView(
    SubmissionRecord Submission, bool ChangedSinceSubmitted, DefinitionDiff Definition, IReadOnlyList<RevisionChange> Revision, CredentialLine Credential,
    IReadOnlyList<Guid> Contributors, string ManifestSha256, string RevisionSha256, string RevisionRowVersion,
    string SubmitterName = "", IReadOnlyList<PersonRef>? ContributorNames = null, bool AwaitingDiscovery = false, bool ReadyForApproval = false,
    ApprovalGuidance? Approval = null, SubmissionWriteRights? WriteRights = null, bool QueryApprovalBlocked = false, string? QueryApprovalBlockedCode = null,
    string? QueryApprovalBlockedMessage = null, IReadOnlyList<string>? QueriesAdded = null, IReadOnlyList<string>? QueriesRemoved = null, int ItemsAdded = 0,
    SubmissionLinkView? Link = null);

/// <summary>build-simple-approvals: the project link requested together with a connection submission, as the approver sees it (ids and names; the login is a pointer, never a value).</summary>
/// <param name="LinkId">The link.</param>
/// <param name="RevisionId">The Pending link revision that one Approve activates together with the connection.</param>
/// <param name="ProjectId">The project the connection is linked to, or null for workflows outside a project.</param>
/// <param name="ProjectName">The project's name, or null.</param>
/// <param name="Status">The link revision status: Pending, Approved or Withdrawn.</param>
/// <param name="AssetId">The login asset chosen for this project, or null.</param>
/// <param name="TargetType">The frozen credential target type, or null.</param>
/// <param name="ScopeName">The frozen credential scope name, or null.</param>
/// <param name="DataScope">All or Selected.</param>
/// <param name="Operations">The operation keys of a Selected scope.</param>
public sealed record SubmissionLinkView(
    Guid LinkId, Guid RevisionId, Guid? ProjectId, string? ProjectName, string Status, Guid? AssetId, string? TargetType, string? ScopeName, string DataScope, IReadOnlyList<string> Operations);

/// <summary>build-simple-approvals: the optional first project link a maker asks for when submitting a connection (the same choices as the link request: a project, a login and the data scope).</summary>
/// <param name="ProjectId">The project to link the connection to (validated through the project-access policy: the caller must be a project admin of it).</param>
/// <param name="CredentialAssetId">The login asset (a Credential asset); null only for a connection that signs in with none.</param>
/// <param name="DataScope">all or selected (null means all).</param>
/// <param name="Operations">The operation keys of a selected scope.</param>
public sealed record SubmissionLinkRequest(Guid ProjectId, Guid? CredentialAssetId, string? DataScope, IReadOnlyList<string?>? Operations);

/// <summary>Whether the calling user can approve a submission now, and if not, why, and who in the tenant could.</summary>
/// <param name="CanApprove">True when this caller may press Approve (permission held, not the maker unless the tenant allows self-approval, submission Pending, unchanged and not awaiting Discover).</param>
/// <param name="ReasonCode">CAN_APPROVE, CAN_APPROVE_OWN (the caller made it and the tenant does not require a second person), NOT_PENDING, NO_PUBLISH_PERMISSION, MAKER (the caller made it and a second person is required), AWAITING_DISCOVERY, CHANGED_SINCE_SUBMITTED, or NO_ELIGIBLE_APPROVER (the caller cannot approve and nobody else in the tenant can either).</param>
/// <param name="Reason">A plain sentence for the Console.</param>
/// <param name="EligibleApprovers">Display names (never e-mail) of the tenant users who hold connectors.publish and may approve this item (everyone with the right when the tenant does not require a second person, else all but the maker).</param>
/// <param name="NoEligibleApprover">True when <paramref name="EligibleApprovers"/> is empty.</param>
/// <param name="SelfApproval">True when the caller may approve and would be approving their own item (the tenant's "Require a second person" is off); the Console then shows a note and the audit record is marked self-approved.</param>
public sealed record ApprovalGuidance(bool CanApprove, string ReasonCode, string Reason, IReadOnlyList<string> EligibleApprovers, bool NoEligibleApprover, bool SelfApproval = false);

/// <summary>What the approver sends back: the two hashes of what they were shown.</summary>
/// <param name="ManifestSha256">The manifest hash.</param>
/// <param name="RevisionSha256">The revision hash.</param>
public sealed record ApprovalEcho(string? ManifestSha256, string? RevisionSha256);

/// <summary>The kind of wizard event the audit port records.</summary>
public enum WizardAuditAction
{
    /// <summary>A sample request or an import by URL was requested (connectors.discovery.requested).</summary>
    DiscoveryRequested,

    /// <summary>A connection was submitted for approval (connectors.connection.submitted).</summary>
    Submitted,

    /// <summary>A submission was approved, or the approval was refused (connectors.connection.approved).</summary>
    Approved,

    /// <summary>A submission was withdrawn (connectors.connection.submission-withdrawn).</summary>
    Withdrawn,

    /// <summary>Draft tools were generated from a connection's operations (connectors.connection.tools-generated).</summary>
    ToolsGenerated,
}

/// <summary>The facts of one wizard event. Ids, hashes, a host and fixed codes only: never a URL path or query, a secret or a token.</summary>
/// <param name="Action">Which event.</param>
/// <param name="Outcome">Granted, Denied (a refusal with its code) or Error (the change failed after its Granted record).</param>
/// <param name="ReasonCode">The refusal or failure code; null when granted.</param>
/// <param name="TenantId">The caller's tenant.</param>
/// <param name="ConnectionId">The connection, when known.</param>
/// <param name="RevisionId">The revision, when known.</param>
/// <param name="DefinitionVersionId">The definition version, when known.</param>
/// <param name="SubmissionId">The submission, when known.</param>
/// <param name="JobId">The import job or test, when known.</param>
/// <param name="ManifestSha256">The manifest hash, when known.</param>
/// <param name="RevisionSha256">The revision hash, when known.</param>
/// <param name="Kind">For discovery: SampleRequest or ImportByUrl.</param>
/// <param name="Host">For discovery: the host (and port) only.</param>
/// <param name="Count">For tools generated: how many.</param>
/// <param name="QueriesAdded">For a Granted approval (SE-B09): how many queries the approval adds.</param>
/// <param name="QueriesRemoved">For a Granted approval: how many queries it removes.</param>
/// <param name="ItemsAdded">For a Granted approval: how many tables or views it adds.</param>
/// <param name="QueryKeysAdded">For a Granted approval: the added query keys, comma separated (keys are not secrets; never SQL).</param>
/// <param name="QueryKeysRemoved">For a Granted approval: the removed query keys, comma separated.</param>
/// <param name="SelfApproved">build-simple-approvals: true on a Granted approval the submitter or an author gave to their own submission (the tenant does not require a second person); recorded as the "selfApproved" flag.</param>
/// <param name="LinkRevisionId">build-simple-approvals: on a Granted approval, the project link revision that the same approval activates (the first link requested with the connection), or null.</param>
public sealed record WizardAuditEvent(
    WizardAuditAction Action, WizardAuditOutcome Outcome, string? ReasonCode, Guid TenantId, Guid? ConnectionId = null, Guid? RevisionId = null, Guid? DefinitionVersionId = null,
    Guid? SubmissionId = null, Guid? JobId = null, string? ManifestSha256 = null, string? RevisionSha256 = null, string? Kind = null, string? Host = null, int? Count = null,
    int? QueriesAdded = null, int? QueriesRemoved = null, int? ItemsAdded = null, string? QueryKeysAdded = null, string? QueryKeysRemoved = null,
    bool? SelfApproved = null, Guid? LinkRevisionId = null);

/// <summary>The outcome of an audited wizard action.</summary>
public enum WizardAuditOutcome
{
    /// <summary>The action was allowed and applied.</summary>
    Granted,

    /// <summary>The action was refused.</summary>
    Denied,

    /// <summary>The action was allowed but failed to apply.</summary>
    Error,
}

/// <summary>Writes the audit records of the wizard's Platform API events (implemented by the host over the shared audit writer).</summary>
public interface IConnectionWizardAudit
{
    /// <summary>Records one event.</summary>
    /// <param name="auditEvent">The facts.</param>
    /// <param name="required">True: a failed write throws, so the caller applies nothing. False: a failed write is logged and swallowed.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>A task that completes when the record is durable.</returns>
    Task RecordAsync(WizardAuditEvent auditEvent, bool required, CancellationToken cancellationToken);
}

/// <summary>A request to fetch a spec by URL.</summary>
/// <param name="Format">openapi or postman.</param>
/// <param name="Url">The https link.</param>
/// <param name="ConnectionId">The connection the import is for, or null for a standalone definition import.</param>
public sealed record SpecImportRequest(string Format, string Url, Guid? ConnectionId);

/// <summary>An import job as the API shows it.</summary>
/// <param name="JobId">The job.</param>
/// <param name="Status">Pending, Running, Completed, Failed or Expired.</param>
/// <param name="RequestedAt">When.</param>
/// <param name="CompletedAt">When finished.</param>
/// <param name="OutcomeCode">OK or the refusal code (IMPORT_TOO_LARGE, IMPORT_CONTENT_TYPE, REDIRECT_NOT_FOLLOWED, HOST_NOT_ALLOWED, ...).</param>
/// <param name="ManifestJson">The proposed manifest of a Completed job, or null.</param>
/// <param name="Title">The document title, or null.</param>
/// <param name="ServerUrl">The server URL the document names (a hint), or null.</param>
/// <param name="AuthType">The auth scheme type found (values dropped), or null.</param>
/// <param name="Warnings">Notes from the importer.</param>
/// <param name="Skipped">Operations the importer did not keep.</param>
public sealed record SpecImportJobView(
    Guid JobId, string Status, DateTime RequestedAt, DateTime? CompletedAt, string? OutcomeCode, string? ManifestJson, string? Title, string? ServerUrl, string? AuthType,
    IReadOnlyList<string> Warnings, IReadOnlyList<ImportSkipped> Skipped);

/// <summary>Persistence of import jobs (the Platform API inserts and reads; the Runner claims and completes).</summary>
public interface ISpecImportStore
{
    /// <summary>Inserts a Pending job under the id the service already audited (WA-F09: the required audit record is written before the row exists) after the limits: one open job per user (conflict), 10 per user per 10 minutes and 30 per tenant per hour (rate limited). Also deletes rows older than 24 hours and stale open rows.</summary>
    Task<Guid> InsertAsync(Guid tenantId, Guid userId, SpecImportRequest request, Guid jobId, CancellationToken cancellationToken);

    /// <summary>Reads a job of the tenant AND requester (a job of another user is the same not-found), or null.</summary>
    Task<SpecImportJobView?> FindAsync(Guid tenantId, Guid userId, Guid jobId, CancellationToken cancellationToken);

    /// <summary>Deletes a job of the tenant and requester (after its proposal was turned into a Draft).</summary>
    Task DeleteAsync(Guid tenantId, Guid userId, Guid jobId, CancellationToken cancellationToken);
}
