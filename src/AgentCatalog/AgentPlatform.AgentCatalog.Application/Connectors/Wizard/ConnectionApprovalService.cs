// File: ConnectionApprovalService.cs
// IConnectionApprovalService: the ONE approval per connection (build-connection-wizard deliverable 2, threat model connection-wizard.md section 5.5 points 3 to 8, controls W18 and
// W19). A wizard connection is two things that must go live together: its generated definition VERSION (a manifest) and its connection REVISION (base URL, credential scope,
// parameters). One SUBMISSION covers both; a SECOND person with connectors.publish approves it, and approval publishes the version and activates the revision in ONE transaction.
//   * Submit (connectors.manage): records the SHA-256 of the manifest and of the canonical revision content. Any later save of the revision, its details or the owned Draft version
//     supersedes the submission (a trigger, so a legacy-route save does too): the approver sees "changed since submitted" and the author must resubmit.
//   * Approve (connectors.publish): the caller must be neither the SUBMITTER nor a CONTRIBUTOR (anyone who saved any part of the revision OR inserted or edited the submitted Draft definition
//     version, with or without a Draft revision: A saves, B saves, A approves is refused), must send If-Match
//     (the Draft revision's token) and ECHO both hashes of what was shown; under the lock the hashes are recomputed (409 SUBMISSION_STALE on any difference), the validators run
//     again over the locked content, and only then are the version published and the revision activated, atomically. SQL triggers repeat the "approver is not the submitter or author" rule against the tenant setting (the contributor rule was removed by build-simple-approvals, 2026-12-02).
// build-simple-approvals: the maker may ask for the connection's first project link in the same submission (a Pending link revision tied to it); one Approve activates both in ONE transaction, and withdrawing or superseding the submission withdraws the link.
//   * Withdraw (connectors.manage): returns a Pending submission to Draft; only the submitter or a tenant Admin may (owner decision SE-D02 (a), 403 MAKER_CHECKER otherwise).
//   * The read model shows the approver the generated definition (the whole manifest when new, else the diff with methods of added and removed operations), the revision diff, the
//     credential line "Credential <scope> will be sent to <host:port>: this connection's destination only" (or that another approved connection binds the credential elsewhere), the contributors and the two hashes.
// Every decision is audited through IConnectionWizardAudit: the Granted record is written FIRST and required (on failure nothing is applied), a refusal is audited Denied with its code,
// and a change that fails after its Granted record is followed by a best-effort Error record: a crash can over-record, never under-record.
// build-project-connections-b (slice B3b, the approval side of queries): approval re-checks the definition's Draft against EVERY version that was ever published (SE-B10: 400 OPERATION_KEY_REUSED,
// audited Denied); a submission that adds or changes a query is refused 409 WRITABLE_LOGIN_NOT_ALLOWED when the newest write-rights result for the revision being activated reports that the login
// can change data or no result exists (SE-B11, owner change 2026-11-27: there is no acknowledgement tick); the approved audit record carries the query counts and keys (SE-B09); the review view
// shows the relational operations in full (kind, SQL for connectors.manage and connectors.publish holders only, inputs, columns, reads-from, the last test, columns a table gains and how many links
// picked it, tools pinned to a removed key) and decides "changed" by content fingerprint and column set (SE-B10, SE-B14, SE-B17, SE-B18).

using AgentPlatform.AgentCatalog.Application.Services;
using AgentPlatform.AgentCatalog.Domain.Exceptions;
using AgentPlatform.AgentCatalog.Domain.Rules;
using AgentPlatform.AgentCatalog.Application.ProjectLinks;
using AgentPlatform.AgentCatalog.Application.Connectors.Data;
using AgentPlatform.AgentToolkit.Application.Manifests;
using AgentPlatform.CredentialHosts.Domain;
using AgentPlatform.RelationalEngine.Application.Manifests;
using AgentPlatform.RelationalEngine.Application.Provider;
using AgentPlatform.RelationalEngine.Application.Validation;
using AgentPlatform.RelationalEngine.Domain;
using Microsoft.Extensions.Logging;
using System.Text.Json;

namespace AgentPlatform.AgentCatalog.Application.Connectors.Wizard;

/// <summary>Submit, approve, withdraw and read the one approval of a connection.</summary>
public interface IConnectionApprovalService
{
    /// <summary>
    /// Submits the connection's Draft (revision plus owned definition Draft) for approval. Needs connectors.manage.
    /// build-simple-approvals: <paramref name="link"/> optionally asks for the connection's first project link in the same step (a Pending link revision tied to the submission; one Approve activates both).
    /// </summary>
    Task<SubmissionRecord> SubmitAsync(Guid connectionId, CancellationToken cancellationToken, SubmissionLinkRequest? link = null);

    /// <summary>Reads one submission with the generated definition diff, the revision diff, the credential line and the contributors. Needs agents.view.</summary>
    Task<SubmissionView> GetAsync(Guid submissionId, CancellationToken cancellationToken);

    /// <summary>Reads the connection's newest submission (any status) as <see cref="GetAsync"/> does. Needs agents.view. Not found when the connection never had one.</summary>
    Task<SubmissionView> GetLatestAsync(Guid connectionId, CancellationToken cancellationToken);

    /// <summary>Approves a submission: connectors.publish, If-Match, both hashes echoed, a caller the one approval rule accepts (not the submitter or an author, unless the tenant allows self-approval). Approves the tied first project link, if any, in the same transaction.</summary>
    Task ApproveAsync(Guid submissionId, string? expectedRowVersion, ApprovalEcho echo, CancellationToken cancellationToken);

    /// <summary>Withdraws a Pending submission. Needs connectors.manage.</summary>
    Task WithdrawAsync(Guid submissionId, CancellationToken cancellationToken);
}

/// <summary>Implements <see cref="IConnectionApprovalService"/>.</summary>
public sealed class ConnectionApprovalService : IConnectionApprovalService
{
    private readonly IConnectionApprovalStore _store;
    private readonly IConnectionStore _connections;
    private readonly IRegisteredEngineSource _engines;
    private readonly EngineManifestValidator _validator;
    private readonly ConnectionContentChecker _checker;
    private readonly RelationalDetailsChecker? _relationalChecker;
    private readonly CatalogCallerGuard _guard;
    private readonly IConnectionWizardAudit? _audit;
    private readonly ICredentialHostPolicy? _hostPolicy;
    private readonly ICredentialLoginMarkerReader? _markers;
    private readonly IProjectConnectionLinkStore? _links;
    private readonly ILogger<ConnectionApprovalService> _logger;
    private readonly IProjectConnectionLinkService? _linkService;
    private readonly IApprovalPolicy? _approvals;

