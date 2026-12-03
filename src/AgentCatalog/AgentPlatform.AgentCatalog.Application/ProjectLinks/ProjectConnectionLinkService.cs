// File: ProjectConnectionLinkService.cs
// The service behind the project connection link routes (build-project-connections A3; brief D1, D2, D5, D6 and the D9 amendments SE-P01, SE-P08, SE-P10). Rules it enforces, all server side:
//   * tenant and user come from the validated principal (CatalogCallerGuard.Current), never from a request; the project side goes through IProjectLinkProjectAccess (the ONE
//     IProjectAccessPolicy): an unreachable project and a missing one are the same 404 LINK_TARGET_NOT_FOUND, and writes need a project admin (403 PROJECT_ADMIN_REQUIRED) or, for "workflows
//     outside a project", a tenant Admin;
//   * creating a link, changing its login and changing its data are each a new Pending revision that a DIFFERENT person with connectors.publish approves (403 MAKER_CHECKER for the requester);
//   * one live link per (connection, project) (409 LINK_EXISTS) and one open change per link (409 CHANGE_PENDING); the approved revision stays in force until a change is approved;
//   * the login must be a Credential asset of the tenant that is shared or the link's own project's, accepted by the kind rule (400 LOGIN_KIND_NOT_ACCEPTED; Microsoft 365 never takes a
//     password login) and whose PAIR passes SE-P01 provenance (a pair registered to another project is 404 LINK_TARGET_NOT_FOUND whichever asset names it);
//   * "Only what I pick" lists 1 to 500 distinct operation keys of the connection (400 OPERATION_UNKNOWN / DATA_SCOPE_INVALID); a connection without operations is always "all";
//   * approval re-checks everything inside ONE transaction (SE-P10): any difference is 409 LINK_CHANGED; the loser of a race is 409 ALREADY_DECIDED;
//   * SE-P08 visibility: connectors.publish holders see every link of a connection in full; connectors.manage holders see links of projects they can reach in full and, for others, the project
//     name only with the login hidden as "Project login" and every action false; a caller with neither gets 404 on the connection side.
// Audit: every mutating call writes the REQUIRED Granted record BEFORE the change through IProjectLinkAudit (no row, no change, 503); every refusal is a Denied row written by the audited-endpoint
// pipeline from the facts described here and the refusal code the controller sets. Rate limit: 20 requests and changes per user per 10 minutes (429 LINK_RATE_LIMITED).
// Never a username, password, vault path, secret name or key id is read, returned, logged or audited; the pair is a pointer.
// Slice L3 (owner-requested revision 2026-11-27): a project link's login must meet the same read-only rule as the connection's own login. POST login-checks asks the Runner to read the WRITE RIGHTS of a
// link revision's frozen pair against the connection's ACTIVE destination (no data is read); the revision view shows the evidence; approving a revision of a Relational connection whose scope can use
// queries is refused 409 WRITABLE_LOGIN_NOT_ALLOWED unless the newest matching evidence says read-only (LinkLoginRule: the same pure functions in the view, the early check and the approval transaction).

using AgentPlatform.AgentCatalog.Application.Connectors.Wizard;
using AgentPlatform.AgentCatalog.Application.Services;
using AgentPlatform.AgentCatalog.Domain.Exceptions;
using AgentPlatform.AgentCatalog.Domain.Rules;
using AgentPlatform.CredentialHosts.Domain;
using AgentPlatform.RelationalEngine.Domain;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.AgentCatalog.Application.ProjectLinks;

/// <summary>The link service.</summary>
public sealed class ProjectConnectionLinkService : IProjectConnectionLinkService
{
    private const string UnknownUser = "Unknown user";

    private readonly IProjectConnectionLinkStore _store;
    private readonly IProjectLinkProjectAccess _access;
    private readonly IProjectLinkAudit _audit;
    private readonly IProjectLinkRateLimiter _limiter;
    private readonly IProjectLinkLoginStore _logins;
    private readonly CatalogCallerGuard _guard;
    private readonly ILogger<ProjectConnectionLinkService> _logger;
    private readonly IApprovalPolicy? _approvals;