    /// <summary>Creates the service.</summary>
    /// <param name="store">Persistence and the atomic approval.</param>
    /// <param name="connections">Reads the credential scope catalogue.</param>
    /// <param name="engines">The registered engines (C7).</param>
    /// <param name="validator">The shared manifest validator.</param>
    /// <param name="baseUrlPolicy">The platform's base URL policy (C21).</param>
    /// <param name="guard">Resolves the caller and checks permissions.</param>
    /// <param name="logger">Audit log (ids only, C17).</param>
    /// <param name="audit">The platform audit seam; null (a host without it) refuses every action that needs a required record.</param>
    /// <param name="hostPolicy">The destination binding rule for the credential line; null shows "unknown".</param>
    /// <param name="relationalChecker">The relational details rules (SQL Server connections); null refuses to submit or approve a relational connection (fail closed).</param>
    /// <param name="markers">Reads the "login replaced" marker of the credential pair for the credential line (SE-L01). Null leaves it empty.</param>
    /// <param name="links">build-project-connections: reads how many project links use the current login (SE-P07) and whether a submitted pair is a project's login (SE-P16) for the credential line. Null leaves both empty.</param>
    /// <param name="linkService">build-simple-approvals: validates the first project link a maker asks for at submission. Null refuses a submission that carries a link (fail closed).</param>
    /// <param name="approvals">The one approval policy (build-simple-approvals); null keeps the strict rule: a second person is required.</param>
    public ConnectionApprovalService(
        IConnectionApprovalStore store, IConnectionStore connections, IRegisteredEngineSource engines, EngineManifestValidator validator, BaseUrlPolicy baseUrlPolicy,
        CatalogCallerGuard guard, ILogger<ConnectionApprovalService> logger, IConnectionWizardAudit? audit = null, ICredentialHostPolicy? hostPolicy = null,
        RelationalDetailsChecker? relationalChecker = null, ICredentialLoginMarkerReader? markers = null, IProjectConnectionLinkStore? links = null,
        IProjectConnectionLinkService? linkService = null, IApprovalPolicy? approvals = null)
    {
        _linkService = linkService;
        _approvals = approvals;
        _links = links;
        _markers = markers;
        _relationalChecker = relationalChecker;
        _store = store;
        _connections = connections;
        _engines = engines;
        _validator = validator;
        _checker = new ConnectionContentChecker(baseUrlPolicy);
        _guard = guard;
        _logger = logger;
        _audit = audit;
        _hostPolicy = hostPolicy;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Require connectors.manage. Read the connection's Draft bundle (tenant filtered; no Draft is a not-found); the definition must be owned (409 DEFINITION_NOT_OWNED).
    /// 2. Validate the content that would be submitted (manifest and revision) so an invalid Draft cannot even be submitted (400). One rule is left to approval: a SQL Server Draft whose
    ///    tables are not chosen yet (DISCOVERY_REQUIRED) may be submitted, because under the binding rule (build-destination-simplification, D1) its login is leased for Test and
    ///    Discover only after submission; approval still refuses it until a table or view is chosen (and choosing one supersedes this submission).
    /// 3. Compute both hashes. When a Pending submission exists that is NOT ready (awaiting Discover, or changed since submitted) and the caller is its submitter or a tenant Admin, write the
    ///    REQUIRED Granted Withdrawn audit record for it (reason REPLACED_ON_RESUBMIT); a ready one, or one of another maker, is never replaced: that is a Denied Submitted record and the 409
    ///    SUBMISSION_ALREADY_PENDING before any Granted record is written (SE-3).
    /// 4. Write the REQUIRED Granted Submitted record, then insert the Pending submission under the connection lock, which re-checks that the locked rows still hash the same (409 SUBMISSION_STALE
    ///    otherwise), supersedes the replaced submission in the SAME transaction (when it is still not ready), and otherwise refuses a Pending one (409 SUBMISSION_ALREADY_PENDING naming who submitted it).
    ///    A failure after the audit records writes best-effort Error records.
    /// </remarks>
    public async Task<SubmissionRecord> SubmitAsync(Guid connectionId, CancellationToken cancellationToken, SubmissionLinkRequest? link = null)
    {
        var (tenantId, userId) = await _guard.RequireAsync(CatalogCallerGuard.ConnectorsManage).ConfigureAwait(false);
        var bundle = await _store.ReadDraftBundleAsync(tenantId, connectionId, cancellationToken).ConfigureAwait(false) ?? throw new AgentCatalogNotFoundException();
        if (!bundle.DefinitionOwned)
        {
            await DeniedAsync(WizardAuditAction.Submitted, "DEFINITION_NOT_OWNED", tenantId, connectionId, cancellationToken).ConfigureAwait(false);
            throw new AgentCatalogConflictException("DEFINITION_NOT_OWNED", "This connection uses a shared definition: submit it through the definition and connection routes, not the wizard.");
        }

        try
        {
            await ValidateBundleAsync(tenantId, bundle, cancellationToken, forApproval: false).ConfigureAwait(false);
        }
        catch (AgentCatalogValidationException)
        {
            await DeniedAsync(WizardAuditAction.Submitted, "CONNECTION_INVALID", tenantId, connectionId, cancellationToken).ConfigureAwait(false);
            throw;
        }

        var hashes = HashesOf(bundle);
        var submissionId = Guid.NewGuid();

        // A Pending submission that is not ready (awaiting Discover, or changed since it was submitted) is replaced when its submitter or a tenant Admin submits again.
        var (replace, refused) = await FindReplaceableAsync(tenantId, userId, connectionId, cancellationToken).ConfigureAwait(false);
        if (refused is not null)
        {
            // SE-3: a Pending submission this caller may not replace is refused BEFORE any Granted record is written: a Denied Submitted record only.
            await DeniedAsync(WizardAuditAction.Submitted, "SUBMISSION_ALREADY_PENDING", tenantId, connectionId, cancellationToken).ConfigureAwait(false);
            throw new AgentCatalogConflictException(
                "SUBMISSION_ALREADY_PENDING", $"{refused} already submitted this connection and it is still pending. Ask {refused}, or a tenant Admin, to submit again or withdraw it.");
        }

        // build-simple-approvals: the optional first project link. It is validated BEFORE any Granted record is written (a refusal is a Denied record only), by the link service with the same
        // rules as a link request (project admin through the one project-access policy, login and data scope), against the facts of this Draft connection.
        NewLinkRequest? newLink = null;
        if (link is not null)
        {
            if (_linkService is null)
            {
                await DeniedAsync(WizardAuditAction.Submitted, "LINK_UNAVAILABLE", tenantId, connectionId, cancellationToken).ConfigureAwait(false);
                throw new AgentCatalogConflictException("LINK_UNAVAILABLE", "A project link cannot be requested with a connection on this host.");
            }

            try
            {
                newLink = await _linkService.PrepareDraftLinkAsync(connectionId, DraftContextOf(bundle), link, cancellationToken).ConfigureAwait(false);
            }
            catch (AgentPlatform.AgentCatalog.Domain.Exceptions.ProjectConnectionLinkException refusal)
            {
                await DeniedAsync(WizardAuditAction.Submitted, refusal.Code, tenantId, connectionId, cancellationToken).ConfigureAwait(false);
                throw;
            }
        }

        if (replace is not null)
        {
            await AuditAsync(
                new WizardAuditEvent(WizardAuditAction.Withdrawn, WizardAuditOutcome.Granted, ReplacedOnResubmit, tenantId, connectionId, replace.Submission!.RevisionId, replace.Submission.DefinitionVersionId, replace.Submission.SubmissionId),
                required: true, cancellationToken).ConfigureAwait(false);
        }

        await AuditAsync(
            new WizardAuditEvent(WizardAuditAction.Submitted, WizardAuditOutcome.Granted, null, tenantId, connectionId, bundle.Revision.RevisionId, bundle.DraftVersion?.DefinitionVersionId, submissionId,
                ManifestSha256: hashes.ManifestSha256, RevisionSha256: hashes.RevisionSha256, LinkRevisionId: newLink?.RevisionId), required: true, cancellationToken).ConfigureAwait(false);
        SubmissionRecord submission;
        try
        {
            submission = await _store.InsertSubmissionAsync(
                tenantId, userId, connectionId, submissionId, locked => HashesOf(locked) == hashes, HashesOf, replace?.Submission!.SubmissionId, locked => !IsReady(locked), cancellationToken, newLink).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is AgentCatalogConflictException or AgentCatalogNotFoundException or AgentCatalogValidationException)
        {
            var code = (ex as AgentCatalogConflictException)?.Code ?? "SUBMIT_FAILED";
            await AuditAsync(
                new WizardAuditEvent(WizardAuditAction.Submitted, WizardAuditOutcome.Error, code, tenantId, connectionId, bundle.Revision.RevisionId,
                    bundle.DraftVersion?.DefinitionVersionId, submissionId), required: false, cancellationToken).ConfigureAwait(false);
            if (replace is not null)
            {
                await AuditAsync(
                    new WizardAuditEvent(WizardAuditAction.Withdrawn, WizardAuditOutcome.Error, code, tenantId, connectionId, replace.Submission!.RevisionId, replace.Submission.DefinitionVersionId, replace.Submission.SubmissionId),
                    required: false, cancellationToken).ConfigureAwait(false);
            }

            throw;
        }

        _logger.LogInformation("Connection wizard: connection {ConnectionId} submitted as {SubmissionId} by {UserId} in tenant {TenantId}.", connectionId, submission.SubmissionId, userId, tenantId);
        return submission;
    }

    /// <summary>Builds the facts the link rules need from a Draft connection's bundle (build-simple-approvals).</summary>
    /// <param name="bundle">The Draft bundle.</param>
    /// <returns>The Draft connection's name, type key, pair, mailbox protocol and the operations of its Draft manifest.</returns>
    /// <remarks>Steps: the manifest in force (Draft, else Published) gives the engine, provider and operations; the Draft revision gives the credential pair; mailbox details give the protocol.</remarks>
    private static DraftLinkContext DraftContextOf(SubmissionBundle bundle)
    {
        var version = bundle.DraftVersion ?? bundle.PublishedVersion;
        var typeKey = version is null ? "rest-api" : ConnectionTypeKeys.For(version.Engine, version.Provider);
        var operations = version is null ? Array.Empty<ConnectionOperation>() : LinkOperationReader.Read(version.ManifestJson);
        return new DraftLinkContext(bundle.Connection.Name, typeKey, bundle.Revision.CredentialTargetType, bundle.Revision.CredentialScopeName, bundle.MailboxDetails?.Protocol, operations);
    }

    /// <summary>The reason code the audit record of a submission replaced by its submitter's (or an Admin's) resubmission carries.</summary>
    private const string ReplacedOnResubmit = "REPLACED_ON_RESUBMIT";

    /// <summary>Finds the connection's Pending submission when THIS caller may replace it now (its submitter or a tenant Admin, and it is not ready for approval); otherwise null.</summary>
    /// <remarks>
    /// Steps:
    /// 1. Read the connection's newest submission; only a Pending one can be replaced.
    /// 2. Refuse (null) when it is ready for approval: a ready submission is only ever withdrawn, never replaced by a resubmission.
    /// 3. Not replaceable by this caller (a ready one, or not the submitter and not a tenant Admin): return the submitter's display name so the caller refuses before writing any Granted audit record (SE-3).
    ///    The store re-checks everything under the connection lock as the backstop.
    /// </remarks>
    private async Task<(SubmissionBundle? Replace, string? RefusedSubmitter)> FindReplaceableAsync(Guid tenantId, Guid userId, Guid connectionId, CancellationToken cancellationToken)
    {
        var latestId = await _store.FindLatestSubmissionIdAsync(tenantId, connectionId, cancellationToken).ConfigureAwait(false);
        var pending = latestId is { } id ? await _store.ReadSubmissionBundleAsync(tenantId, id, cancellationToken).ConfigureAwait(false) : null;
        if (pending?.Submission is null || !string.Equals(pending.Submission.Status, "Pending", StringComparison.Ordinal))
        {
            return (null, null);
        }

        var mayReplace = !IsReady(pending) && (userId == pending.Submission.SubmittedBy || await _guard.IsTenantAdministratorAsync(tenantId, userId).ConfigureAwait(false));
        return mayReplace ? (pending, null) : (null, NameOf(pending, pending.Submission.SubmittedBy));
    }

    /// <summary>True when a Pending submission could be approved now: unchanged since it was submitted and not waiting for Discover (the one definition of "ready", shared with the read model).</summary>
    private static bool IsReady(SubmissionBundle bundle)
    {
        var submission = bundle.Submission!;
        if (!string.Equals(submission.Status, "Pending", StringComparison.Ordinal))
        {
            return false;
        }

        var current = HashesOf(bundle);
        return current.ManifestSha256 == submission.ManifestSha256 && current.RevisionSha256 == submission.RevisionSha256 && !CarriesDiscoveryPlaceholder(bundle);
    }

    /// <summary>
    /// The makers of a submission, for the ONE approval rule (<see cref="ApprovalRule"/>): the person who submitted it and the authors of the content being approved (the Draft revision and, when one is submitted,
    /// the owned Draft definition version: the last person to save each). Contributors who saved earlier are NOT makers any more (build-simple-approvals). Used by approval (<see cref="Check"/>) and by the read model's guidance.
    /// </summary>
    private static IReadOnlyList<Guid> MakersOf(SubmissionBundle bundle)
    {
        var makers = new List<Guid> { bundle.Submission!.SubmittedBy, bundle.Revision.AuthoredBy };
        if (bundle.DraftVersion is { Status: "Draft" } draft)
        {
            makers.Add(draft.AuthoredBy);
        }

        return makers;
    }

    /// <inheritdoc/>
    public async Task<SubmissionView> GetAsync(Guid submissionId, CancellationToken cancellationToken)
    {
        var (tenantId, userId) = await _guard.RequireAsync(CatalogCallerGuard.AgentsView).ConfigureAwait(false);
        var bundle = await _store.ReadSubmissionBundleAsync(tenantId, submissionId, cancellationToken).ConfigureAwait(false) ?? throw new AgentCatalogNotFoundException();
        return await BuildViewAsync(tenantId, userId, bundle, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task<SubmissionView> GetLatestAsync(Guid connectionId, CancellationToken cancellationToken)
    {
        var (tenantId, userId) = await _guard.RequireAsync(CatalogCallerGuard.AgentsView).ConfigureAwait(false);
        var id = await _store.FindLatestSubmissionIdAsync(tenantId, connectionId, cancellationToken).ConfigureAwait(false) ?? throw new AgentCatalogNotFoundException();
        var bundle = await _store.ReadSubmissionBundleAsync(tenantId, id, cancellationToken).ConfigureAwait(false) ?? throw new AgentCatalogNotFoundException();
        return await BuildViewAsync(tenantId, userId, bundle, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Require connectors.publish (a caller without it is a 403 that the gateway audits with every other 403; this service knows no tenant for them); parse If-Match (missing 428, malformed 400); read the bundle (tenant filtered).
    /// 2. Pre-check without the lock, so a refusal is cheap and audited with its code: the submission is Pending, the one approval rule accepts the caller (not the submitter or an author, unless the tenant allows self-approval)
    ///    (403 MAKER_CHECKER), and both echoed hashes equal what the submission recorded (409 SUBMISSION_STALE).
    /// 3. Write the REQUIRED Granted audit record, then run the atomic approval: under the connection, version and revision locks the store compares the row version (stale 409),
    ///    and this service re-checks status, maker-checker, the recomputed hashes against the echo and the validators over the LOCKED content; then the version is published, the
    ///    old Active revision superseded, the new one activated and the submission marked Approved, in one transaction.
    /// 4. A refusal inside the transaction writes a best-effort Error record with the same submission id.
    /// </remarks>
    public async Task ApproveAsync(Guid submissionId, string? expectedRowVersion, ApprovalEcho echo, CancellationToken cancellationToken)
    {
        var (tenantId, userId) = await _guard.RequireAsync(CatalogCallerGuard.ConnectorsPublish).ConfigureAwait(false);
        var expected = RowVersionToken.Parse(expectedRowVersion);
        var bundle = await _store.ReadSubmissionBundleAsync(tenantId, submissionId, cancellationToken).ConfigureAwait(false) ?? throw new AgentCatalogNotFoundException();
        var connectionId = bundle.Connection.ConnectionId;
        var scopeAllowed = bundle.Revision.CredentialScopeName is null
            || await _connections.IsScopeAllowedAsync(tenantId, bundle.Revision.CredentialTargetType!, bundle.Revision.CredentialScopeName, cancellationToken).ConfigureAwait(false);
        var registered = await _engines.GetAsync(cancellationToken).ConfigureAwait(false);
        var requireSecondPerson = await _approvals.RequireSecondPersonOrStrictAsync(tenantId, cancellationToken).ConfigureAwait(false);

        try
        {
            Check(bundle, userId, echo, scopeAllowed, registered, requireSecondPerson);
        }
        catch (Exception ex) when (ex is AgentCatalogConflictException or ConnectorMakerCheckerException or AgentCatalogValidationException)
        {
            await DeniedAsync(WizardAuditAction.Approved, CodeOf(ex), tenantId, connectionId, cancellationToken, submissionId, bundle.Revision.RevisionId, bundle.Submission?.DefinitionVersionId).ConfigureAwait(false);
            throw;
        }

        var submission = bundle.Submission!;
        var changes = DefinitionChanges.Compute(bundle);
        // The one approval rule decided in Check above (a refusal never reaches here); a self-approval is marked on the Granted record. The tied link, when there is one, is named by its revision id.
        var selfApproved = ApprovalRule.Evaluate(userId, MakersOf(bundle), requireSecondPerson) == ApprovalVerdict.SelfApproved;
        var tiedLink = await _store.FindSubmissionLinkAsync(tenantId, submissionId, cancellationToken).ConfigureAwait(false);
        await AuditAsync(
            new WizardAuditEvent(WizardAuditAction.Approved, WizardAuditOutcome.Granted, null, tenantId, connectionId, submission.RevisionId, submission.DefinitionVersionId, submissionId,
                ManifestSha256: submission.ManifestSha256, RevisionSha256: submission.RevisionSha256, QueriesAdded: changes.QueriesAdded.Count, QueriesRemoved: changes.QueriesRemoved.Count,
                ItemsAdded: changes.ItemsAdded, QueryKeysAdded: KeysText(changes.QueriesAdded), QueryKeysRemoved: KeysText(changes.QueriesRemoved),
                SelfApproved: selfApproved ? true : null, LinkRevisionId: tiedLink is { Status: "Pending" } ? tiedLink.RevisionId : null), required: true, cancellationToken).ConfigureAwait(false);
        try
        {
            await _store.ApproveAsync(
                tenantId, userId, submissionId, expected, locked => Check(locked, userId, echo, scopeAllowed, registered, requireSecondPerson), cancellationToken,
                ProjectConnectionLinkService.RecheckForConnectionApproval).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is AgentCatalogConflictException or ConnectorMakerCheckerException or AgentCatalogValidationException or AgentCatalogNotFoundException)
        {
            _logger.LogWarning("Connection wizard: approval of submission {SubmissionId} by {UserId} in tenant {TenantId} refused ({Code}).", submissionId, userId, tenantId, CodeOf(ex));
            await AuditAsync(
                new WizardAuditEvent(WizardAuditAction.Approved, WizardAuditOutcome.Error, CodeOf(ex), tenantId, connectionId, submission.RevisionId, submission.DefinitionVersionId, submissionId),
                required: false, cancellationToken).ConfigureAwait(false);
            throw;
        }

        _logger.LogInformation("Connection wizard: submission {SubmissionId} of connection {ConnectionId} approved by {UserId} in tenant {TenantId}.", submissionId, connectionId, userId, tenantId);
    }

    /// <summary>Joins query keys for the approved audit record: comma separated, whole keys only, at most 1,000 characters (keys are not secrets; a longer list is cut at a key boundary).</summary>
    /// <param name="keys">The keys.</param>
    /// <returns>The text, or null for none.</returns>
    private static string? KeysText(IReadOnlyList<string> keys)
    {
        if (keys.Count == 0)
        {
            return null;
        }

        var text = new System.Text.StringBuilder();
        foreach (var key in keys)
        {
            if (text.Length + key.Length + 1 > 1000)
            {
                break;
            }

            text.Append(text.Length == 0 ? string.Empty : ",").Append(key);
        }

        return text.ToString();
    }

    /// <inheritdoc/>
    public async Task WithdrawAsync(Guid submissionId, CancellationToken cancellationToken)
    {
        var (tenantId, userId) = await _guard.RequireAsync(CatalogCallerGuard.ConnectorsManage).ConfigureAwait(false);
        var bundle = await _store.ReadSubmissionBundleAsync(tenantId, submissionId, cancellationToken).ConfigureAwait(false) ?? throw new AgentCatalogNotFoundException();
        var submission = bundle.Submission!;
        if (userId != submission.SubmittedBy && !await _guard.IsTenantAdministratorAsync(tenantId, userId).ConfigureAwait(false))
        {
            // Owner decision SE-D02 (a): another maker must not withdraw a Draft to make their own the earliest claim on a credential.
            var refusal = new ConnectorMakerCheckerException("Only the person who submitted this connection, or a tenant Admin, can withdraw it.");
            await DeniedAsync(WizardAuditAction.Withdrawn, CodeOf(refusal), tenantId, bundle.Connection.ConnectionId, cancellationToken, submissionId, submission.RevisionId, submission.DefinitionVersionId).ConfigureAwait(false);
            throw refusal;
        }

        await AuditAsync(
            new WizardAuditEvent(WizardAuditAction.Withdrawn, WizardAuditOutcome.Granted, null, tenantId, bundle.Connection.ConnectionId, submission.RevisionId, submission.DefinitionVersionId, submissionId),
            required: true, cancellationToken).ConfigureAwait(false);
        try
        {
            await _store.WithdrawAsync(tenantId, userId, submissionId, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is AgentCatalogConflictException or AgentCatalogNotFoundException)
        {
            await AuditAsync(
                new WizardAuditEvent(WizardAuditAction.Withdrawn, WizardAuditOutcome.Error, CodeOf(ex), tenantId, bundle.Connection.ConnectionId, submission.RevisionId, submission.DefinitionVersionId, submissionId),
                required: false, cancellationToken).ConfigureAwait(false);
            throw;
        }

        _logger.LogInformation("Connection wizard: submission {SubmissionId} withdrawn by {UserId} in tenant {TenantId}.", submissionId, userId, tenantId);
    }

    /// <summary>The checks of an approval, run once before the lock (cheap refusal) and again over the LOCKED rows inside the transaction.</summary>
    /// <remarks>
    /// Steps:
    /// 1. The submission must be Pending (Superseded is SUBMISSION_STALE: it changed since it was submitted; anything else is SUBMISSION_NOT_PENDING).
    /// 2. The one approval rule: the approver is not the submitter or an author of the content, unless the tenant does not require a second person (403 MAKER_CHECKER).
    /// 3. The hashes recomputed from these rows must equal both the recorded ones and the approver's echo (409 SUBMISSION_STALE).
    /// 4. The manifest (when a Draft version is submitted) and the revision content are validated again (400).
    /// 5. SE-B10: the Draft version is checked against every version that was ever published (400 OPERATION_KEY_REUSED); at approval the store reads those versions under the definition row lock.
    /// 6. SE-B11 (owner change): a submission that adds or changes a query is refused (409 WRITABLE_LOGIN_NOT_ALLOWED) when the newest write-rights result says the login can change data or there is none.
    /// </remarks>
    private void Check(SubmissionBundle bundle, Guid approverId, ApprovalEcho echo, bool scopeAllowed, RegisteredEngines registered, bool requireSecondPerson)
    {
        var submission = bundle.Submission ?? throw new AgentCatalogNotFoundException();
        if (!string.Equals(submission.Status, "Pending", StringComparison.Ordinal))
        {
            throw string.Equals(submission.Status, "Superseded", StringComparison.Ordinal)
                ? new AgentCatalogConflictException("SUBMISSION_STALE", "The connection changed after it was submitted: it must be submitted again.")
                : new AgentCatalogConflictException("SUBMISSION_NOT_PENDING", "This submission is no longer waiting for approval.");
        }

        if (_approvals.JudgeOrStrict(requireSecondPerson, approverId, MakersOf(bundle)) == ApprovalVerdict.Refused)
        {
            throw new ConnectorMakerCheckerException("The person who prepared or submitted this connection cannot approve it: a different person with connectors.publish must review and approve it.");
        }

        var current = HashesOf(bundle);
        if (!string.Equals(current.ManifestSha256, submission.ManifestSha256, StringComparison.Ordinal)
            || !string.Equals(current.RevisionSha256, submission.RevisionSha256, StringComparison.Ordinal)
            || !string.Equals(echo.ManifestSha256, current.ManifestSha256, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(echo.RevisionSha256, current.RevisionSha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new AgentCatalogConflictException("SUBMISSION_STALE", "What you approved is not what is stored now: reload the submission and review it again.");
        }

        ValidateBundle(bundle, scopeAllowed, registered);
        if (bundle.DraftVersion is { Status: "Draft" } draft && bundle.EverPublishedManifests is { } published)
        {
            OperationKeyGuard.ThrowIfReused(published, draft.ManifestJson);
        }

        if (WriteRightsRule.Refuses(bundle, DefinitionChanges.Compute(bundle)))
        {
            throw new AgentCatalogConflictException(WriteRightsRule.RefusalCode, WriteRightsRule.RefusalMessage);
        }
    }

    /// <summary>Validates a bundle's manifest and revision content (used at submit and again at approval).</summary>
    /// <param name="bundle">The Draft bundle.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <param name="tenantId">The caller's tenant (the scope check counts the tenant's own registered scopes).</param>
    /// <param name="forApproval">False at submission: the SQL Server "tables not chosen yet" rule is left to approval (see SubmitAsync).</param>
    /// <remarks>Steps: read whether the scope pair is on the platform catalog and which engines are registered; apply <see cref="ValidateBundle"/>.</remarks>
    private async Task ValidateBundleAsync(Guid tenantId, SubmissionBundle bundle, CancellationToken cancellationToken, bool forApproval = true)
    {
        var scopeAllowed = bundle.Revision.CredentialScopeName is null || bundle.Revision.CredentialTargetType is null
            || await _connections.IsScopeAllowedAsync(tenantId, bundle.Revision.CredentialTargetType, bundle.Revision.CredentialScopeName, cancellationToken).ConfigureAwait(false);
        var registered = await _engines.GetAsync(cancellationToken).ConfigureAwait(false);
        ValidateBundle(bundle, scopeAllowed, registered, forApproval);
    }

    /// <summary>Validates a bundle's manifest and revision content with the shared validators.</summary>
    /// <remarks>
    /// Steps:
    /// 1. The manifest in force (the Draft version, else the Published one) must exist (409 DEFINITION_MISSING) and pass the manifest validator (400 MANIFEST_INVALID, masked paths).
    /// 2. The revision content (base URL, parameters, credential scope, cap) is checked against that manifest and the scope list (400 CONNECTION_INVALID).
    /// 3. A SQL Server Draft with no chosen table or view (the discovery placeholder) is DISCOVERY_REQUIRED at approval only (<paramref name="forApproval"/>).
    /// </remarks>
    /// <param name="bundle">The Draft bundle.</param>
    /// <param name="scopeAllowed">True when the scope pair is on the platform catalog.</param>
    /// <param name="registered">The engines the Runner registered.</param>
    /// <param name="forApproval">True at approval (every rule); false at submission (the discovery placeholder is accepted).</param>
    private void ValidateBundle(SubmissionBundle bundle, bool scopeAllowed, RegisteredEngines registered, bool forApproval = true)
    {
        var manifestVersion = bundle.DraftVersion ?? bundle.PublishedVersion ?? throw new AgentCatalogConflictException("DEFINITION_MISSING", "The connection has no definition version.");
        var result = _validator.Validate(manifestVersion.ManifestJson, registered, manifestVersion.Engine, manifestVersion.Provider);
        if (!result.IsValid)
        {
            throw new AgentCatalogValidationException("MANIFEST_INVALID", result.Errors.Take(100).Select(e => new ValidationDetail(e.Code, e.Path, e.Message)).ToList());
        }

        var relational = string.Equals(manifestVersion.Engine, "Relational", StringComparison.Ordinal);
        var problems = _checker.Check(manifestVersion.ManifestJson, ConnectionHashes.ContentOf(bundle.Revision), scopeAllowed, manifestVersion.Engine);
        if (string.Equals(manifestVersion.Engine, MailboxConnectionTypeRegistration.EngineType, StringComparison.Ordinal))
        {
            // build-email-intake: the mailbox details are revision content (stored with the revision, covered by its hash); the provider they name must be registered
            // (graph only when a Runner enables it), and a mailbox cannot be read without its vault login, so the credential scope is required here.
            if (bundle.MailboxDetails is null)
            {
                problems.Add(new ValidationDetail("DETAILS_REQUIRED", "$.mailbox", "The mailbox details are required."));
            }
            else
            {
                problems.AddRange(MailboxDetailsChecker.CheckRecord(bundle.MailboxDetails));
                if (!string.Equals(bundle.MailboxDetails.Protocol, manifestVersion.Provider, StringComparison.Ordinal))
                {
                    problems.Add(new ValidationDetail("PROTOCOL_MISMATCH", "$.mailbox.protocol", "The mailbox protocol must equal the connection's provider; create a new connection to change the protocol."));
                }
            }

            if (bundle.Revision.CredentialScopeName is null)
            {
                problems.Add(new ValidationDetail("CREDENTIAL_REQUIRED", "$.credentialScopeName", "Pick the mailbox login (a credential scope of target type Mailbox) before submitting."));
            }
        }

        if (relational)
        {
            // build-connection-wizard part B: the typed details are part of the revision content: they must exist, pass the engine's target policy, and at least one real operation must be chosen.
            if (bundle.RelationalDetails is null || _relationalChecker is null)
            {
                problems.Add(new ValidationDetail("DETAILS_REQUIRED", "$.relational", "The connection details are required."));
            }
            else
            {
                problems.AddRange(_relationalChecker.CheckRecord(bundle.RelationalDetails));
            }

            if (forApproval && CarriesDiscoveryPlaceholder(bundle))
            {
                problems.Add(new ValidationDetail("DISCOVERY_REQUIRED", "$.operations", "Choose at least one table or view in Discover before this connection can be approved."));
            }
        }

        if (problems.Count > 0)
        {
            throw new AgentCatalogValidationException("CONNECTION_INVALID", problems);
        }
    }

    /// <summary>Both hashes of a bundle: the manifest that will be in force (Draft, else Published) and the canonical revision content.</summary>
    private static SubmissionHashes HashesOf(SubmissionBundle bundle)
    {
        var version = bundle.DraftVersion ?? bundle.PublishedVersion;
        return new SubmissionHashes(version is null ? new string('0', 64) : ConnectionHashes.Manifest(version.ManifestJson), ConnectionHashes.Revision(ConnectionHashes.ContentOf(bundle.Revision), bundle.RelationalDetails, bundle.MailboxDetails));
    }

    /// <summary>Builds the approver's view from a bundle.</summary>
    /// <remarks>
    /// Steps:
    /// 1. Hashes of the CURRENT rows; "changed since submitted" when they differ from the submission's or the submission is Superseded.
    /// 2. The generated definition: the whole manifest when there is no Published version, else per-operation added, removed, changed or unchanged with their methods.
    /// 3. The revision diff against the Active revision (every field when there is none).
    /// 4. The credential line from the destination binding rule, for what an Active revision would do after approval.
    /// 5. AwaitingDiscovery when the manifest in force still carries the discovery placeholder (the same test approval applies, so the flag and DISCOVERY_REQUIRED agree);
    ///    ReadyForApproval only when Pending, unchanged and not awaiting Discover.
    /// 6. The caller's approval guidance (<see cref="GuidanceAsync"/>).
    /// 7. build-project-connections-b: for a relational connection read the extra facts (finished query tests, link counts, tools pinned to removed keys); the SQL text and reads-from names go only to a caller who holds
    ///    connectors.manage or connectors.publish (SE-B14); expose the write-rights fact and whether the owner's read-only rule blocks this submission now (SE-B11).
    /// </remarks>
    private async Task<SubmissionView> BuildViewAsync(Guid tenantId, Guid callerId, SubmissionBundle bundle, CancellationToken cancellationToken)
    {
        var submission = bundle.Submission!;
        var changes = DefinitionChanges.Compute(bundle);
        var relationalDefinition = string.Equals((bundle.DraftVersion ?? bundle.PublishedVersion)?.Engine, RelationalConstants.EngineType, StringComparison.Ordinal);
        var mayReadSql = relationalDefinition
            && (await _guard.HoldsAsync(tenantId, callerId, CatalogCallerGuard.ConnectorsManage).ConfigureAwait(false) || await _guard.HoldsAsync(tenantId, callerId, CatalogCallerGuard.ConnectorsPublish).ConfigureAwait(false));
        var facts = relationalDefinition
            ? await _store.ReadViewFactsAsync(tenantId, bundle.Connection.ConnectionId, changes.ColumnAdditionKeys, changes.RemovedKeys, cancellationToken).ConfigureAwait(false)
            : ApprovalViewFacts.Empty;
        var current = HashesOf(bundle);
        var pending = string.Equals(submission.Status, "Pending", StringComparison.Ordinal);
        var changed = string.Equals(submission.Status, "Superseded", StringComparison.Ordinal)
            || (pending && (current.ManifestSha256 != submission.ManifestSha256 || current.RevisionSha256 != submission.RevisionSha256));
        var awaitingDiscovery = pending && CarriesDiscoveryPlaceholder(bundle);
        var contributors = bundle.Contributors.Append(submission.SubmittedBy).Distinct().ToList();
        var blocked = pending && WriteRightsRule.Refuses(bundle, changes);
        return new SubmissionView(
            submission, changed, DefinitionDiffBuilder.Build(bundle, new DiffContext(mayReadSql, facts)), RevisionDiffBuilder.Build(bundle.Revision, bundle.ActiveRevision, bundle.RelationalDetails, bundle.ActiveRelationalDetails, bundle.MailboxDetails, bundle.ActiveMailboxDetails,
                string.Equals((bundle.DraftVersion ?? bundle.PublishedVersion)?.Engine, BrowserDefinitionRules.EngineType, StringComparison.Ordinal)),
            await LinkNotesAsync(tenantId, bundle, await CredentialLineAsync(tenantId, bundle.Revision, bundle.RelationalDetails, cancellationToken, bundle.MailboxDetails).ConfigureAwait(false), cancellationToken).ConfigureAwait(false), contributors, current.ManifestSha256, current.RevisionSha256, bundle.Revision.RowVersion,
            NameOf(bundle, submission.SubmittedBy), contributors.Select(id => new PersonRef(id, NameOf(bundle, id))).ToList(),
            AwaitingDiscovery: awaitingDiscovery, ReadyForApproval: pending && !changed && !awaitingDiscovery,
            Approval: await GuidanceAsync(tenantId, callerId, bundle, pending, changed, awaitingDiscovery, cancellationToken).ConfigureAwait(false),
            WriteRights: bundle.WriteRights is { } rights ? new SubmissionWriteRights(rights.Checked, rights.LoginCanWrite, rights.CheckedAt) : null,
            QueryApprovalBlocked: blocked, QueryApprovalBlockedCode: blocked ? WriteRightsRule.RefusalCode : null, QueryApprovalBlockedMessage: blocked ? WriteRightsRule.RefusalMessage : null,
            QueriesAdded: changes.QueriesAdded, QueriesRemoved: changes.QueriesRemoved, ItemsAdded: changes.ItemsAdded,
            Link: await _store.FindSubmissionLinkAsync(tenantId, submission.SubmissionId, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>Explains to the CALLER whether they can approve this submission, and if not why, and who in the tenant could (names only).</summary>
    /// <remarks>
    /// Steps:
    /// 1. Eligible approvers (names listed only when the caller holds connectors.publish or connectors.manage, SE-4): the tenant's connectors.publish holders (through personas) judged by the ONE approval rule approval uses (<see cref="MakersOf"/> and <see cref="ApprovalRule"/>): all but the makers while the tenant requires a second person, everyone while it does not.
    /// 2. The first matching reason wins: not Pending (NOT_PENDING); caller lacks connectors.publish (NO_PUBLISH_PERMISSION); caller is a maker and a second person is required (MAKER);
    ///    awaiting Discover (AWAITING_DISCOVERY, naming the submitter); changed since submitted (CHANGED_SINCE_SUBMITTED); a maker allowed to approve their own item (CAN_APPROVE_OWN); otherwise CAN_APPROVE.
    /// 3. When the caller cannot approve because THEY are the wrong person (no permission, or a maker) and nobody else is eligible either, the code is NO_ELIGIBLE_APPROVER with the
    ///    "give someone the Approver or Admin persona" sentence. The real approval still enforces everything (this is explanation, never authorization).
    /// </remarks>
    private async Task<ApprovalGuidance> GuidanceAsync(
        Guid tenantId, Guid callerId, SubmissionBundle bundle, bool pending, bool changed, bool awaitingDiscovery, CancellationToken cancellationToken)
    {
        var requireSecondPerson = await _approvals.RequireSecondPersonOrStrictAsync(tenantId, cancellationToken).ConfigureAwait(false);
        var makers = MakersOf(bundle);
        var holders = await _store.ListUsersWithPermissionAsync(tenantId, CatalogCallerGuard.ConnectorsPublish, cancellationToken).ConfigureAwait(false);
        // The one approval rule decides who is eligible: with "Require a second person" on, everyone with the right but the makers; with it off, everyone with the right.
        var eligible = holders.Where(h => ApprovalRule.Evaluate(h.UserId, makers, requireSecondPerson) != ApprovalVerdict.Refused)
            .Select(h => h.DisplayName).Distinct(StringComparer.Ordinal).OrderBy(n => n, StringComparer.Ordinal).Take(50).ToList();
        var none = eligible.Count == 0;
        var holdsPublish = await _guard.HoldsAsync(tenantId, callerId, CatalogCallerGuard.ConnectorsPublish).ConfigureAwait(false);
        // SE-4: names go only to callers who work with connections (publish or manage); an agents.view-only caller gets an empty list (NoEligibleApprover and the reason still tell the truth).
        var mayListNames = holdsPublish || await _guard.HoldsAsync(tenantId, callerId, CatalogCallerGuard.ConnectorsManage).ConfigureAwait(false);
        var verdict = ApprovalRule.Evaluate(callerId, makers, requireSecondPerson);
        var maker = verdict == ApprovalVerdict.Refused;
        const string NoOneElse = "No one else in this tenant can approve connections: give someone the Approver or Admin persona.";

        var (code, reason) = (pending, holdsPublish, maker, awaitingDiscovery, changed) switch
        {
            (false, _, _, _, _) => ("NOT_PENDING", "This submission is no longer waiting for approval."),
            (_, false, _, _, _) => ("NO_PUBLISH_PERMISSION", "You do not have permission to approve connections. Someone with the Approver or Admin persona must approve it."),
            (_, _, true, _, _) => ("MAKER", "You prepared or submitted this connection, so someone else must approve it."),
            (_, _, _, true, _) => ("AWAITING_DISCOVERY", $"Waiting for {NameOf(bundle, bundle.Submission!.SubmittedBy)} to choose tables in Discover."),
            (_, _, _, _, true) => ("CHANGED_SINCE_SUBMITTED", "This connection changed after it was submitted: it must be submitted again before it can be approved."),
            _ when verdict == ApprovalVerdict.SelfApproved => ("CAN_APPROVE_OWN", "You can approve this connection yourself because your tenant does not require a second person."),
            _ => ("CAN_APPROVE", "You can review and approve this connection."),
        };
        if (none && code is "MAKER" or "NO_PUBLISH_PERMISSION")
        {
            (code, reason) = ("NO_ELIGIBLE_APPROVER", NoOneElse);
        }

        return new ApprovalGuidance(code is "CAN_APPROVE" or "CAN_APPROVE_OWN", code, reason, mayListNames ? eligible : new List<string>(), none, code == "CAN_APPROVE_OWN");
    }

    /// <summary>
    /// True when the bundle is a relational connection whose manifest in force (Draft, else Published) still carries the discovery placeholder: no table or view chosen yet.
    /// The one test both the read model's AwaitingDiscovery flag and approval's DISCOVERY_REQUIRED rule use.
    /// </summary>
    private static bool CarriesDiscoveryPlaceholder(SubmissionBundle bundle)
    {
        var version = bundle.DraftVersion ?? bundle.PublishedVersion;
        return version is not null
            && string.Equals(version.Engine, "Relational", StringComparison.Ordinal)
            && version.ManifestJson.Contains("\"" + SqlServerConnectionTypeRegistration.PendingDiscoveryKey + "\"", StringComparison.Ordinal);
    }

    /// <summary>The display name of a person in a bundle, or "Unknown user" when the person is not a member of the tenant.</summary>
    private static string NameOf(SubmissionBundle bundle, Guid userId) =>
        bundle.PersonNames is not null && bundle.PersonNames.TryGetValue(userId, out var name) ? name : "Unknown user";

    /// <summary>The credential line: which destination the credential would go to once the revision is Active, and whether another approved connection already binds the same credential elsewhere.</summary>
    /// <remarks>
    /// Steps: no credential pair is "noCredential"; (SE-L01) the pair's "login replaced" marker, when there is one, is attached to the line; the destination is the relational server, the IMAP server (mailbox; Graph is graph.microsoft.com), or the base URL's host; the binding rule decides for the
    /// Draft (a submitted Draft is "listed" = bound to this destination only; ScopeBoundElsewhere is "notListed" with its own sentence: the credential is already approved for a different destination).
    /// </remarks>
    private async Task<CredentialLine> CredentialLineAsync(Guid tenantId, ConnectionRevisionRecord revision, RelationalDetailsRecord? relational, CancellationToken cancellationToken, MailboxDetailsRecord? mailbox = null)
    {
        var line = await DecideCredentialLineAsync(tenantId, revision, relational, cancellationToken, mailbox).ConfigureAwait(false);
        if (_markers is not null && revision.CredentialTargetType is { } target && revision.CredentialScopeName is { } scope
            && await _markers.FindAsync(tenantId, target, scope, cancellationToken).ConfigureAwait(false) is { } marker)
        {
            return line with { LoginReplacedAt = marker.ReplacedAt, LoginReplacedByName = marker.ReplacedByName };
        }

        return line;
    }

    /// <summary>Adds the project link notes to the credential line (build-project-connections SE-P16 and SE-P07).</summary>
    /// <param name="tenantId">The caller's tenant.</param>
    /// <param name="bundle">The submission bundle.</param>
    /// <param name="line">The credential line so far.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The line with LoginOrigin and the affected-links count and sentence.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Without the link store the line is unchanged.
    /// 2. SE-P16: when the submitted pair is a registry row added for a project, say "Project login of &lt;project&gt;".
    /// 3. SE-P07: when the Active revision has a pair and the submitted revision changes it, count the connection's live links that froze the Active pair; they stop until re-linked, and the approver is told how many.
    /// </remarks>
    private async Task<CredentialLine> LinkNotesAsync(Guid tenantId, SubmissionBundle bundle, CredentialLine line, CancellationToken cancellationToken)
    {
        if (_links is null)
        {
            return line;
        }

        string? origin = null;
        if (bundle.Revision.CredentialTargetType is { } type && bundle.Revision.CredentialScopeName is { } scope)
        {
            var registration = await _links.FindScopeRegistrationAsync(tenantId, type, scope, cancellationToken).ConfigureAwait(false);
            if (registration is { Registered: true, ProjectId: { } projectId })
            {
                origin = "Project login of " + (await _links.FindProjectNameAsync(tenantId, projectId, cancellationToken).ConfigureAwait(false) ?? "a project");
            }
        }

        var affected = 0;
        string? text = null;
        var active = bundle.ActiveRevision;
        if (active is { CredentialTargetType: { } activeType, CredentialScopeName: { } activeScope }
            && !(string.Equals(activeType, bundle.Revision.CredentialTargetType, StringComparison.OrdinalIgnoreCase) && string.Equals(activeScope, bundle.Revision.CredentialScopeName, StringComparison.OrdinalIgnoreCase)))
        {
            affected = await _links.CountLinksUsingPairAsync(tenantId, bundle.Connection.ConnectionId, activeType, activeScope, cancellationToken).ConfigureAwait(false);
            text = affected switch
            {
                0 => null,
                1 => "1 project link uses the current login and will stop until re-linked.",
                _ => affected + " project links use the current login and will stop until re-linked.",
            };
        }

        return line with { LoginOrigin = origin, ProjectLinksAffected = affected, ProjectLinksText = text };
    }

    /// <summary>The destination part of the credential line (see <see cref="CredentialLineAsync"/>, which adds the SE-L01 "login replaced" marker).</summary>
    private async Task<CredentialLine> DecideCredentialLineAsync(Guid tenantId, ConnectionRevisionRecord revision, RelationalDetailsRecord? relational, CancellationToken cancellationToken, MailboxDetailsRecord? mailbox)
    {
        if (revision.CredentialScopeName is null || revision.CredentialTargetType is null)
        {
            return new CredentialLine(null, null, "noCredential", "No credential is attached: calls are sent without one.");
        }

        var host = relational is not null
            ? CredentialHostNormalizer.FromServer(relational.Server, relational.Port).Value
            : mailbox is not null
            ? (mailbox.Server is null ? CredentialHostNormalizer.FromServer("graph.microsoft.com", 443).Value : CredentialHostNormalizer.FromServer(mailbox.Server, mailbox.Port).Value)
            : Uri.TryCreate(revision.BaseUrl, UriKind.Absolute, out var uri) ? CredentialHostNormalizer.FromUrl(uri).Value : null;
        if (host is null)
        {
            return new CredentialLine(revision.CredentialScopeName, null, "notListed", $"Credential {revision.CredentialScopeName} cannot be matched to a valid destination.");
        }

        var decision = _hostPolicy is null
            ? null
            : await _hostPolicy.EvaluateAsync(
                new CredentialHostQuery(tenantId, revision.CredentialTargetType, revision.CredentialScopeName, host, CredentialRevisionState.Draft, CredentialHostPurpose.RunCall, revision.RevisionId), cancellationToken).ConfigureAwait(false);
        var (status, phrase) = decision switch
        {
            null => ("notListed", "the destination could not be checked"),
            { MayDeliver: true } => ("listed", "this connection's destination only, once you approve it"),
            { Refusal: CredentialHostRefusal.ScopeBoundElsewhere } => ("notListed", "another approved connection already sends this credential to a different destination; approving this one sends it to each connection's own destination only"),
            _ => ("notListed", "the destination could not be bound to this connection"),
        };
        // Information only: the shared rule's ApprovedDestination answer (the scope is already approved for exactly this destination). Approval stays required.
        var serverApproved = false;
        if (_hostPolicy is not null && mailbox is null)
        {
            var probe = await _hostPolicy.EvaluateAsync(
                new CredentialHostQuery(tenantId, revision.CredentialTargetType, revision.CredentialScopeName, host, CredentialRevisionState.Draft, CredentialHostPurpose.ConnectionTest, revision.RevisionId), cancellationToken).ConfigureAwait(false);
            serverApproved = probe.MayDeliver && probe.ViaApprovedDestination;
        }

        return new CredentialLine(revision.CredentialScopeName, host.Display, status, $"Credential {revision.CredentialScopeName} will be sent to {host.Display}: {phrase}.", serverApproved);
    }

    /// <summary>Writes one wizard audit record through the audit seam.</summary>
    /// <remarks>
    /// Steps:
    /// 1. With no audit seam composed a REQUIRED record is refused (InvalidOperationException) and a best-effort one is skipped.
    /// 2. Otherwise the record is written; a REQUIRED failure propagates so the caller applies nothing, a best-effort failure is logged by exception type only and swallowed.
    /// </remarks>
    private async Task AuditAsync(WizardAuditEvent auditEvent, bool required, CancellationToken cancellationToken)
    {
        if (_audit is null)
        {
            if (required)
            {
                throw new InvalidOperationException("No audit writer is composed for connection approvals.");
            }

            return;
        }

        try
        {
            await _audit.RecordAsync(auditEvent, required, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (!required && ex is not OperationCanceledException)
        {
            _logger.LogError("Connection wizard: an audit record could not be written ({FailureType}); the decision stands.", ex.GetType().Name);
        }
    }

    /// <summary>Writes a best-effort Denied record for a refusal that has a known tenant (nothing is written for an unknown caller).</summary>
    private Task DeniedAsync(
        WizardAuditAction action, string code, Guid? tenantId, Guid? connectionId, CancellationToken cancellationToken, Guid? submissionId = null, Guid? revisionId = null, Guid? definitionVersionId = null) =>
        tenantId is null
            ? Task.CompletedTask
            : AuditAsync(new WizardAuditEvent(action, WizardAuditOutcome.Denied, code, tenantId.Value, connectionId, revisionId, definitionVersionId, submissionId), required: false, cancellationToken);

    /// <summary>The stable code of a refusal exception.</summary>
    private static string CodeOf(Exception ex) => ex switch
    {
        ConnectorMakerCheckerException => "MAKER_CHECKER",
        AgentCatalogConflictException { Code: { } code } => code,
        AgentCatalogConflictException => "CONFLICT",
        AgentCatalogValidationException { Code: { } code } => code,
        AgentCatalogNotFoundException => "NOT_FOUND",
        _ => "REFUSED",
    };
}

/// <summary>What the definition diff may show and the extra facts it is computed with (build-project-connections-b D7).</summary>
/// <param name="MayReadSql">True for a caller who holds connectors.manage or connectors.publish: only then do the rows carry the SQL text and the reads-from names (SE-B14).</param>
/// <param name="Facts">The finished query tests, link counts and pinned tools the store read.</param>
public sealed record DiffContext(bool MayReadSql, ApprovalViewFacts Facts)
{
    /// <summary>No SQL, no facts (the plain HTTP view).</summary>
    public static DiffContext Plain { get; } = new(false, ApprovalViewFacts.Empty);
}

/// <summary>Builds the generated-definition part of a submission view.</summary>
public static class DefinitionDiffBuilder
{
    private static readonly AllowListStatementValidator Statements = new();

    /// <summary>Compares the manifest that will be in force with the newest Published one, without SQL text or extra facts.</summary>
    /// <param name="bundle">The rows.</param>
    /// <returns>The diff.</returns>
    public static DefinitionDiff Build(SubmissionBundle bundle) => Build(bundle, DiffContext.Plain);

    /// <summary>Compares the manifest that will be in force with the newest Published one.</summary>
    /// <param name="bundle">The rows.</param>
    /// <param name="context">What the caller may see and the extra facts.</param>
    /// <returns>The diff (kind new, changed, unchanged or none).</returns>
    /// <remarks>
    /// Steps:
    /// 1. The "after" manifest is the Draft version's when there is one, else the Published one; with neither, kind none.
    /// 2. With no Published version every operation of the Draft is "added" (kind new); with one, compare operation by operation (kind changed when anything differs, unchanged otherwise) and list removed operations.
    /// 3. A Relational operation present in both manifests is "changed" when its content fingerprint (SE-B10) or its declared column set differs; the method and path stand-ins decide only for operations that are not Relational.
    /// 4. Every Relational row carries its kind, inputs, columns and (for callers who may read SQL) the SQL and reads-from; a query shows when this exact text and these declarations last ran OK as a test; a table that gains
    ///    columns shows them with the number of links that picked it; a removed key shows the published tools pinned to it.
    /// </remarks>
    public static DefinitionDiff Build(SubmissionBundle bundle, DiffContext context)
    {
        var after = bundle.DraftVersion ?? bundle.PublishedVersion;
        if (after is null)
        {
            return new DefinitionDiff("none", null, null, Array.Empty<OperationDiff>(), "{}");
        }

        var afterOps = Operations(after.ManifestJson);
        var afterAuth = AuthType(after.ManifestJson);
        var afterSpecs = (OperationKeyGuard.ParseOperations(after.ManifestJson) ?? Array.Empty<RelationalOperationSpec>()).GroupBy(o => o.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var afterKinds = ObjectKinds(after.ManifestJson);
        var additions = bundle.DraftVersion is not null && bundle.PublishedVersion is not null && bundle.EverPublishedManifests is { } published
            ? OperationKeyGuard.Check(published, bundle.DraftVersion.ManifestJson)?.ColumnAdditions.ToDictionary(a => a.Key, StringComparer.Ordinal)
            : null;

        OperationDiff Row(string key, string method, string path, string change)
        {
            if (!afterSpecs.TryGetValue(key, out var spec))
            {
                return new OperationDiff(key, method, path, change);
            }

            ColumnsAddedDiff? columnsAdded = null;
            if (additions is not null && additions.TryGetValue(key, out var added))
            {
                columnsAdded = new ColumnsAddedDiff(added.Columns, context.Facts.LinkCounts.TryGetValue(key, out var links) ? links : 0);
            }

            return RelationalRow(spec, afterKinds.GetValueOrDefault(key), change, method, path, context, columnsAdded, null);
        }

        if (bundle.DraftVersion is null)
        {
            return new DefinitionDiff("none", afterAuth, afterAuth, afterOps.Select(o => Row(o.Key, o.Method, o.Path, "unchanged")).ToList(), after.ManifestJson);
        }

        if (bundle.PublishedVersion is null)
        {
            return new DefinitionDiff("new", null, afterAuth, afterOps.Select(o => Row(o.Key, o.Method, o.Path, "added")).ToList(), after.ManifestJson);
        }

        var before = Operations(bundle.PublishedVersion.ManifestJson).ToDictionary(o => o.Key, StringComparer.Ordinal);
        var beforeSpecs = (OperationKeyGuard.ParseOperations(bundle.PublishedVersion.ManifestJson) ?? Array.Empty<RelationalOperationSpec>()).GroupBy(o => o.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var beforeKinds = ObjectKinds(bundle.PublishedVersion.ManifestJson);
        var rows = new List<OperationDiff>();
        foreach (var op in afterOps)
        {
            if (!before.TryGetValue(op.Key, out var old))
            {
                rows.Add(Row(op.Key, op.Method, op.Path, "added"));
            }
            else if (afterSpecs.TryGetValue(op.Key, out var now) && beforeSpecs.TryGetValue(op.Key, out var was))
            {
                rows.Add(Row(op.Key, op.Method, op.Path, RelationalChanged(was, now) ? "changed" : "unchanged"));
            }
            else
            {
                rows.Add(Row(op.Key, op.Method, op.Path, old.Method == op.Method && old.Path == op.Path ? "unchanged" : "changed"));
            }
        }

        foreach (var removed in before.Values.Where(o => afterOps.All(a => a.Key != o.Key)))
        {
            if (beforeSpecs.TryGetValue(removed.Key, out var spec))
            {
                var pinned = context.Facts.PinnedTools.TryGetValue(removed.Key, out var tools) ? tools : null;
                rows.Add(RelationalRow(spec, beforeKinds.GetValueOrDefault(removed.Key), "removed", removed.Method, removed.Path, context, null, pinned));
            }
            else
            {
                rows.Add(new OperationDiff(removed.Key, removed.Method, removed.Path, "removed"));
            }
        }

        var beforeAuth = AuthType(bundle.PublishedVersion.ManifestJson);
        var kind = rows.All(r => r.Change == "unchanged") && beforeAuth == afterAuth ? "unchanged" : "changed";
        return new DefinitionDiff(kind, beforeAuth, afterAuth, rows, after.ManifestJson);
    }

    /// <summary>SE-B10: true when a Relational operation's content differs: its fingerprint, or (for a table) its declared column names, types and sensitive flags.</summary>
    /// <param name="before">The published operation.</param>
    /// <param name="after">The Draft's operation.</param>
    /// <returns>Whether it changed.</returns>
    private static bool RelationalChanged(RelationalOperationSpec before, RelationalOperationSpec after)
    {
        if (!string.Equals(OperationFingerprint.Compute(before), OperationFingerprint.Compute(after), StringComparison.Ordinal))
        {
            return true;
        }

        static string Columns(RelationalOperationSpec o) => string.Join("|", o.Columns.OrderBy(c => c.Name, StringComparer.Ordinal).Select(c => c.Name + ":" + c.SqlType + ":" + c.Sensitive));
        return !string.Equals(Columns(before), Columns(after), StringComparison.Ordinal);
    }

    /// <summary>Builds one Relational row of the diff.</summary>
    /// <param name="spec">The parsed operation.</param>
    /// <param name="objectKind">The objectKind text of a readTable, or null.</param>
    /// <param name="change">added, removed, changed or unchanged.</param>
    /// <param name="method">The method stand-in.</param>
    /// <param name="path">The path stand-in.</param>
    /// <param name="context">What the caller may see and the facts.</param>
    /// <param name="columnsAdded">The columns a table gains, or null.</param>
    /// <param name="pinned">Tools pinned to a removed key, or null.</param>
    /// <returns>The row.</returns>
    /// <remarks>Steps: kind, object and label; inputs and columns; the SQL and reads-from only when the caller may read SQL (SE-B14); for a query the newest matching finished test (text hash and declarations hash, SE-B17).</remarks>
    private static OperationDiff RelationalRow(
        RelationalOperationSpec spec, string? objectKind, string change, string method, string path, DiffContext context, ColumnsAddedDiff? columnsAdded, IReadOnlyList<PinnedToolRef>? pinned)
    {
        var isQuery = spec.Kind == RelationalConstants.ApprovedQueryKind;
        var isTable = spec.Kind == RelationalConstants.ReadTableKind;
        var schemaObject = isTable ? spec.Schema + "." + spec.Object : null;
        IReadOnlyList<string>? reads = null;
        if (context.MayReadSql)
        {
            reads = isQuery && spec.Sql is { } sql
                ? Statements.Validate(sql, spec.Parameters.Select(p => new RelationalParameterDeclaration(p.Name, p.Type, p.Sensitive)).ToList(), Array.Empty<RelationalColumnDeclaration>()).ReadsFrom
                : schemaObject is { } so ? new[] { so } : Array.Empty<string>();
        }

        DateTime? testedAt = null;
        if (isQuery && spec.Sql is { } text)
        {
            var textHash = QueryDeclarations.Sha256Hex(text);
            var declarations = QueryDeclarations.Hash(spec);
            testedAt = context.Facts.QueryTests
                .Where(t => string.Equals(t.QueryTextSha256, textHash, StringComparison.Ordinal) && string.Equals(t.DeclarationsSha256, declarations, StringComparison.Ordinal))
                .Select(t => (DateTime?)t.CompletedAt).OrderByDescending(t => t).FirstOrDefault();
        }

        var label = isQuery ? "Query" : isTable ? objectKind switch
        {
            "table" => "Table",
            "view" => "View",
            "indexedView" => "Indexed view",
            "materializedView" => "Materialized view",
            _ => "Table or view",
        } : "Operation";
        return new OperationDiff(
            spec.Key, method, path, change, spec.Kind, isTable ? objectKind : null, schemaObject, context.MayReadSql && isQuery ? spec.Sql : null,
            isQuery ? spec.Parameters.Select(p => new DataItemInput(p.Name, p.Type, p.Required, p.Sensitive)).ToList() : null,
            spec.Columns.Select(c => new DataItemColumn(c.Name, c.SqlType, c.Sensitive)).ToList(), reads, testedAt, columnsAdded, pinned, spec.DisplayName, spec.Description, label);
    }

    /// <summary>Reads the objectKind text of each operation (key to objectKind) for the table labels; an unreadable manifest yields none.</summary>
    /// <param name="manifestJson">The manifest.</param>
    /// <returns>The map.</returns>
    private static Dictionary<string, string> ObjectKinds(string manifestJson)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            using var document = JsonDocument.Parse(manifestJson);
            if (document.RootElement.TryGetProperty("operations", out var operations) && operations.ValueKind == JsonValueKind.Array)
            {
                foreach (var operation in operations.EnumerateArray())
                {
                    if (operation.ValueKind == JsonValueKind.Object && operation.TryGetProperty("key", out var key) && key.ValueKind == JsonValueKind.String
                        && operation.TryGetProperty("objectKind", out var kind) && kind.ValueKind == JsonValueKind.String && key.GetString() is { } k && kind.GetString() is { } value)
                    {
                        map[k] = value;
                    }
                }
            }
        }
        catch (JsonException)
        {
            // An unreadable manifest shows no labels; the validators refuse it at approval.
        }

        return map;
    }

    /// <summary>Reads the operations (key, method and path) of a manifest for the diff.</summary>
    /// <remarks>
    /// Steps:
    /// 1. Parse the manifest; take each entry of "operations" with its key and the method and path of its "http" block (empty text when absent).
    /// 2. An unreadable manifest yields no operations; the validators refuse it at approval.
    /// </remarks>
    private static List<(string Key, string Method, string Path)> Operations(string manifestJson)
    {
        var list = new List<(string, string, string)>();
        try
        {
            using var document = JsonDocument.Parse(manifestJson);
            if (document.RootElement.TryGetProperty("operations", out var operations) && operations.ValueKind == JsonValueKind.Array)
            {
                foreach (var operation in operations.EnumerateArray())
                {
                    var key = operation.TryGetProperty("key", out var k) ? k.GetString() ?? string.Empty : string.Empty;
                    var http = operation.TryGetProperty("http", out var h) && h.ValueKind == JsonValueKind.Object ? h : default;
                    var method = http.ValueKind == JsonValueKind.Object && http.TryGetProperty("method", out var m) ? m.GetString() ?? string.Empty : string.Empty;
                    var path = http.ValueKind == JsonValueKind.Object && http.TryGetProperty("path", out var p) ? p.GetString() ?? string.Empty : string.Empty;
                    if (http.ValueKind != JsonValueKind.Object)
                    {
                        // A relational operation has no http block: its kind stands for the method and its declared object (or a short hash of its SQL text) for the path, so a changed template shows as "changed".
                        method = operation.TryGetProperty("kind", out var kind) ? kind.GetString() ?? string.Empty : string.Empty;
                        path = operation.TryGetProperty("object", out var obj) && obj.ValueKind == JsonValueKind.Object
                            ? (obj.TryGetProperty("schema", out var s) ? s.GetString() : null) + "." + (obj.TryGetProperty("name", out var n) ? n.GetString() : null)
                            : operation.TryGetProperty("sql", out var sql) && sql.ValueKind == JsonValueKind.String
                                ? "sql:" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(sql.GetString()!)))[..12].ToLowerInvariant()
                                : string.Empty;
                    }

                    list.Add((key, method, path));
                }
            }
        }
        catch (JsonException)
        {
            // An unreadable manifest shows no operations; the validators refuse it at approval.
        }

        return list;
    }

    /// <summary>Reads the manifest's auth type ("none" when it declares none, null when the manifest is unreadable).</summary>
    private static string? AuthType(string manifestJson)
    {
        try
        {
            using var document = JsonDocument.Parse(manifestJson);
            return document.RootElement.TryGetProperty("auth", out var auth) && auth.TryGetProperty("type", out var type) ? type.GetString() : "none";
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>Builds the revision-difference part of a submission view.</summary>
public static class RevisionDiffBuilder
{
    /// <summary>Lists the fields that differ between the submitted revision and the Active one (every field when there is no Active revision).</summary>
    /// <param name="revision">The submitted Draft revision.</param>
    /// <param name="active">The Active revision, or null.</param>
    /// <returns>The changes (baseUrl as host and port plus path, credentialScope, parameters, maxRecordsPerCall).</returns>
    /// <param name="relational">The submitted revision's relational details, or null.</param>
    /// <param name="activeRelational">The Active revision's relational details, or null.</param>
    /// <param name="mailbox">The submitted revision's mailbox details, or null.</param>
    /// <param name="activeMailbox">The Active revision's mailbox details, or null.</param>
    /// <param name="browser">True for a Browser connection: the parameters are shown as plain words (browser lifetime and evidence flags) instead of raw text.</param>
    public static IReadOnlyList<RevisionChange> Build(
        ConnectionRevisionRecord revision, ConnectionRevisionRecord? active, RelationalDetailsRecord? relational = null, RelationalDetailsRecord? activeRelational = null,
        MailboxDetailsRecord? mailbox = null, MailboxDetailsRecord? activeMailbox = null, bool browser = false)
    {
        var changes = new List<RevisionChange>();
        void Add(string field, string? before, string? after)
        {
            if (active is null || !string.Equals(before, after, StringComparison.Ordinal))
            {
                changes.Add(new RevisionChange(field, before, after));
            }
        }

        Add("baseUrl", active?.BaseUrl, revision.BaseUrl);
        Add("credentialScope", active?.CredentialScopeName, revision.CredentialScopeName);
        if (browser)
        {
            // build-browser-connection-wizard: the approver reads the browser settings in plain words (the raw parameters text is not shown); the start URL is the baseUrl line above.
            Add("browserPer", active is null ? null : BrowserWords.SessionMode(active.ParametersJson), BrowserWords.SessionMode(revision.ParametersJson));
            Add("screenshotOnFailure", active is null ? null : BrowserWords.Flag(active.ParametersJson, "screenshotOnFailure", true), BrowserWords.Flag(revision.ParametersJson, "screenshotOnFailure", true));
            Add("screenshotPerStep", active is null ? null : BrowserWords.Flag(active.ParametersJson, "screenshotPerStep", false), BrowserWords.Flag(revision.ParametersJson, "screenshotPerStep", false));
            Add("trace", active is null ? null : BrowserWords.Flag(active.ParametersJson, "trace", false), BrowserWords.Flag(revision.ParametersJson, "trace", false));
            Add("acceptDownloads", active is null ? null : BrowserWords.Flag(active.ParametersJson, "acceptDownloads", false), BrowserWords.Flag(revision.ParametersJson, "acceptDownloads", false));
        }
        else
        {
            Add("parameters", active?.ParametersJson, revision.ParametersJson);
        }

        Add("maxRecordsPerCall", active?.MaxRecordsPerCall.ToString(), revision.MaxRecordsPerCall.ToString());
        if (relational is not null)
        {
            // The approver sees every relational detail that changes, including the cost guard (a change to Off or Custom is revision content).
            Add("server", activeRelational?.Server, relational.Server);
            Add("port", activeRelational?.Port.ToString(), relational.Port.ToString());
            Add("database", activeRelational?.Database, relational.Database);
            Add("encryptMode", activeRelational?.EncryptMode, relational.EncryptMode);
            Add("trustServerCertificate", activeRelational?.TrustServerCertificate.ToString(), relational.TrustServerCertificate.ToString());
            Add("readIntent", activeRelational?.ReadIntent.ToString(), relational.ReadIntent.ToString());
            Add("costGuardMode", activeRelational?.CostGuardMode, relational.CostGuardMode);
            Add("costGuardLimit", activeRelational?.CostGuardLimit?.ToString(), relational.CostGuardLimit?.ToString());
        }

        if (mailbox is not null)
        {
            // build-email-intake: every mailbox detail that changes (the server the vault login goes to is revision content).
            Add("protocol", activeMailbox?.Protocol, mailbox.Protocol);
            Add("server", activeMailbox?.Server, mailbox.Server);
            Add("port", activeMailbox?.Port.ToString(System.Globalization.CultureInfo.InvariantCulture), mailbox.Port.ToString(System.Globalization.CultureInfo.InvariantCulture));
            Add("security", activeMailbox?.Security, mailbox.Security);
            Add("mailboxAddress", activeMailbox?.MailboxAddress, mailbox.MailboxAddress);
            if (mailbox.Send is not null || activeMailbox?.Send is not null)
            {
                // build-send-email-step: the approver sees whether sending is switched on and every SMTP detail that changes (the SMTP host and port are the destination the send login is issued for).
                Add("canSendEmail", activeMailbox?.Send is null ? "no" : "yes", mailbox.Send is null ? "no" : "yes");
                Add("smtpServer", activeMailbox?.Send?.SmtpServer, mailbox.Send?.SmtpServer);
                Add("smtpPort", activeMailbox?.Send?.SmtpPort.ToString(System.Globalization.CultureInfo.InvariantCulture), mailbox.Send?.SmtpPort.ToString(System.Globalization.CultureInfo.InvariantCulture));
                Add("smtpSecurity", activeMailbox?.Send?.SmtpSecurity, mailbox.Send?.SmtpSecurity);
                Add("sendAs", activeMailbox?.Send?.SendAs, mailbox.Send?.SendAs);
            }
        }

        return changes;
    }
}

/// <summary>Plain-word renderings of a Browser revision's parameters for the approver's revision diff.</summary>
internal static class BrowserWords
{
    /// <summary>"One per run" or "One per step" from the parameters' sessionMode (perRun by default).</summary>
    /// <param name="parametersJson">The parameters text.</param>
    /// <returns>The words.</returns>
    /// <remarks>Steps: parse (unreadable text is the default); perNode or node is one per step, everything else one per run.</remarks>
    public static string SessionMode(string? parametersJson)
    {
        try
        {
            using var document = JsonDocument.Parse(string.IsNullOrWhiteSpace(parametersJson) ? "{}" : parametersJson);
            return document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty("sessionMode", out var mode)
                && mode.ValueKind == JsonValueKind.String && mode.GetString() is "perNode" or "node" ? "One browser per step" : "One browser per run";
        }
        catch (JsonException)
        {
            return "One browser per run";
        }
    }

    /// <summary>"yes" or "no" for a boolean parameter, with the default when it is absent or unreadable.</summary>
    /// <param name="parametersJson">The parameters text.</param>
    /// <param name="name">The parameter name.</param>
    /// <param name="defaultValue">The value when absent.</param>
    /// <returns>yes or no.</returns>
    public static string Flag(string? parametersJson, string name, bool defaultValue)
    {
        var value = defaultValue;
        try
        {
            using var document = JsonDocument.Parse(string.IsNullOrWhiteSpace(parametersJson) ? "{}" : parametersJson);
            if (document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty(name, out var element) && element.ValueKind is JsonValueKind.True or JsonValueKind.False)
            {
                value = element.ValueKind == JsonValueKind.True;
            }
        }
        catch (JsonException)
        {
            // Unreadable parameters show the default.
        }

        return value ? "yes" : "no";
    }
}