    /// <summary>Creates the service.</summary>
    /// <param name="store">The SQL store.</param>
    /// <param name="access">Project reach (over IProjectAccessPolicy).</param>
    /// <param name="audit">The audit seam.</param>
    /// <param name="limiter">The per-user rate limiter.</param>
    /// <param name="logins">Whether this platform can store a login.</param>
    /// <param name="guard">The validated caller and the permission check.</param>
    /// <param name="logger">Logs by id and code only.</param>
    /// <param name="approvals">The one approval policy (build-simple-approvals); null keeps the strict rule: a second person is required.</param>
    public ProjectConnectionLinkService(
        IProjectConnectionLinkStore store, IProjectLinkProjectAccess access, IProjectLinkAudit audit, IProjectLinkRateLimiter limiter, IProjectLinkLoginStore logins,
        CatalogCallerGuard guard, ILogger<ProjectConnectionLinkService> logger, IApprovalPolicy? approvals = null)
    {
        _approvals = approvals;
        _store = store;
        _access = access;
        _audit = audit;
        _limiter = limiter;
        _logins = logins;
        _guard = guard;
        _logger = logger;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Read whether the caller holds connectors.publish and connectors.manage; neither is a plain 404 (they use the project side).
    /// 2. The connection must exist in the tenant (404).
    /// 3. For each live link decide visibility: a publish holder sees all; a manage holder sees a project's link in full only when the project is reachable (a link outside a project needs a tenant Admin);
    ///    otherwise the row shows the project name, "Project login" and every action false (SE-P08).
    /// </remarks>
    public async Task<IReadOnlyList<ProjectLinkRowView>> ListForConnectionAsync(Guid connectionId, CancellationToken cancellationToken)
    {
        var (tenantId, userId) = _guard.Current();
        var canPublish = await _guard.HoldsAsync(tenantId, userId, CatalogCallerGuard.ConnectorsPublish).ConfigureAwait(false);
        var canManage = canPublish || await _guard.HoldsAsync(tenantId, userId, CatalogCallerGuard.ConnectorsManage).ConfigureAwait(false);
        if (!canManage)
        {
            throw ProjectConnectionLinkException.TargetNotFound();
        }

        if (await _store.FindConnectionAsync(tenantId, connectionId, cancellationToken).ConfigureAwait(false) is null)
        {
            throw ProjectConnectionLinkException.TargetNotFound();
        }

        var links = await _store.ListByConnectionAsync(tenantId, connectionId, cancellationToken).ConfigureAwait(false);
        var isAdmin = await _access.IsTenantAdministratorAsync(tenantId, userId, cancellationToken).ConfigureAwait(false);
        var reach = new Dictionary<Guid, (bool Access, bool Admin)>();
        var rows = new List<ProjectLinkRowView>();
        foreach (var link in links.OrderBy(l => l.ProjectName ?? string.Empty, StringComparer.OrdinalIgnoreCase))
        {
            var (canReach, canAdmin) = await ReachAsync(tenantId, userId, link.ProjectId, isAdmin, reach, cancellationToken).ConfigureAwait(false);
            var full = canPublish || canReach;
            rows.Add(full
                ? Row(link, userId, canAdmin, canPublish, isAdmin, hideLogin: false)
                : Row(link, userId, false, false, false, hideLogin: true));
        }

        return rows;
    }

    /// <inheritdoc/>
    /// <remarks>Steps: the project must be reachable (404); read its live links; add each connection, the usage counts and the caller's per-row rights.</remarks>
    public async Task<IReadOnlyList<ProjectSideLinkView>> ListForProjectAsync(Guid projectId, CancellationToken cancellationToken)
    {
        var (tenantId, userId) = _guard.Current();
        await RequireAccessAsync(tenantId, userId, projectId, cancellationToken).ConfigureAwait(false);
        var canAdmin = await _access.CanAdministerAsync(tenantId, userId, projectId, cancellationToken).ConfigureAwait(false);
        var canPublish = await _guard.HoldsAsync(tenantId, userId, CatalogCallerGuard.ConnectorsPublish).ConfigureAwait(false);
        var isAdmin = await _access.IsTenantAdministratorAsync(tenantId, userId, cancellationToken).ConfigureAwait(false);
        var links = await _store.ListByProjectAsync(tenantId, projectId, cancellationToken).ConfigureAwait(false);
        var usage = await _store.ReadUsageAsync(tenantId, projectId, cancellationToken).ConfigureAwait(false);
        return links
            .OrderBy(l => l.ConnectionName, StringComparer.OrdinalIgnoreCase)
            .Select(l => ProjectSideLinkView.From(
                Row(l, userId, canAdmin, canPublish, isAdmin, hideLogin: false),
                new LinkConnectionView(l.ConnectionId, l.ConnectionName, l.ConnectionTypeKey),
                usage.TryGetValue(l.ConnectionId, out var u) ? new LinkUsedByView(u.Workflows, u.Intakes) : new LinkUsedByView(0, 0)))
            .ToList();
    }

    /// <inheritdoc/>
    /// <remarks>Steps: the tenant comes from the validated principal; read the connection of that tenant only (another tenant's id is the same null); an archived one is null.</remarks>
    public async Task<LinkConnectionView?> FindConnectionIdentityAsync(Guid connectionId, CancellationToken cancellationToken)
    {
        var (tenantId, _) = _guard.Current();
        var connection = await _store.FindConnectionAsync(tenantId, connectionId, cancellationToken).ConfigureAwait(false);
        return connection is null || connection.IsArchived ? null : new LinkConnectionView(connection.ConnectionId, connection.Name, connection.TypeKey);
    }

    /// <inheritdoc/>
    /// <remarks>Steps: the tenant comes from the validated principal; read the connection of that tenant only (another tenant's id is the same null); an archived one is null; the mailbox protocol is the Active revision's.</remarks>
    public async Task<LinkConnectionLoginInfo?> FindConnectionLoginInfoAsync(Guid connectionId, CancellationToken cancellationToken)
    {
        var (tenantId, _) = _guard.Current();
        var connection = await _store.FindConnectionAsync(tenantId, connectionId, cancellationToken).ConfigureAwait(false);
        return connection is null || connection.IsArchived ? null : new LinkConnectionLoginInfo(connection.ConnectionId, connection.Name, connection.TypeKey, connection.MailboxProtocol);
    }

    /// <inheritdoc/>
    /// <remarks>Steps: reachable project (404) and project admin (403); the Active, not archived connections of the tenant that this project has no live link to.</remarks>
    public async Task<IReadOnlyList<LinkableConnectionView>> ListLinkableConnectionsAsync(Guid projectId, CancellationToken cancellationToken)
    {
        var (tenantId, userId) = _guard.Current();
        await RequireProjectAdminAsync(tenantId, userId, projectId, cancellationToken).ConfigureAwait(false);
        var list = await _store.ListLinkableConnectionsAsync(tenantId, projectId, cancellationToken).ConfigureAwait(false);
        return list.Select(c => new LinkableConnectionView(c.ConnectionId, c.Name, c.TypeKey, c.Target)).ToList();
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Project admin of the project (404, 403), or a tenant Admin when no project is named.
    /// 2. The connection must exist (404) and be Active and not archived (409 CONNECTION_NOT_ACTIVE).
    /// 3. Offer the Credential assets of the project and the shared ones that the kind rule accepts AND whose pair passes SE-P01 provenance, the connection's own login first.
    /// 4. Offer the connection's operations; say whether a login can be added here and, when not, why.
    /// </remarks>
    public async Task<LinkChoicesView> GetChoicesAsync(Guid connectionId, Guid? projectId, CancellationToken cancellationToken)
    {
        var (tenantId, userId) = _guard.Current();
        await RequireWriterAsync(tenantId, userId, projectId, cancellationToken).ConfigureAwait(false);
        var connection = await RequireActiveConnectionAsync(tenantId, connectionId, cancellationToken).ConfigureAwait(false);
        var logins = new List<LinkChoiceLoginView>();
        if (connection.PairTargetType is not null)
        {
            var assets = await _store.ListCredentialAssetsAsync(tenantId, projectId, cancellationToken).ConfigureAwait(false);
            foreach (var asset in assets)
            {
                if (!CredentialKindRule.Accepts(connection.PairTargetType, connection.MailboxProtocol, asset.TargetType, asset.Kind)
                    || IsReplacedConnectionPair(connection, asset.TargetType, asset.ScopeName)
                    || !await ProvenanceAsync(tenantId, connection, asset, projectId, cancellationToken).ConfigureAwait(false))
                {
                    continue;
                }

                logins.Add(new LinkChoiceLoginView(asset.AssetId, asset.Name, asset.ProjectId is null ? "shared" : "project", CredentialKindRule.KindLabel(asset.TargetType, asset.Kind), IsConnectionPair(connection, asset.TargetType, asset.ScopeName)));
            }
        }

        var operations = await _store.ListOperationsAsync(tenantId, connectionId, cancellationToken).ConfigureAwait(false);
        var waiting = await _store.ListWaitingOperationsAsync(tenantId, connectionId, cancellationToken).ConfigureAwait(false);
        var (canAdd, reason) = AddLoginAbility(connection);
        return new LinkChoicesView(
            logins.OrderByDescending(l => l.IsConnectionLogin).ThenBy(l => l.Name, StringComparer.OrdinalIgnoreCase).ToList(),
            operations.Select(o => new LinkChoiceOperationView(o.Key, o.DisplayName, o.Kind, o.Label)).ToList(),
            connection.PairTargetType is not null, canAdd, reason, connection.Name, connection.TypeKey,
            connection.PairTargetType is null ? null : CredentialKindRule.OfferedLabel(connection.PairTargetType, connection.MailboxProtocol), connection.Destination,
            connection.PairTargetType is null ? null : CredentialKindRule.OfferedKind(connection.PairTargetType, connection.MailboxProtocol),
            waiting.Select(o => new LinkWaitingOperationView(o.Key, o.DisplayName, o.Label)).ToList());
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Rate limit (429). Reject an empty connection id and a data scope that is neither all nor selected.
    /// 2. Project admin (404, 403) or tenant Admin for no project; the connection is Active (404, 409); no live link yet (409 LINK_EXISTS).
    /// 3. Validate the login (assets, provenance, kind) and the data scope (operations) with the same rules the approval re-checks.
    /// 4. Describe the audit facts, write the REQUIRED Granted record, then insert the link and its first Pending revision.
    /// </remarks>
    public async Task<LinkRequestedView> RequestAsync(CreateLinkCommand command, CancellationToken cancellationToken)
    {
        var (tenantId, userId) = _guard.Current();
        Limit(userId);
        _audit.Describe(new ProjectLinkAuditFacts(ConnectionId: command.ConnectionId, ProjectId: command.ProjectId, AssetId: command.CredentialAssetId, ChangeKind: ProjectLinkRules.ChangeCreate));
        if (command.ConnectionId == Guid.Empty)
        {
            throw ProjectConnectionLinkException.TargetNotFound();
        }

        await RequireWriterAsync(tenantId, userId, command.ProjectId, cancellationToken).ConfigureAwait(false);
        var connection = await RequireActiveConnectionAsync(tenantId, command.ConnectionId, cancellationToken).ConfigureAwait(false);
        if (await _store.FindLiveLinkAsync(tenantId, command.ConnectionId, command.ProjectId, cancellationToken).ConfigureAwait(false) is not null)
        {
            throw new ProjectConnectionLinkException("LINK_EXISTS", 409, "This project is already linked to this connection. Change its login or data instead.");
        }

        var (asset, scope, keys) = await ValidateContentAsync(tenantId, connection, command.ProjectId, command.CredentialAssetId, command.DataScope, command.Operations, cancellationToken).ConfigureAwait(false);
        var allowSend = command.AllowSend ?? false;
        RequireSendable(connection, allowSend);
        var linkId = Guid.NewGuid();
        var revisionId = Guid.NewGuid();
        _audit.Describe(Facts(linkId, revisionId, connection.ConnectionId, command.ProjectId, asset, scope, keys.Count, ProjectLinkRules.ChangeCreate));
        await _audit.RequireAsync(cancellationToken).ConfigureAwait(false);
        await _store.CreateLinkAsync(new NewLinkRequest(tenantId, linkId, revisionId, connection.ConnectionId, command.ProjectId, userId, asset, scope, keys, allowSend), cancellationToken).ConfigureAwait(false);
        _logger.LogInformation("Project link requested: link {LinkId}, revision {RevisionId}, connection {ConnectionId}, tenant {TenantId}, user {UserId}.", linkId, revisionId, connection.ConnectionId, tenantId, userId);
        return new LinkRequestedView(linkId, revisionId, "WaitingForApproval");
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Rate limit (429). The caller must be a project admin of the project (404 for an unreachable or missing one, 403 PROJECT_ADMIN_REQUIRED), through the one IProjectAccessPolicy; a link outside a project needs a tenant Admin.
    /// 2. Validate the login and the data scope with the SAME rules as a link request, against the facts of the Draft connection (its Draft revision's pair, its type, and the operations of its Draft manifest).
    /// 3. Return the new link and its Pending first revision for the submission's transaction to insert; nothing is written here and no audit record is written here (the submission's own audit records
    ///    the link revision id, and the approval's record carries it too).
    /// </remarks>
    public async Task<NewLinkRequest> PrepareDraftLinkAsync(Guid connectionId, DraftLinkContext draft, SubmissionLinkRequest request, CancellationToken cancellationToken)
    {
        var (tenantId, userId) = _guard.Current();
        Limit(userId);
        await RequireWriterAsync(tenantId, userId, request.ProjectId, cancellationToken).ConfigureAwait(false);
        var facts = new LinkConnectionFacts(connectionId, draft.Name, draft.TypeKey, false, true, draft.PairTargetType, draft.PairScopeName, draft.MailboxProtocol, null);
        var (asset, scope, keys) = await ValidateContentAsync(
            tenantId, facts, request.ProjectId, request.CredentialAssetId, string.IsNullOrWhiteSpace(request.DataScope) ? "all" : request.DataScope, request.Operations, cancellationToken, draft.Operations).ConfigureAwait(false);
        return new NewLinkRequest(tenantId, Guid.NewGuid(), Guid.NewGuid(), connectionId, request.ProjectId, userId, asset, scope, keys, false);
    }

    /// <summary>The approval re-check (SE-P10) the connection approval runs over the tied link, over the rows its own transaction just wrote.</summary>
    /// <param name="snapshot">The locked facts.</param>
    /// <returns>Null when everything still holds; otherwise a short reason (the answer is 409 LINK_CHANGED).</returns>
    public static string? RecheckForConnectionApproval(ApprovalSnapshot snapshot) => Recheck(snapshot);

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Rate limit. The link must be live (404); the caller must be a project admin of its project (404, 403) or a tenant Admin for an outside-project link.
    /// 2. An open change is 409 CHANGE_PENDING. The connection must still be Active.
    /// 3. Validate the content as for a request; compare with the approved revision: nothing different is 400 NO_CHANGE, else the change kind is login, data or both.
    /// 4. Describe the facts, write the REQUIRED Granted record, insert the Pending revision under the link lock (the approved revision stays in force).
    /// </remarks>
    public async Task<LinkRequestedView> ChangeAsync(Guid linkId, ChangeLinkCommand command, CancellationToken cancellationToken)
    {
        var (tenantId, userId) = _guard.Current();
        Limit(userId);
        _audit.Describe(new ProjectLinkAuditFacts(LinkId: linkId, AssetId: command.CredentialAssetId));
        var link = await _store.FindLinkAsync(tenantId, linkId, cancellationToken).ConfigureAwait(false);
        if (link is null || link.RemovedAt is not null)
        {
            throw ProjectConnectionLinkException.TargetNotFound();
        }

        _audit.Describe(new ProjectLinkAuditFacts(ConnectionId: link.ConnectionId, ProjectId: link.ProjectId));
        await RequireWriterAsync(tenantId, userId, link.ProjectId, cancellationToken).ConfigureAwait(false);
        if (link.Pending is not null)
        {
            throw new ProjectConnectionLinkException("CHANGE_PENDING", 409, "This link already has a change waiting for approval. Withdraw it or wait for the decision.");
        }

        var approved = link.Approved ?? throw new ProjectConnectionLinkException("LINK_CHANGED", 409, "This link changed. Reload it and try again.");
        var connection = await RequireActiveConnectionAsync(tenantId, link.ConnectionId, cancellationToken).ConfigureAwait(false);
        var (asset, scope, keys) = await ValidateContentAsync(tenantId, connection, link.ProjectId, command.CredentialAssetId, command.DataScope, command.Operations, cancellationToken).ConfigureAwait(false);
        var approvedKeys = (await _store.FindRevisionAsync(tenantId, approved.RevisionId, cancellationToken).ConfigureAwait(false))?.Operations ?? Array.Empty<string>();
        var loginChanged = asset?.AssetId != approved.AssetId;
        var allowSend = command.AllowSend ?? approved.AllowSend;
        RequireSendable(connection, allowSend && !approved.AllowSend);
        var dataChanged = scope != approved.DataScope || (scope == ProjectLinkRules.DataScopeSelected && !approvedKeys.ToHashSet(StringComparer.Ordinal).SetEquals(keys)) || allowSend != approved.AllowSend;
        var kind = ProjectLinkRules.ChangeKindFor(loginChanged, dataChanged)
            ?? throw new ProjectConnectionLinkException("NO_CHANGE", 400, "Nothing is different from what is approved now.");
        var revisionId = Guid.NewGuid();
        _audit.Describe(Facts(linkId, revisionId, link.ConnectionId, link.ProjectId, asset, scope, keys.Count, kind));
        await _audit.RequireAsync(cancellationToken).ConfigureAwait(false);
        await _store.AddRevisionAsync(new NewRevisionRequest(tenantId, linkId, revisionId, userId, kind, link.ApprovedRevisionId, asset, scope, keys, allowSend), cancellationToken).ConfigureAwait(false);
        _logger.LogInformation("Project link change requested: link {LinkId}, revision {RevisionId}, kind {ChangeKind}, tenant {TenantId}, user {UserId}.", linkId, revisionId, kind, tenantId, userId);
        return new LinkRequestedView(linkId, revisionId, "WaitingForApproval");
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Require connectors.publish. Find the revision (404).
    /// 2. Name the login's origin by PAIR (SE-P01) and what it also reaches elsewhere (every connection and live link with the same pair, never by asset id).
    /// 3. Resolve operation names against the connection's current operations; the previous login and data come from the approved revision.
    /// 4. canApprove is true for a Pending revision of someone else; otherwise a plain reason.
    /// </remarks>
    public async Task<LinkRevisionView> GetRevisionAsync(Guid revisionId, CancellationToken cancellationToken)
    {
        var (tenantId, userId) = await _guard.RequireAsync(CatalogCallerGuard.ConnectorsPublish).ConfigureAwait(false);
        var detail = await _store.FindRevisionAsync(tenantId, revisionId, cancellationToken).ConfigureAwait(false) ?? throw ProjectConnectionLinkException.TargetNotFound();
        var link = detail.Link;
        var revision = detail.Revision;
        var connection = await _store.FindConnectionAsync(tenantId, link.ConnectionId, cancellationToken).ConfigureAwait(false);
        var operations = await _store.ListOperationsAsync(tenantId, link.ConnectionId, cancellationToken).ConfigureAwait(false);
        var alsoReaches = revision.TargetType is not null && revision.ScopeName is not null
            ? await _store.ListAlsoReachesAsync(tenantId, revision.TargetType, revision.ScopeName, link.LinkId, cancellationToken).ConfigureAwait(false)
            : Array.Empty<AlsoReachesRow>();
        string? origin = null;
        if (revision.TargetType is not null && revision.ScopeName is not null)
        {
            var registration = await _store.FindScopeRegistrationAsync(tenantId, revision.TargetType, revision.ScopeName, cancellationToken).ConfigureAwait(false);
            origin = connection is not null && IsConnectionPair(connection, revision.TargetType, revision.ScopeName) ? "This connection's own login"
                : registration.Registered && registration.ProjectId is { } registeredProject && registeredProject == link.ProjectId ? "Project login of " + (link.ProjectName ?? "this project")
                : "Shared login";
        }

        var previous = link.Approved is { } approved && approved.RevisionId != revision.RevisionId ? approved : null;
        var previousKeys = previous is null ? Array.Empty<string>() : (await _store.FindRevisionAsync(tenantId, previous.RevisionId, cancellationToken).ConfigureAwait(false))?.Operations ?? Array.Empty<string>();
        var names = await _store.ReadDisplayNamesAsync(tenantId, revision.RequestedBy is { } requester ? new[] { requester } : Array.Empty<Guid>(), cancellationToken).ConfigureAwait(false);
        // build-simple-approvals: your own request can be approved by you only when the tenant does not require a second person (the real decision is made again on Approve).
        var own = revision.RequestedBy == userId && await _approvals.RequireSecondPersonOrStrictAsync(tenantId, cancellationToken).ConfigureAwait(false);
        var pending = revision.Status == ProjectLinkRules.StatusPending && link.RemovedAt is null;
        var evidence = await _store.ReadLoginEvidenceAsync(tenantId, link.LinkId, link.ConnectionId, revision.TargetType, revision.ScopeName, cancellationToken).ConfigureAwait(false);
        var cannotCheck = CannotCheck(connection, link, revision) ?? (evidence.JobOpen ? LinkLoginRule.JobOpenCode : null);
        var blocked = pending && NeedsEvidence(connection?.TypeKey, revision, detail.Operations, operations) && LinkLoginRule.Blocks(evidence.Verdict);
        var loginCheck = new LinkLoginCheckView(
            LinkLoginRule.VerdictWord(evidence.Verdict), evidence.Verdict == LoginRightsVerdict.NoEvidence ? null : evidence.CheckedAt, evidence.JobOpen, cannotCheck is null, cannotCheck);
        return new LinkRevisionView(
            link.LinkId, revision.RevisionId, revision.Status, revision.ChangeKind, ProjectOf(link), new LinkConnectionView(link.ConnectionId, link.ConnectionName, link.ConnectionTypeKey), connection?.Destination,
            Login(revision, link, hide: false), origin, previous is null ? null : Login(previous, link, hide: false),
            DataScopeView(revision.DataScope, detail.Operations, operations), previous is null ? null : DataScopeView(previous.DataScope, previousKeys, operations),
            alsoReaches.Select(a => new LinkAlsoReachesView(a.ConnectionName, a.ProjectName, a.Via)).ToList(),
            new LinkPersonView(revision.RequestedBy is { } id && names.TryGetValue(id, out var display) ? display : UnknownUser), revision.RequestedAt,
            pending && !own, !pending ? "This request was already decided." : own ? "You cannot approve your own request." : null,
            loginCheck, blocked, blocked ? LinkLoginRule.RefusalCode : null, blocked ? LinkLoginRule.RefusalMessage : null, revision.AllowSend, previous?.AllowSend);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Require connectors.publish; describe the revision's facts for the audit (a foreign or missing revision is the one 404, with the same Denied row as any refusal).
    /// 2. Refuse with a fixed 409 code: the connection is archived, not Relational, not Active, or the revision cannot be checked (not Pending or Approved, link removed, no pair, or the connection has no login of its own).
    /// 3. ADVISORY limits (per minute, then 20 per user and 100 per tenant per rolling hour): an over-limit request writes only the Denied record and is a 429.
    /// 4. Write the REQUIRED Granted record naming the revision, the link, the connection and the pre-generated job id BEFORE the row exists (a failed write throws: 503, no job).
    /// 5. Insert the job on the connection's ACTIVE revision under the connection lock; the insert repeats every refusal and the limits (the authority). A refusal there is a Denied record via the pipeline.
    /// </remarks>
    public async Task<LinkLoginCheckAccepted> RequestLoginCheckAsync(Guid revisionId, CancellationToken cancellationToken)
    {
        var (tenantId, userId) = await _guard.RequireAsync(CatalogCallerGuard.ConnectorsPublish).ConfigureAwait(false);
        _audit.Describe(new ProjectLinkAuditFacts(RevisionId: revisionId));
        var detail = await _store.FindRevisionAsync(tenantId, revisionId, cancellationToken).ConfigureAwait(false) ?? throw ProjectConnectionLinkException.TargetNotFound();
        DescribeRevision(detail);
        var connection = await _store.FindConnectionAsync(tenantId, detail.Link.ConnectionId, cancellationToken).ConfigureAwait(false) ?? throw ProjectConnectionLinkException.TargetNotFound();
        if (CannotCheck(connection, detail.Link, detail.Revision) is { } code)
        {
            throw Refusal(code, 409);
        }

        if (await _store.CheckLoginCheckLimitsAsync(tenantId, userId, cancellationToken).ConfigureAwait(false) is { } limit)
        {
            throw Refusal(limit, 429);
        }

        var jobId = Guid.NewGuid();
        _audit.Describe(new ProjectLinkAuditFacts(JobId: jobId));
        await _audit.RequireAsync(cancellationToken).ConfigureAwait(false);
        await _store.InsertLoginCheckAsync(tenantId, userId, revisionId, jobId, cancellationToken).ConfigureAwait(false);
        _logger.LogInformation("Link login check requested: job {JobId}, link {LinkId}, revision {RevisionId}, connection {ConnectionId}, tenant {TenantId}, user {UserId}.", jobId, detail.Link.LinkId, revisionId, detail.Link.ConnectionId, tenantId, userId);
        return new LinkLoginCheckAccepted(jobId);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Require connectors.publish.
    /// 2. Read the LinkLoginCheck job by tenant, link revision and job id; foreign, missing, another revision's and another kind are the one 404.
    /// 3. Answer status, outcome code, the fixed message of a failure code (null for OK and while open), when it finished and the job's own verdict (none unless it completed OK for a target).
    /// </remarks>
    public async Task<LinkLoginCheckStatusView> GetLoginCheckAsync(Guid revisionId, Guid jobId, CancellationToken cancellationToken)
    {
        var (tenantId, _) = await _guard.RequireAsync(CatalogCallerGuard.ConnectorsPublish).ConfigureAwait(false);
        var job = await _store.ReadLoginCheckJobAsync(tenantId, revisionId, jobId, cancellationToken).ConfigureAwait(false) ?? throw ProjectConnectionLinkException.TargetNotFound();
        var finished = job.Status is "Completed" or "Failed";
        var message = finished && job.OutcomeCode is { } outcome && outcome != "OK" ? RelationalErrorCodes.MessageFor(outcome) : null;
        return new LinkLoginCheckStatusView(job.Status, finished ? job.OutcomeCode : null, message, job.CompletedAt, job.Verdict == LoginRightsVerdict.NoEvidence ? "none" : LinkLoginRule.VerdictWord(job.Verdict));
    }

    /// <summary>The fixed refusal of this slice's codes.</summary>
    /// <param name="code">The code.</param>
    /// <param name="status">409 or 429.</param>
    /// <returns>The refusal with its fixed text.</returns>
    private static ProjectConnectionLinkException Refusal(string code, int status) => new(code, status, LinkLoginRule.MessageFor(code));

    /// <summary>Why a login check cannot be requested for a revision now, or null when it can (the open-job case is added by the caller).</summary>
    /// <param name="connection">The connection's facts, or null when missing.</param>
    /// <param name="link">The link.</param>
    /// <param name="revision">The link revision.</param>
    /// <returns>CONNECTION_ARCHIVED, NOT_RELATIONAL, CONNECTION_NOT_ACTIVE, LINK_LOGIN_NOT_AVAILABLE or null.</returns>
    /// <remarks>Steps: no connection, or an archived one; not Relational; no Active revision; then the link must be live, the revision Pending or Approved with a login pair, and the connection must have a login of its own (the Broker needs its pair to authorise the check).</remarks>
    private static string? CannotCheck(LinkConnectionFacts? connection, LinkRecord link, LinkRevisionRecord revision)
    {
        if (connection is null || connection.IsArchived)
        {
            return connection is null ? LinkLoginRule.NotAvailableCode : "CONNECTION_ARCHIVED";
        }

        if (!LinkLoginRule.IsRelational(connection.TypeKey))
        {
            return "NOT_RELATIONAL";
        }

        if (!connection.HasActiveRevision)
        {
            return "CONNECTION_NOT_ACTIVE";
        }

        var open = revision.Status is ProjectLinkRules.StatusPending or ProjectLinkRules.StatusApproved;
        return link.RemovedAt is not null || !open || revision.ScopeName is null || connection.PairScopeName is null ? LinkLoginRule.NotAvailableCode : null;
    }

    /// <summary>Whether approving a revision needs read-only evidence (the pure rule over the revision's pair, scope and keys).</summary>
    /// <param name="typeKey">The connection's type key.</param>
    /// <param name="revision">The revision.</param>
    /// <param name="selectedKeys">The revision's operation keys.</param>
    /// <param name="operations">The connection's operations.</param>
    /// <returns>True when evidence is needed.</returns>
    private static bool NeedsEvidence(string? typeKey, LinkRevisionRecord revision, IReadOnlyList<string> selectedKeys, IReadOnlyList<ConnectionOperation> operations) =>
        LinkLoginRule.RequiresReadOnlyEvidence(typeKey, revision.ScopeName is not null, revision.DataScope, selectedKeys, operations);

    /// <inheritdoc/>
    /// <remarks>Steps: require connectors.publish; the tenant's Pending revisions of live links, newest first, with display names and whether each is the caller's own request.</remarks>
    public async Task<IReadOnlyList<LinkPendingView>> ListPendingAsync(CancellationToken cancellationToken)
    {
        var (tenantId, userId) = await _guard.RequireAsync(CatalogCallerGuard.ConnectorsPublish).ConfigureAwait(false);
        var pending = await _store.ListPendingAsync(tenantId, cancellationToken).ConfigureAwait(false);
        var names = await _store.ReadDisplayNamesAsync(tenantId, pending.Where(p => p.Revision.RequestedBy is not null).Select(p => p.Revision.RequestedBy!.Value).Distinct().ToList(), cancellationToken).ConfigureAwait(false);
        return pending.Select(p => new LinkPendingView(
            p.Link.LinkId, p.Revision.RevisionId, p.Revision.ChangeKind, ProjectOf(p.Link), new LinkConnectionView(p.Link.ConnectionId, p.Link.ConnectionName, p.Link.ConnectionTypeKey),
            Login(p.Revision, p.Link, hide: false), new LinkPersonView(p.Revision.RequestedBy is { } id && names.TryGetValue(id, out var display) ? display : UnknownUser), p.Revision.RequestedAt,
            p.Revision.RequestedBy == userId)).ToList();
    }

    /// <inheritdoc/>
    /// <remarks>Steps: take tenant and user from the validated principal; a caller without connectors.publish gets zero (no refusal: the count only drives a badge); otherwise count the tenant's Pending revisions the caller did not request.</remarks>
    public async Task<int> CountPendingForMeAsync(CancellationToken cancellationToken, Guid? projectId = null)
    {
        var (tenantId, userId) = _guard.Current();
        if (!await _guard.HoldsAsync(tenantId, userId, CatalogCallerGuard.ConnectorsPublish).ConfigureAwait(false))
        {
            return 0;
        }

        return await _store.CountPendingExcludingRequesterAsync(tenantId, userId, cancellationToken, projectId).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Require connectors.publish; validate the comment (400 COMMENT_INVALID). The revision must exist (404) and be Pending (409 ALREADY_DECIDED).
    /// 2. The requester is refused (403 MAKER_CHECKER).
    /// 3. Slice L3: a Relational connection whose scope can use queries needs read-only evidence for the revision's login: otherwise 409 WRITABLE_LOGIN_NOT_ALLOWED (a Denied record, no Granted one).
    /// 4. Describe the facts, write the REQUIRED Granted record, then approve in one transaction whose re-check (SE-P10) maps any difference to 409 LINK_CHANGED and repeats rule 3 under the locks.
    /// </remarks>
    public async Task ApproveAsync(Guid revisionId, string? comment, CancellationToken cancellationToken)
    {
        var (tenantId, userId) = await _guard.RequireAsync(CatalogCallerGuard.ConnectorsPublish).ConfigureAwait(false);
        var (detail, selfApproved) = await DecidableAsync(tenantId, userId, revisionId, comment, cancellationToken).ConfigureAwait(false);
        if (await LoginBlocksAsync(tenantId, detail, cancellationToken).ConfigureAwait(false))
        {
            // Early and advisory (no Granted record for a refusal known up front); the approval transaction repeats it under the locks and stays the authority.
            throw new ProjectConnectionLinkException(LinkLoginRule.RefusalCode, 409, LinkLoginRule.RefusalMessage);
        }

        if (selfApproved)
        {
            // Marked only for an approval, and only once every refusal above has passed (S3): the record the next line writes carries SelfApproved.
            _audit.Describe(new ProjectLinkAuditFacts(SelfApproved: true));
        }

        await _audit.RequireAsync(cancellationToken).ConfigureAwait(false);
        await _store.ApproveAsync(tenantId, revisionId, userId, comment, detail.Link.ApprovedRevisionId, Recheck, cancellationToken).ConfigureAwait(false);
        _logger.LogInformation("Project link revision approved: link {LinkId}, revision {RevisionId}, tenant {TenantId}, decider {UserId}.", detail.Link.LinkId, revisionId, tenantId, userId);
    }

    /// <inheritdoc/>
    /// <remarks>Steps: as approve (permission, comment, 404, ALREADY_DECIDED, MAKER_CHECKER), then write the REQUIRED Granted record and reject; rejecting the first revision removes the link.</remarks>
    public async Task RejectAsync(Guid revisionId, string? comment, CancellationToken cancellationToken)
    {
        var (tenantId, userId) = await _guard.RequireAsync(CatalogCallerGuard.ConnectorsPublish).ConfigureAwait(false);
        var (detail, _) = await DecidableAsync(tenantId, userId, revisionId, comment, cancellationToken).ConfigureAwait(false);
        await _audit.RequireAsync(cancellationToken).ConfigureAwait(false);
        await _store.RejectAsync(tenantId, revisionId, userId, comment, cancellationToken).ConfigureAwait(false);
        _logger.LogInformation("Project link revision rejected: link {LinkId}, revision {RevisionId}, tenant {TenantId}, decider {UserId}.", detail.Link.LinkId, revisionId, tenantId, userId);
    }

    /// <inheritdoc/>
    /// <remarks>Steps: the revision must exist (404) and be Pending (409 ALREADY_DECIDED); only its requester or a tenant Admin may withdraw it (403 WITHDRAW_NOT_ALLOWED); write the REQUIRED Granted record and withdraw.</remarks>
    public async Task WithdrawAsync(Guid revisionId, CancellationToken cancellationToken)
    {
        var (tenantId, userId) = _guard.Current();
        _audit.Describe(new ProjectLinkAuditFacts(RevisionId: revisionId));
        var detail = await _store.FindRevisionAsync(tenantId, revisionId, cancellationToken).ConfigureAwait(false) ?? throw ProjectConnectionLinkException.TargetNotFound();
        DescribeRevision(detail);
        if (detail.Revision.Status != ProjectLinkRules.StatusPending)
        {
            throw AlreadyDecided();
        }

        if (detail.Revision.RequestedBy != userId && !await _access.IsTenantAdministratorAsync(tenantId, userId, cancellationToken).ConfigureAwait(false))
        {
            throw new ProjectConnectionLinkException("WITHDRAW_NOT_ALLOWED", 403, "Only the person who asked for this change, or an administrator, can withdraw it.");
        }

        await _audit.RequireAsync(cancellationToken).ConfigureAwait(false);
        await _store.WithdrawAsync(tenantId, revisionId, userId, cancellationToken).ConfigureAwait(false);
        _logger.LogInformation("Project link revision withdrawn: link {LinkId}, revision {RevisionId}, tenant {TenantId}, user {UserId}.", detail.Link.LinkId, revisionId, tenantId, userId);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. The link must be live (404). A tenant Admin or a connectors.publish holder may remove any link; otherwise the caller must reach the project (404) and administer it (403 PROJECT_ADMIN_REQUIRED).
    /// 2. Write the REQUIRED Granted record, then remove the link and withdraw its Pending revision in one transaction. No approval is needed: it only takes access away.
    /// </remarks>
    public async Task RemoveAsync(Guid linkId, CancellationToken cancellationToken)
    {
        var (tenantId, userId) = _guard.Current();
        _audit.Describe(new ProjectLinkAuditFacts(LinkId: linkId));
        var link = await _store.FindLinkAsync(tenantId, linkId, cancellationToken).ConfigureAwait(false);
        if (link is null || link.RemovedAt is not null)
        {
            throw ProjectConnectionLinkException.TargetNotFound();
        }

        _audit.Describe(new ProjectLinkAuditFacts(ConnectionId: link.ConnectionId, ProjectId: link.ProjectId, AssetId: link.Approved?.AssetId, TargetType: link.Approved?.TargetType, ScopeName: link.Approved?.ScopeName));
        var privileged = await _access.IsTenantAdministratorAsync(tenantId, userId, cancellationToken).ConfigureAwait(false)
            || await _guard.HoldsAsync(tenantId, userId, CatalogCallerGuard.ConnectorsPublish).ConfigureAwait(false);
        if (!privileged)
        {
            await RequireWriterAsync(tenantId, userId, link.ProjectId, cancellationToken).ConfigureAwait(false);
        }

        await _audit.RequireAsync(cancellationToken).ConfigureAwait(false);
        if (await _store.RemoveAsync(tenantId, linkId, userId, cancellationToken).ConfigureAwait(false))
        {
            _logger.LogInformation("Project link removed: link {LinkId}, tenant {TenantId}, user {UserId}.", linkId, tenantId, userId);
        }
    }

    /// <summary>The early (advisory) form of the read-only rule: reads the connection, its operations and the evidence as the view does.</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="detail">The revision with its link.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>True when approving would be refused as WRITABLE_LOGIN_NOT_ALLOWED.</returns>
    /// <remarks>Steps: read the connection (a missing one is left to the approval's own re-check); ask the pure rule whether evidence is needed (no evidence read when it is not); read the evidence and ask whether its verdict blocks.</remarks>
    private async Task<bool> LoginBlocksAsync(Guid tenantId, LinkRevisionDetail detail, CancellationToken cancellationToken)
    {
        var connection = await _store.FindConnectionAsync(tenantId, detail.Link.ConnectionId, cancellationToken).ConfigureAwait(false);
        if (connection is null || !LinkLoginRule.IsRelational(connection.TypeKey) || detail.Revision.ScopeName is null)
        {
            return false;
        }

        var operations = await _store.ListOperationsAsync(tenantId, detail.Link.ConnectionId, cancellationToken).ConfigureAwait(false);
        if (!NeedsEvidence(connection.TypeKey, detail.Revision, detail.Operations, operations))
        {
            return false;
        }

        var evidence = await _store.ReadLoginEvidenceAsync(tenantId, detail.Link.LinkId, detail.Link.ConnectionId, detail.Revision.TargetType, detail.Revision.ScopeName, cancellationToken).ConfigureAwait(false);
        return LinkLoginRule.Blocks(evidence.Verdict);
    }

    /// <summary>The checks both decisions share: comment shape, the revision exists and is Pending, and the decider is not the requester. Describes the audit facts on the way, except the self-approved mark, which the caller sets (approval only).</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="userId">The decider.</param>
    /// <param name="revisionId">The revision.</param>
    /// <param name="comment">The comment.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The revision with its link, and whether the decider is the requester and the tenant allows it (a self-approval; the approve path marks the audit, reject never does).</returns>
    private async Task<(LinkRevisionDetail Detail, bool SelfApproved)> DecidableAsync(Guid tenantId, Guid userId, Guid revisionId, string? comment, CancellationToken cancellationToken)
    {
        _audit.Describe(new ProjectLinkAuditFacts(RevisionId: revisionId));
        if (!ProjectLinkRules.IsValidComment(comment))
        {
            throw new ProjectConnectionLinkException("COMMENT_INVALID", 400, "The comment can be at most 1,000 characters and cannot contain control characters.");
        }

        var detail = await _store.FindRevisionAsync(tenantId, revisionId, cancellationToken).ConfigureAwait(false) ?? throw ProjectConnectionLinkException.TargetNotFound();
        DescribeRevision(detail);
        if (detail.Revision.Status != ProjectLinkRules.StatusPending)
        {
            throw AlreadyDecided();
        }

        // The one approval rule (build-simple-approvals): the requester is refused only while the tenant requires a second person; otherwise the decision is marked self-approved.
        var requireSecondPerson = await _approvals.RequireSecondPersonOrStrictAsync(tenantId, cancellationToken).ConfigureAwait(false);
        var makers = detail.Revision.RequestedBy is { } requester ? new[] { requester } : Array.Empty<Guid>();
        var verdict = _approvals.JudgeOrStrict(requireSecondPerson, userId, makers);
        if (verdict == ApprovalVerdict.Refused)
        {
            throw new ProjectConnectionLinkException("MAKER_CHECKER", 403, "You cannot approve or reject your own request. A different person with connectors.publish must decide it.");
        }

        return (detail, verdict == ApprovalVerdict.SelfApproved);
    }

    /// <summary>Describes the audit facts of a stored revision.</summary>
    /// <param name="detail">The revision with its link.</param>
    private void DescribeRevision(LinkRevisionDetail detail) =>
        _audit.Describe(new ProjectLinkAuditFacts(
            detail.Link.LinkId, detail.Revision.RevisionId, detail.Link.ConnectionId, detail.Link.ProjectId, detail.Revision.AssetId, detail.Revision.TargetType, detail.Revision.ScopeName,
            detail.Revision.DataScope, detail.Operations.Count, detail.Revision.ChangeKind));

    /// <summary>The approval re-check (SE-P10), run by the store inside the approval transaction on the rows it just locked.</summary>
    /// <param name="snapshot">The locked facts.</param>
    /// <returns>Null when everything still holds; otherwise a short reason (the answer is 409 LINK_CHANGED either way).</returns>
    /// <remarks>
    /// Steps: the link is live; the connection exists, is Active and not archived; the login (when any) still exists as a Credential asset with exactly the frozen pair and still of the shared
    /// scope or the link's own project, still accepted by the kind rule and still passing SE-P01 provenance; a connection with a login pair still has one on the revision and a connection with
    /// none still has none; every Selected operation key is still an operation of the connection; and (slice L3) a Relational connection whose scope can use queries has ReadOnly evidence for the
    /// revision's login, read inside the same transaction, or the reason is <see cref="LinkLoginRule.RecheckReason"/>.
    /// </remarks>
    private static string? Recheck(ApprovalSnapshot snapshot)
    {
        var link = snapshot.Detail.Link;
        var revision = snapshot.Detail.Revision;
        var connection = snapshot.Connection;
        if (link.RemovedAt is not null)
        {
            return "link removed";
        }

        if (connection is null || connection.IsArchived || !connection.HasActiveRevision)
        {
            return "connection not active";
        }

        if ((connection.PairTargetType is not null) != (revision.AssetId is not null))
        {
            return "login requirement changed";
        }

        if (revision.AssetId is not null)
        {
            var asset = snapshot.Asset;
            if (asset is null || asset.AssetId != revision.AssetId
                || !string.Equals(asset.TargetType, revision.TargetType, StringComparison.OrdinalIgnoreCase) || !string.Equals(asset.ScopeName, revision.ScopeName, StringComparison.OrdinalIgnoreCase))
            {
                return "login changed";
            }

            if (asset.ProjectId is not null && asset.ProjectId != link.ProjectId)
            {
                return "login project changed";
            }

            if (!CredentialKindRule.Accepts(connection.PairTargetType, connection.MailboxProtocol, asset.TargetType, asset.Kind))
            {
                return "login kind not accepted";
            }

            if (IsReplacedConnectionPair(connection, asset.TargetType, asset.ScopeName))
            {
                return "login replaced on the connection";
            }

            if (!LinkPairProvenanceRule.IsAllowed(IsConnectionPair(connection, asset.TargetType, asset.ScopeName), snapshot.Scope.Registered, snapshot.Scope.ProjectId, link.ProjectId, asset.ProjectId))
            {
                return "login not allowed for this project";
            }
        }

        if (revision.AllowSend && !connection.MailboxCanSend)
        {
            return "connection cannot send";
        }

        if (revision.DataScope == ProjectLinkRules.DataScopeSelected)
        {
            var offered = snapshot.CurrentOperationKeys.ToHashSet(StringComparer.Ordinal);
            if (snapshot.Detail.Operations.Any(k => !offered.Contains(k)))
            {
                return "operation no longer offered";
            }
        }

        // Slice L3, last on purpose: every other difference is LINK_CHANGED; this one is its own refusal (the store maps the reason to WRITABLE_LOGIN_NOT_ALLOWED).
        if (LinkLoginRule.RequiresReadOnlyEvidence(connection.TypeKey, revision.ScopeName is not null, revision.DataScope, snapshot.Detail.Operations, snapshot.CurrentOperations ?? Array.Empty<ConnectionOperation>())
            && LinkLoginRule.Blocks(snapshot.LoginVerdict))
        {
            return LinkLoginRule.RecheckReason;
        }

        return null;
    }

    /// <summary>Refuses a send permission on a connection that cannot send (build-send-email-step).</summary>
    /// <param name="connection">The connection's facts.</param>
    /// <param name="requested">True when the request switches the permission on.</param>
    /// <remarks>Steps: only a mailbox connection can be allowed to send (400 SEND_NOT_AVAILABLE), and only one whose Active revision is approved for sending (400 CONNECTION_CANNOT_SEND). Switching it off is always allowed.</remarks>
    private static void RequireSendable(LinkConnectionFacts connection, bool requested)
    {
        if (!requested)
        {
            return;
        }

        if (!string.Equals(connection.TypeKey, "mailbox", StringComparison.Ordinal))
        {
            throw new ProjectConnectionLinkException("SEND_NOT_AVAILABLE", 400, "Only a mailbox connection can be allowed to send email.");
        }

        if (!connection.MailboxCanSend)
        {
            throw new ProjectConnectionLinkException("CONNECTION_CANNOT_SEND", 400, "This connection is not approved to send email. Switch on \"This connection can send email\" on the connection and get it approved first.");
        }
    }

    /// <summary>Validates the login and the data scope of a request or change; shared by both so the rules cannot differ.</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="connection">The connection's facts.</param>
    /// <param name="projectId">The link's project, or null.</param>
    /// <param name="assetId">The requested login, or null.</param>
    /// <param name="dataScope">The wire data scope.</param>
    /// <param name="operations">The requested operation keys.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The asset facts (or null), the stored data scope and the distinct operation keys.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Login: a connection with a pair needs one (400 LOGIN_REQUIRED); a connection without one takes none (400 LOGIN_NOT_ALLOWED). The asset must exist in the tenant and be shared or of this project
    ///    (404 LINK_TARGET_NOT_FOUND), pass SE-P01 provenance (the same 404) and the kind rule (400 LOGIN_KIND_NOT_ACCEPTED).
    /// 2. Data: all takes no keys; selected takes 1 to 500 distinct keys, each an operation of the connection (400 OPERATION_UNKNOWN); a connection with no operations is always all (400 DATA_SCOPE_INVALID).
    /// </remarks>
    private async Task<(LinkAssetFacts? Asset, string Scope, IReadOnlyList<string> Keys)> ValidateContentAsync(
        Guid tenantId, LinkConnectionFacts connection, Guid? projectId, Guid? assetId, string? dataScope, IReadOnlyList<string?>? operations, CancellationToken cancellationToken,
        IReadOnlyList<ConnectionOperation>? offeredOverride = null)
    {
        LinkAssetFacts? asset = null;
        if (connection.PairTargetType is null)
        {
            if (assetId is not null)
            {
                throw new ProjectConnectionLinkException("LOGIN_NOT_ALLOWED", 400, "This connection does not sign in with a login, so no login can be chosen.");
            }
        }
        else
        {
            if (assetId is null || assetId == Guid.Empty)
            {
                throw new ProjectConnectionLinkException("LOGIN_REQUIRED", 400, "Choose how this project signs in: pick a login or add a new one.");
            }

            asset = await _store.FindAssetAsync(tenantId, assetId.Value, cancellationToken).ConfigureAwait(false);
            if (asset is null || (asset.ProjectId is not null && asset.ProjectId != projectId)
                || !await ProvenanceAsync(tenantId, connection, asset, projectId, cancellationToken).ConfigureAwait(false))
            {
                throw ProjectConnectionLinkException.TargetNotFound();
            }

            if (IsReplacedConnectionPair(connection, asset.TargetType, asset.ScopeName))
            {
                throw LoginReplaced();
            }

            if (!CredentialKindRule.Accepts(connection.PairTargetType, connection.MailboxProtocol, asset.TargetType, asset.Kind))
            {
                throw new ProjectConnectionLinkException(
                    "LOGIN_KIND_NOT_ACCEPTED", 400,
                    "Only " + CredentialKindRule.OfferedLabel(connection.PairTargetType, connection.MailboxProtocol) + " logins can be used with this connection.");
            }
        }

        var scope = ProjectLinkRules.NormalizeDataScope(dataScope)
            ?? throw new ProjectConnectionLinkException("DATA_SCOPE_INVALID", 400, "Choose all of the connection's data, or pick the operations this project may use.");
        var keys = ProjectLinkRules.NormalizeKeys(operations)
            ?? throw new ProjectConnectionLinkException("OPERATION_UNKNOWN", 400, "One or more of the chosen operations are not valid.");
        if (scope == ProjectLinkRules.DataScopeAll)
        {
            if (keys.Count > 0)
            {
                throw new ProjectConnectionLinkException("DATA_SCOPE_INVALID", 400, "Operations are listed only when the project may use just what it picks.");
            }

            return (asset, scope, keys);
        }

        var offered = offeredOverride ?? await _store.ListOperationsAsync(tenantId, connection.ConnectionId, cancellationToken).ConfigureAwait(false);
        if (offered.Count == 0 || keys.Count == 0)
        {
            throw new ProjectConnectionLinkException("DATA_SCOPE_INVALID", 400, offered.Count == 0
                ? "This connection has no separate data to pick; the project can use all of it."
                : "Pick at least one operation, or choose all of the connection's data.");
        }

        var known = offered.Select(o => o.Key).ToHashSet(StringComparer.Ordinal);
        if (keys.Any(k => !known.Contains(k)))
        {
            throw new ProjectConnectionLinkException("OPERATION_UNKNOWN", 400, "One or more of the chosen operations do not belong to this connection.");
        }

        return (asset, scope, keys);
    }

    /// <summary>SE-P01: whether the asset's pair may be delivered to a link of this project (the pure rule, with the registry read).</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="connection">The connection.</param>
    /// <param name="asset">The asset.</param>
    /// <param name="projectId">The link's project.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>True when allowed.</returns>
    private async Task<bool> ProvenanceAsync(Guid tenantId, LinkConnectionFacts connection, LinkAssetFacts asset, Guid? projectId, CancellationToken cancellationToken)
    {
        var isOwn = IsConnectionPair(connection, asset.TargetType, asset.ScopeName);
        if (isOwn)
        {
            return true;
        }

        var registration = await _store.FindScopeRegistrationAsync(tenantId, asset.TargetType, asset.ScopeName, cancellationToken).ConfigureAwait(false);
        return LinkPairProvenanceRule.IsAllowed(false, registration.Registered, registration.ProjectId, projectId, asset.ProjectId);
    }

    /// <summary>Tells whether a pair equals the connection's own Active pair (case-insensitive, as scope pairs compare everywhere).</summary>
    /// <param name="connection">The connection.</param>
    /// <param name="targetType">The target type.</param>
    /// <param name="scopeName">The scope name.</param>
    /// <returns>True when equal.</returns>
    private static bool IsConnectionPair(LinkConnectionFacts connection, string targetType, string scopeName) =>
        connection.PairTargetType is not null && connection.PairScopeName is not null
        && string.Equals(connection.PairTargetType, targetType, StringComparison.OrdinalIgnoreCase) && string.Equals(connection.PairScopeName, scopeName, StringComparison.OrdinalIgnoreCase);

    /// <summary>SE-A03: tells whether a pair equals a Superseded or Discarded revision pair of the connection that differs from its Active pair (a login the connection replaced).</summary>
    /// <param name="connection">The connection.</param>
    /// <param name="targetType">The target type.</param>
    /// <param name="scopeName">The scope name.</param>
    /// <returns>True when the pair was replaced on the connection and is not its Active pair.</returns>
    /// <remarks>Steps: the Active pair always wins (never "replaced"); otherwise compare with every prior pair, case-insensitive.</remarks>
    private static bool IsReplacedConnectionPair(LinkConnectionFacts connection, string targetType, string scopeName) =>
        !IsConnectionPair(connection, targetType, scopeName)
        && connection.PriorPairs is { Count: > 0 } prior
        && prior.Any(p => string.Equals(p.TargetType, targetType, StringComparison.OrdinalIgnoreCase) && string.Equals(p.ScopeName, scopeName, StringComparison.OrdinalIgnoreCase));

    /// <summary>The refusal for a login whose pair the connection replaced (plain words, no pair or asset detail).</summary>
    /// <returns>The exception (400 LOGIN_REPLACED_ON_CONNECTION).</returns>
    private static ProjectConnectionLinkException LoginReplaced() =>
        new("LOGIN_REPLACED_ON_CONNECTION", 400, "This connection no longer signs in with that login. Pick a different login.");

    /// <summary>Whether "Add a new login" is possible for the connection, and the fixed reason when it is not.</summary>
    /// <param name="connection">The connection.</param>
    /// <returns>The ability and reason.</returns>
    /// <remarks>Steps: a login carries no value any more, so the answer comes from the connection type alone (the caller's permission was checked by the caller): browser, SQL and mailbox (IMAP or Graph) connections with a credential target can add one; anything else is LOGIN_TYPE_NOT_SUPPORTED.</remarks>
    private static (bool CanAdd, string? Reason) AddLoginAbility(LinkConnectionFacts connection) =>
        connection.PairTargetType is null || connection.TypeKey is not ("browser" or "sql-server" or "mailbox")
            ? (false, "LOGIN_TYPE_NOT_SUPPORTED")
            : (true, null);

    /// <summary>Counts one request or change against the per-user limit.</summary>
    /// <param name="userId">The caller.</param>
    private void Limit(Guid userId)
    {
        if (!_limiter.TryAcquire(userId))
        {
            throw new ProjectConnectionLinkException("LINK_RATE_LIMITED", 429, "Too many link requests and changes were made recently. Wait a few minutes and try again.");
        }
    }

    /// <summary>A project the caller cannot reach and a missing one are the same 404.</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="userId">The caller.</param>
    /// <param name="projectId">The project.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    private async Task RequireAccessAsync(Guid tenantId, Guid userId, Guid projectId, CancellationToken cancellationToken)
    {
        if (projectId == Guid.Empty || !await _access.CanAccessAsync(tenantId, userId, projectId, cancellationToken).ConfigureAwait(false))
        {
            throw ProjectConnectionLinkException.TargetNotFound();
        }
    }

    /// <summary>Access (404) then project admin (403 PROJECT_ADMIN_REQUIRED).</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="userId">The caller.</param>
    /// <param name="projectId">The project.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    private async Task RequireProjectAdminAsync(Guid tenantId, Guid userId, Guid projectId, CancellationToken cancellationToken)
    {
        await RequireAccessAsync(tenantId, userId, projectId, cancellationToken).ConfigureAwait(false);
        if (!await _access.CanAdministerAsync(tenantId, userId, projectId, cancellationToken).ConfigureAwait(false))
        {
            throw AdminRequired();
        }
    }

    /// <summary>The write gate: a project admin of the project, or a tenant Admin when there is no project.</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="userId">The caller.</param>
    /// <param name="projectId">The link's project, or null.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    private async Task RequireWriterAsync(Guid tenantId, Guid userId, Guid? projectId, CancellationToken cancellationToken)
    {
        if (projectId is { } project)
        {
            await RequireProjectAdminAsync(tenantId, userId, project, cancellationToken).ConfigureAwait(false);
        }
        else if (!await _access.IsTenantAdministratorAsync(tenantId, userId, cancellationToken).ConfigureAwait(false))
        {
            throw AdminRequired();
        }
    }

    /// <summary>The connection must exist (404) and be Active and not archived (409 CONNECTION_NOT_ACTIVE).</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="connectionId">The connection.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The connection facts.</returns>
    private async Task<LinkConnectionFacts> RequireActiveConnectionAsync(Guid tenantId, Guid connectionId, CancellationToken cancellationToken)
    {
        var connection = await _store.FindConnectionAsync(tenantId, connectionId, cancellationToken).ConfigureAwait(false) ?? throw ProjectConnectionLinkException.TargetNotFound();
        if (connection.IsArchived || !connection.HasActiveRevision)
        {
            throw new ProjectConnectionLinkException("CONNECTION_NOT_ACTIVE", 409, "This connection is not approved yet, or it was archived, so projects cannot be linked to it.");
        }

        return connection;
    }

    /// <summary>Whether the caller reaches and administers a link's project (a link with no project: only a tenant Admin).</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="userId">The caller.</param>
    /// <param name="projectId">The project, or null.</param>
    /// <param name="isAdmin">Whether the caller is a tenant Admin.</param>
    /// <param name="cache">Per-call cache by project.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Reach and administer.</returns>
    private async Task<(bool Access, bool Admin)> ReachAsync(
        Guid tenantId, Guid userId, Guid? projectId, bool isAdmin, Dictionary<Guid, (bool Access, bool Admin)> cache, CancellationToken cancellationToken)
    {
        if (projectId is not { } project)
        {
            return (isAdmin, isAdmin);
        }

        if (!cache.TryGetValue(project, out var value))
        {
            var access = await _access.CanAccessAsync(tenantId, userId, project, cancellationToken).ConfigureAwait(false);
            value = (access, access && await _access.CanAdministerAsync(tenantId, userId, project, cancellationToken).ConfigureAwait(false));
            cache[project] = value;
        }

        return value;
    }

    /// <summary>Builds the row of a link for one caller.</summary>
    /// <param name="link">The link.</param>
    /// <param name="userId">The caller.</param>
    /// <param name="canAdmin">The caller administers the link's project.</param>
    /// <param name="canPublish">The caller holds connectors.publish.</param>
    /// <param name="isAdmin">The caller is a tenant Admin.</param>
    /// <param name="hideLogin">True to hide the login (SE-P08); the pending revision id, the operation keys and the approved revision id are hidden too (SE-A04).</param>
    /// <returns>The row.</returns>
    private static ProjectLinkRowView Row(LinkRecord link, Guid userId, bool canAdmin, bool canPublish, bool isAdmin, bool hideLogin)
    {
        var shown = link.Approved ?? link.Pending;
        var pending = link.Pending;
        var status = link.Approved is null ? "WaitingForApproval" : pending is null ? "Approved" : "ChangeWaitingForApproval";
        var scope = (link.Approved ?? link.Pending)?.DataScope ?? ProjectLinkRules.DataScopeAll;
        return new ProjectLinkRowView(
            link.LinkId, ProjectOf(link), link.Origin, status, shown is null ? null : Login(shown, link, hideLogin), scope == ProjectLinkRules.DataScopeSelected ? "selected" : "all",
            shown?.OperationCount ?? 0, hideLogin ? null : pending?.RevisionId, canAdmin && pending is null && link.Approved is not null,
            pending is not null && !hideLogin && (pending.RequestedBy == userId || isAdmin), !hideLogin && (canAdmin || isAdmin || canPublish),
            hideLogin ? Array.Empty<string>() : link.Approved?.OperationKeys ?? Array.Empty<string>(), hideLogin ? null : link.Approved?.RevisionId, !hideLogin && shown?.AllowSend == true);
    }

    /// <summary>The project of a link as a view, or null for workflows outside a project.</summary>
    /// <param name="link">The link.</param>
    /// <returns>The view or null.</returns>
    private static LinkProjectView? ProjectOf(LinkRecord link) =>
        link.ProjectId is { } id ? new LinkProjectView(id, link.ProjectName ?? string.Empty) : null;

    /// <summary>The login of a revision as a view; a login with no asset (connection without one) is null.</summary>
    /// <param name="revision">The revision.</param>
    /// <param name="link">The link.</param>
    /// <param name="hide">True to hide the asset id and name.</param>
    /// <returns>The view or null.</returns>
    private static LinkLoginView? Login(LinkRevisionRecord revision, LinkRecord link, bool hide)
    {
        if (revision.AssetId is null)
        {
            return null;
        }

        var scope = revision.AssetProjectId is not null && revision.AssetProjectId == link.ProjectId ? "project" : "shared";
        var kind = CredentialKindRule.KindLabel(revision.TargetType, revision.AssetKind);
        return hide ? new LinkLoginView(null, "Project login", "project", kind) : new LinkLoginView(revision.AssetId, revision.AssetName ?? "Login", scope, kind);
    }

    /// <summary>Builds a data scope view, resolving each key to its current name and kind.</summary>
    /// <param name="mode">All or Selected.</param>
    /// <param name="keys">The listed keys.</param>
    /// <param name="offered">The connection's current operations.</param>
    /// <returns>The view.</returns>
    private static LinkDataScopeView DataScopeView(string mode, IReadOnlyList<string> keys, IReadOnlyList<ConnectionOperation> offered)
    {
        var byKey = offered.ToDictionary(o => o.Key, StringComparer.Ordinal);
        var listed = mode == ProjectLinkRules.DataScopeSelected
            ? keys.Select(k => byKey.TryGetValue(k, out var o) ? new LinkScopeOperationView(o.Key, o.DisplayName, o.Kind, o.Label, o.Description, o.ReadsFrom) : new LinkScopeOperationView(k, k, "Operation", "Operation")).ToList()
            : new List<LinkScopeOperationView>();
        return new LinkDataScopeView(mode == ProjectLinkRules.DataScopeSelected ? "selected" : "all", listed, offered.Count);
    }

    /// <summary>Builds the audit facts of a write.</summary>
    /// <param name="linkId">The link.</param>
    /// <param name="revisionId">The revision.</param>
    /// <param name="connectionId">The connection.</param>
    /// <param name="projectId">The project.</param>
    /// <param name="asset">The login.</param>
    /// <param name="scope">The data scope.</param>
    /// <param name="operationCount">The number of keys.</param>
    /// <param name="changeKind">The change kind.</param>
    /// <returns>The facts.</returns>
    private static ProjectLinkAuditFacts Facts(Guid linkId, Guid revisionId, Guid connectionId, Guid? projectId, LinkAssetFacts? asset, string scope, int operationCount, string changeKind) =>
        new(linkId, revisionId, connectionId, projectId, asset?.AssetId, asset?.TargetType, asset?.ScopeName, scope, operationCount, changeKind);

    /// <summary>The 403 of a caller who is not a project admin.</summary>
    /// <returns>The refusal.</returns>
    private static ProjectConnectionLinkException AdminRequired() =>
        new("PROJECT_ADMIN_REQUIRED", 403, "Only a project admin of this project (or an administrator) can link connections to it.");

    /// <summary>The 409 of the loser of a race, or of a revision that was already decided.</summary>
    /// <returns>The refusal.</returns>
    private static ProjectConnectionLinkException AlreadyDecided() =>
        new("ALREADY_DECIDED", 409, "This request was already decided, withdrawn or removed.");
}

/// <summary>An in-memory sliding-window limiter: 20 requests and changes per user per 10 minutes, per process.</summary>
public sealed class SlidingWindowProjectLinkRateLimiter : IProjectLinkRateLimiter
{
    private readonly object _gate = new();
    private readonly Dictionary<Guid, Queue<DateTimeOffset>> _hits = new();
    private readonly TimeProvider _time;

    /// <summary>Creates the limiter.</summary>
    /// <param name="time">The clock (injectable for tests).</param>
    public SlidingWindowProjectLinkRateLimiter(TimeProvider time) => _time = time;

    /// <inheritdoc/>
    /// <remarks>Steps: drop hits older than the window; refuse (without counting) when the user already has 20; otherwise record this one.</remarks>
    public bool TryAcquire(Guid userId)
    {
        var now = _time.GetUtcNow();
        lock (_gate)
        {
            if (!_hits.TryGetValue(userId, out var queue))
            {
                queue = new Queue<DateTimeOffset>();
                _hits[userId] = queue;
            }

            while (queue.Count > 0 && now - queue.Peek() > ProjectLinkRules.RateLimitWindow)
            {
                queue.Dequeue();
            }

            if (queue.Count >= ProjectLinkRules.RateLimitPerWindow)
            {
                return false;
            }

            queue.Enqueue(now);
            return true;
        }
    }
}
