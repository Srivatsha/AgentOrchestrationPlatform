// File: ConnectionApprovalTests.cs
// Controls W18 and W19 (server side) of the connection wizard threat model (docs/architecture/threat-models/connection-wizard.md 5.5), over the REAL approval service, the REAL SQL stores
// and the REAL triggers of migration 0054:
//   * ONE approval covers the generated definition version AND the connection revision, by a second person with connectors.publish who is neither the submitter nor a contributor
//     (anyone who saved any part: A saves, B saves, B approves is refused); approval publishes the version and activates the revision in ONE transaction;
//   * the approver echoes both content hashes and If-Match; anything that changed since the submission is refused (409 SUBMISSION_STALE) and nothing is applied;
//   * a save after the submission supersedes it (trigger), so the approver can never approve content they did not see;
//   * the SQL backstops refuse a contributor's activation and approval even when the service is bypassed;
//   * the legacy publish and activate routes refuse owned objects (409 USE_CONNECTION_APPROVAL), and legacy connections keep their routes;
//   * every decision is audited (Granted first and required: when the audit store is down nothing is applied; refusals are Denied with their codes);
//   * the review view carries the generated definition diff (with the methods of added, removed and changed operations), the revision diff, the credential line and the contributors.

using AgentPlatform.AgentCatalog.Application.Connectors.Wizard;
using AgentPlatform.AgentCatalog.Domain.Exceptions;
using Microsoft.Data.SqlClient;
using Xunit;
using static AgentPlatform.AgentCatalog.Tests.Integration.CatalogTestSupport;
using static AgentPlatform.AgentCatalog.Tests.Integration.ConnectionWizardSupport;

namespace AgentPlatform.AgentCatalog.Tests.Integration;

/// <summary>The one approval of a connection.</summary>
public sealed class ConnectionApprovalTests : SettingsTenantTests
{
    private static async Task<(Guid TenantId, WizardActor Maker, WizardActor Checker, WizardSaveResult Saved, SubmissionRecord Submission)> SubmittedAsync(string? scope = null)
    {
        var (tenant, maker, checker) = await NewTenantAsync(HeldTenant);
        var saved = await maker.Wizard.SaveDraftAsync(Save(scope: scope), default);
        var submission = await maker.Approvals.SubmitAsync(saved.ConnectionId, default);
        return (tenant, maker, checker, saved, submission);
    }

    /// <summary>Loads the approver's view of a submission and its If-Match token (the Draft revision's row version).</summary>
    private static async Task<(SubmissionView View, string ETag)> LoadAsync(WizardActor actor, Guid submissionId)
    {
        var view = await actor.Approvals.GetAsync(submissionId, default);
        return (view, view.RevisionRowVersion);
    }

    /// <summary>W18: the submitter cannot approve their own submission, even holding connectors.publish (403 MAKER_CHECKER); nothing is applied.</summary>
    [Fact]
    public async Task Submitter_Refused()
    {
        var (tenant, maker, _, saved, submission) = await SubmittedAsync();
        var both = ActAsWizard(tenant, maker.UserId, CheckerCodes, maker.Audit);
        var (view, token) = await LoadAsync(both, submission.SubmissionId);

        await Assert.ThrowsAsync<ConnectorMakerCheckerException>(() => both.Approvals.ApproveAsync(submission.SubmissionId, token, EchoOf(view), default));

        Assert.Equal("Draft", await TextAsync("SELECT Status FROM connectors.ConnectionRevisions WHERE RevisionId = @R;", ("@R", saved.RevisionId)));
        Assert.Equal("Pending", await TextAsync("SELECT Status FROM connectors.ConnectionSubmissions WHERE SubmissionId = @S;", ("@S", submission.SubmissionId)));
    }

    /// <summary>W18: a co-editor (B saved a part, A submitted) cannot approve either: contributors are everyone who saved any part.</summary>
    [Fact]
    public async Task CoEditor_Refused()
    {
        var (_, a, _) = await NewTenantAsync(HeldTenant);
        var b = await AnotherAsync(a, CheckerCodes);
        var saved = await a.Wizard.SaveDraftAsync(Save(), default);
        await b.Wizard.SaveDraftAsync(Save(connectionId: saved.ConnectionId, name: FixedTestData.UniqueName("edited")), default);
        var submission = await a.Approvals.SubmitAsync(saved.ConnectionId, default);
        var (view, token) = await LoadAsync(b, submission.SubmissionId);

        var refused = await Assert.ThrowsAsync<ConnectorMakerCheckerException>(() => b.Approvals.ApproveAsync(submission.SubmissionId, token, EchoOf(view), default));

        Assert.Contains("cannot approve", refused.Message, StringComparison.Ordinal);
        Assert.Equal(2, view.Contributors.Count);
        Assert.Equal("Draft", await TextAsync("SELECT Status FROM connectors.ConnectionRevisions WHERE RevisionId = @R;", ("@R", saved.RevisionId)));
        var outsider = await AnotherAsync(a, CheckerCodes);
        await outsider.Approvals.ApproveAsync(submission.SubmissionId, token, EchoOf(view), default);
        Assert.Equal("Active", await TextAsync("SELECT Status FROM connectors.ConnectionRevisions WHERE RevisionId = @R;", ("@R", saved.RevisionId)));
    }

    /// <summary>W18: a second person approves: the definition version is Published by the approver, the revision Active by the approver, the pointer moved, the submission Approved: all together.</summary>
    [Fact]
    public async Task SecondPerson_PublishesAndActivatesAtomically()
    {
        var (_, maker, checker, saved, submission) = await SubmittedAsync();
        var (view, token) = await LoadAsync(checker, submission.SubmissionId);

        await checker.Approvals.ApproveAsync(submission.SubmissionId, token, EchoOf(view), default);

        var version = await maker.Definitions.GetVersionAsync(saved.DefinitionVersionId!.Value, default);
        Assert.Equal(("Published", checker.UserId), (version.Status, version.PublishedBy));
        Assert.Equal(view.ManifestSha256, version.ManifestSha256);
        var detail = await maker.Connections.GetAsync(saved.ConnectionId, default);
        Assert.Equal(saved.RevisionId, detail.Connection.ActiveRevisionId);
        Assert.Equal(("Active", checker.UserId), (detail.Revisions.Single().Status, detail.Revisions.Single().ActivatedBy));
        var after = await checker.Approvals.GetAsync(submission.SubmissionId, default);
        Assert.Equal(("Approved", checker.UserId), (after.Submission.Status, after.Submission.DecidedBy));
    }

    /// <summary>W18: an approval that fails part-way applies NOTHING: a wrong hash echo leaves the version Draft, the revision Draft and the submission Pending.</summary>
    [Fact]
    public async Task FailedApproval_AppliesNothing()
    {
        var (_, _, checker, saved, submission) = await SubmittedAsync();
        var (view, token) = await LoadAsync(checker, submission.SubmissionId);

        var stale = await Assert.ThrowsAsync<AgentCatalogConflictException>(() => checker.Approvals.ApproveAsync(submission.SubmissionId, token, new ApprovalEcho(view.ManifestSha256, new string('a', 64)), default));

        Assert.Equal("SUBMISSION_STALE", stale.Code);
        Assert.Equal("Draft", await TextAsync("SELECT Status FROM connectors.ConnectorDefinitionVersions WHERE DefinitionVersionId = @V;", ("@V", saved.DefinitionVersionId)));
        Assert.Equal("Draft", await TextAsync("SELECT Status FROM connectors.ConnectionRevisions WHERE RevisionId = @R;", ("@R", saved.RevisionId)));
        Assert.Equal("Pending", await TextAsync("SELECT Status FROM connectors.ConnectionSubmissions WHERE SubmissionId = @S;", ("@S", submission.SubmissionId)));
        Assert.Null(await TextAsync("SELECT CONVERT(NVARCHAR(40), ActiveRevisionId) FROM connectors.Connections WHERE ConnectionId = @C;", ("@C", saved.ConnectionId)));
    }

    /// <summary>W18: a save after the submission SUPERSEDES it (trigger); approving it is 409 SUBMISSION_STALE; the author resubmits and a second person approves the new content.</summary>
    [Fact]
    public async Task ChangedAfterSubmit_Superseded()
    {
        var (_, maker, checker, saved, submission) = await SubmittedAsync();
        var (view, token) = await LoadAsync(checker, submission.SubmissionId);

        await maker.Wizard.SaveDraftAsync(Save(connectionId: saved.ConnectionId, operations: new[] { Operation("changed_op", "/changed") }), default);

        Assert.Equal("Superseded", await TextAsync("SELECT Status FROM connectors.ConnectionSubmissions WHERE SubmissionId = @S;", ("@S", submission.SubmissionId)));
        var refused = await Assert.ThrowsAsync<AgentCatalogConflictException>(() => checker.Approvals.ApproveAsync(submission.SubmissionId, token, EchoOf(view), default));
        Assert.Equal("SUBMISSION_STALE", refused.Code);
        var resubmitted = await maker.Approvals.SubmitAsync(saved.ConnectionId, default);
        var (view2, token2) = await LoadAsync(checker, resubmitted.SubmissionId);
        Assert.False(view2.ChangedSinceSubmitted);
        await checker.Approvals.ApproveAsync(resubmitted.SubmissionId, token2, EchoOf(view2), default);
        Assert.Contains("changed_op", (await maker.Definitions.GetVersionAsync(saved.DefinitionVersionId!.Value, default)).ManifestJson, StringComparison.Ordinal);
    }

    /// <summary>W18: content changed through the LEGACY draft route (not the wizard) supersedes too; a stale If-Match and a missing one are refused; a wrong hash echo is 409.</summary>
    [Fact]
    public async Task StaleHash_409()
    {
        var (_, maker, checker, saved, submission) = await SubmittedAsync();
        var (view, token) = await LoadAsync(checker, submission.SubmissionId);

        var wrongManifest = await Assert.ThrowsAsync<AgentCatalogConflictException>(() => checker.Approvals.ApproveAsync(submission.SubmissionId, token, new ApprovalEcho(new string('b', 64), view.RevisionSha256), default));
        var nullEcho = await Assert.ThrowsAsync<AgentCatalogConflictException>(() => checker.Approvals.ApproveAsync(submission.SubmissionId, token, new ApprovalEcho(null, null), default));
        await Assert.ThrowsAsync<AgentCatalogPreconditionRequiredException>(() => checker.Approvals.ApproveAsync(submission.SubmissionId, null, EchoOf(view), default));
        var wrongToken = await Assert.ThrowsAsync<AgentCatalogConflictException>(() => checker.Approvals.ApproveAsync(submission.SubmissionId, "0000000000000001", EchoOf(view), default));

        Assert.Equal(("SUBMISSION_STALE", "SUBMISSION_STALE"), (wrongManifest.Code, nullEcho.Code));
        Assert.Null(wrongToken.Code);
        await maker.Connections.SaveDraftRevisionAsync(saved.ConnectionId, new AgentPlatform.AgentCatalog.Application.Connectors.ConnectionRevisionContent("https://" + AgentPlatform.AgentCatalog.Tests.Integration.ConnectorServiceSupport.AllowedHost + "/v9", "{}", null, null, null), default);
        Assert.Equal("Superseded", await TextAsync("SELECT Status FROM connectors.ConnectionSubmissions WHERE SubmissionId = @S;", ("@S", submission.SubmissionId)));
    }

    /// <summary>W18: the SQL trigger refuses a contributor's activation of the revision even when the service is bypassed, and refuses a contributor as the decider of a submission.</summary>
    [Fact]
    public async Task TriggerRefusesContributorActivation()
    {
        var (_, a, _) = await NewTenantAsync(HeldTenant);
        var b = await AnotherAsync(a, CheckerCodes);
        var saved = await a.Wizard.SaveDraftAsync(Save(), default);
        await b.Wizard.SaveDraftAsync(Save(connectionId: saved.ConnectionId, name: FixedTestData.UniqueName("b-edit")), default); // the revision is now authored by B; A is a contributor but not the author
        Assert.Equal(b.UserId, (await a.Connections.GetRevisionAsync(saved.RevisionId, default)).AuthoredBy);

        var activation = await Assert.ThrowsAsync<SqlException>(() => ConnectorFrameworkSupport.ActivateRevisionAsync(saved.RevisionId, a.UserId));
        Assert.Equal(50495, activation.Number);
        Assert.Equal("Draft", await TextAsync("SELECT Status FROM connectors.ConnectionRevisions WHERE RevisionId = @R;", ("@R", saved.RevisionId)));

        var submission = await a.Approvals.SubmitAsync(saved.ConnectionId, default);
        var decide = await Assert.ThrowsAsync<SqlException>(() => ExecAsync(
            "UPDATE connectors.ConnectionSubmissions SET Status = N'Approved', DecidedBy = @U, DecidedAt = SYSUTCDATETIME() WHERE SubmissionId = @S;", ("@U", b.UserId), ("@S", submission.SubmissionId)));
        Assert.Equal(50494, decide.Number);
    }

    /// <summary>W18: the LEGACY routes refuse owned objects: publishing the owned definition's Draft version and activating the owned connection's revision are both 409 USE_CONNECTION_APPROVAL.</summary>
    [Fact]
    public async Task OwnedDefinition_PublishRoute_409()
    {
        var (_, maker, checker, saved, _) = await SubmittedAsync();
        var version = await checker.Definitions.GetVersionAsync(saved.DefinitionVersionId!.Value, default);
        var revision = await checker.Connections.GetRevisionAsync(saved.RevisionId, default);

        var publish = await Assert.ThrowsAsync<AgentCatalogConflictException>(() => checker.Definitions.PublishAsync(version.DefinitionVersionId, version.RowVersion, default));
        var activate = await Assert.ThrowsAsync<AgentCatalogConflictException>(() => checker.Connections.ActivateRevisionAsync(saved.RevisionId, revision.RowVersion, default));

        Assert.Equal("USE_CONNECTION_APPROVAL", publish.Code);
        Assert.Equal("USE_CONNECTION_APPROVAL", activate.Code);
        Assert.Equal("Draft", await TextAsync("SELECT Status FROM connectors.ConnectorDefinitionVersions WHERE DefinitionVersionId = @V;", ("@V", saved.DefinitionVersionId)));
        Assert.Equal("Draft", await TextAsync("SELECT Status FROM connectors.ConnectionRevisions WHERE RevisionId = @R;", ("@R", saved.RevisionId)));
        Assert.NotNull(maker);
    }

    /// <summary>W18: every decision is audited: submitted Granted, approved Denied (MAKER_CHECKER, SUBMISSION_STALE), approved Granted, withdrawn Granted, each with the submission id; hashes ride on the grants.</summary>
    [Fact]
    public async Task EveryDecision_IsAudited()
    {
        var (tenant, maker, checker, saved, submission) = await SubmittedAsync();
        var (view, token) = await LoadAsync(checker, submission.SubmissionId);
        var submitterWithPublish = ActAsWizard(tenant, maker.UserId, CheckerCodes, maker.Audit);
        await Assert.ThrowsAsync<ConnectorMakerCheckerException>(() => submitterWithPublish.Approvals.ApproveAsync(submission.SubmissionId, token, EchoOf(view), default));
        await Assert.ThrowsAsync<AgentCatalogConflictException>(() => checker.Approvals.ApproveAsync(submission.SubmissionId, token, new ApprovalEcho("x", "y"), default));
        await checker.Approvals.ApproveAsync(submission.SubmissionId, token, EchoOf(view), default);
        var second = await maker.Wizard.SaveDraftAsync(Save(connectionId: saved.ConnectionId, name: FixedTestData.UniqueName("again")), default);
        var resubmitted = await maker.Approvals.SubmitAsync(second.ConnectionId, default);
        await maker.Approvals.WithdrawAsync(resubmitted.SubmissionId, default);

        var events = maker.Audit.Events.Where(e => e.TenantId == tenant).ToList();
        Assert.Contains(events, e => e.Action == WizardAuditAction.Submitted && e.Outcome == WizardAuditOutcome.Granted && e.SubmissionId == submission.SubmissionId && e.ManifestSha256 == view.ManifestSha256 && e.RevisionSha256 == view.RevisionSha256);
        Assert.Contains(events, e => e.Action == WizardAuditAction.Approved && e.Outcome == WizardAuditOutcome.Denied && e.ReasonCode == "MAKER_CHECKER" && e.SubmissionId == submission.SubmissionId);
        Assert.Contains(events, e => e.Action == WizardAuditAction.Approved && e.Outcome == WizardAuditOutcome.Denied && e.ReasonCode == "SUBMISSION_STALE");
        Assert.Contains(events, e => e.Action == WizardAuditAction.Approved && e.Outcome == WizardAuditOutcome.Granted && e.SubmissionId == submission.SubmissionId);
        Assert.Contains(events, e => e.Action == WizardAuditAction.Withdrawn && e.Outcome == WizardAuditOutcome.Granted && e.SubmissionId == resubmitted.SubmissionId);
        Assert.Equal("Withdrawn", await TextAsync("SELECT Status FROM connectors.ConnectionSubmissions WHERE SubmissionId = @S;", ("@S", resubmitted.SubmissionId)));
    }

    /// <summary>W18: the Granted record is REQUIRED and written first: with the audit store down a submission is not recorded and an approval is not applied.</summary>
    [Fact]
    public async Task AuditDown_AppliesNothing()
    {
        var (_, maker, checker, saved, submission) = await SubmittedAsync();
        var (view, token) = await LoadAsync(checker, submission.SubmissionId);
        checker.Audit.FailRequired = true;

        await Assert.ThrowsAsync<InvalidOperationException>(() => checker.Approvals.ApproveAsync(submission.SubmissionId, token, EchoOf(view), default));
        Assert.Equal("Pending", await TextAsync("SELECT Status FROM connectors.ConnectionSubmissions WHERE SubmissionId = @S;", ("@S", submission.SubmissionId)));
        Assert.Equal("Draft", await TextAsync("SELECT Status FROM connectors.ConnectionRevisions WHERE RevisionId = @R;", ("@R", saved.RevisionId)));

        checker.Audit.FailRequired = false;
        await maker.Approvals.WithdrawAsync(submission.SubmissionId, default);
        maker.Audit.FailRequired = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => maker.Approvals.SubmitAsync(saved.ConnectionId, default));
        Assert.Equal(0, await ScalarAsync("SELECT COUNT(*) FROM connectors.ConnectionSubmissions WHERE ConnectionId = @C AND Status = N'Pending';", ("@C", saved.ConnectionId)));
    }

    /// <summary>One submission at a time (409 SUBMISSION_ALREADY_PENDING); a withdrawn one frees the slot; a submission of an invalid Draft is refused.</summary>
    [Fact]
    public async Task OnePendingSubmission_AtATime()
    {
        var (_, maker, _, saved, submission) = await SubmittedAsync();

        var second = await Assert.ThrowsAsync<AgentCatalogConflictException>(() => maker.Approvals.SubmitAsync(saved.ConnectionId, default));
        await maker.Approvals.WithdrawAsync(submission.SubmissionId, default);
        var again = await maker.Approvals.SubmitAsync(saved.ConnectionId, default);

        Assert.Equal("SUBMISSION_ALREADY_PENDING", second.Code);
        Assert.NotEqual(submission.SubmissionId, again.SubmissionId);
        var withdrawnTwice = await Assert.ThrowsAsync<AgentCatalogConflictException>(() => maker.Approvals.WithdrawAsync(submission.SubmissionId, default));
        Assert.Equal("SUBMISSION_NOT_PENDING", withdrawnTwice.Code);
    }

    /// <summary>Owner decision SE-D02 (a): another maker cannot withdraw someone else's submission (403, audited Denied); a tenant Admin can.</summary>
    [Fact]
    public async Task Withdraw_OnlySubmitterOrTenantAdmin()
    {
        var (_, maker, _, _, submission) = await SubmittedAsync();
        var otherMaker = await AnotherAsync(maker, MakerCodes);
        var admin = await AnotherAsync(maker, MakerCodes.Append("personas.manage"));

        await Assert.ThrowsAsync<ConnectorMakerCheckerException>(() => otherMaker.Approvals.WithdrawAsync(submission.SubmissionId, default));
        Assert.Equal("Pending", await TextAsync("SELECT Status FROM connectors.ConnectionSubmissions WHERE SubmissionId = @S;", ("@S", submission.SubmissionId)));

        await admin.Approvals.WithdrawAsync(submission.SubmissionId, default);
        Assert.Equal("Withdrawn", await TextAsync("SELECT Status FROM connectors.ConnectionSubmissions WHERE SubmissionId = @S;", ("@S", submission.SubmissionId)));
    }

    /// <summary>W19 (server): the review view shows the whole generated definition when new, the revision against nothing, the credential line, the contributors and the two hashes; after an approval a second round shows only the DIFFERENCE with the methods of added, removed and changed operations.</summary>
    [Fact]
    public async Task SubmissionView_HasDiffHostAndContributors()
    {
        var (_, maker, checker) = await NewTenantAsync(HeldTenant);
        var saved = await maker.Wizard.SaveDraftAsync(Save(scope: "invoke", operations: new[] { Operation("keep_me", "/keep"), Operation("drop_me", "/drop"), Operation("move_me", "/before") }), default);
        var first = await maker.Approvals.SubmitAsync(saved.ConnectionId, default);
        var (view, token) = await LoadAsync(checker, first.SubmissionId);

        Assert.Equal("new", view.Definition.Kind);
        Assert.All(view.Definition.Operations, o => Assert.Equal("added", o.Change));
        Assert.Contains(view.Definition.Operations, o => o is { Key: "move_me", Method: "GET", Path: "/before" });
        Assert.Contains(view.Revision, c => c.Field == "baseUrl" && c.Before is null);
        Assert.Equal(("invoke", "api.example.test:443"), (view.Credential.Scope, view.Credential.Host));
        Assert.Contains("Credential invoke will be sent to api.example.test:443", view.Credential.Text, StringComparison.Ordinal);
        Assert.Contains(maker.UserId, view.Contributors);
        Assert.Equal(64, view.ManifestSha256.Length);
        Assert.False(view.ChangedSinceSubmitted);
        await checker.Approvals.ApproveAsync(first.SubmissionId, token, EchoOf(view), default);

        await maker.Wizard.SaveDraftAsync(Save(connectionId: saved.ConnectionId, name: (await maker.Connections.GetAsync(saved.ConnectionId, default)).Connection.Name, scope: "invoke", baseUrl: "https://api.example.test/v2",
            operations: new[] { Operation("keep_me", "/keep"), Operation("move_me", "/after", "HEAD"), Operation("brand_new", "/new") }), default);
        var second = await maker.Approvals.SubmitAsync(saved.ConnectionId, default);
        var diff = (await checker.Approvals.GetAsync(second.SubmissionId, default));

        Assert.Equal("changed", diff.Definition.Kind);
        var rows = diff.Definition.Operations.ToDictionary(o => o.Key, o => (o.Change, o.Method, o.Path));
        Assert.Equal(("unchanged", "GET", "/keep"), rows["keep_me"]);
        Assert.Equal(("changed", "HEAD", "/after"), rows["move_me"]);
        Assert.Equal(("added", "GET", "/new"), rows["brand_new"]);
        Assert.Equal(("removed", "GET", "/drop"), rows["drop_me"]);
        var baseUrl = Assert.Single(diff.Revision, c => c.Field == "baseUrl");
        Assert.Equal(("https://api.example.test/v1", "https://api.example.test/v2"), (baseUrl.Before, baseUrl.After));
        Assert.DoesNotContain(diff.Revision, c => c.Field == "credentialScope");
    }

    /// <summary>The newest submission is readable by connection; a foreign tenant's submission is the same not-found.</summary>
    [Fact]
    public async Task Submission_IsTenantScoped()
    {
        var (_, maker, _, saved, submission) = await SubmittedAsync();
        var (_, otherMaker, _) = await NewTenantAsync(FixedTestData.AcmeCorp);

        var latest = await maker.Approvals.GetLatestAsync(saved.ConnectionId, default);

        Assert.Equal(submission.SubmissionId, latest.Submission.SubmissionId);
        await Assert.ThrowsAsync<AgentCatalogNotFoundException>(() => otherMaker.Approvals.GetAsync(submission.SubmissionId, default));
        await Assert.ThrowsAsync<AgentCatalogNotFoundException>(() => otherMaker.Approvals.WithdrawAsync(submission.SubmissionId, default));
        await Assert.ThrowsAsync<AgentCatalogNotFoundException>(() => otherMaker.Approvals.SubmitAsync(saved.ConnectionId, default));
    }

    /// <summary>A live connection (approved by someone else), so the owned definition has a Published version and no Draft version or revision.</summary>
    private static async Task<(Guid TenantId, WizardActor Maker, WizardSaveResult Saved, string Name)> LiveAsync()
    {
        var (tenant, maker, checker) = await NewTenantAsync(HeldTenant);
        var saved = await maker.Wizard.SaveDraftAsync(Save(), default);
        var submission = await maker.Approvals.SubmitAsync(saved.ConnectionId, default);
        var view = await checker.Approvals.GetAsync(submission.SubmissionId, default);
        await checker.Approvals.ApproveAsync(submission.SubmissionId, view.RevisionRowVersion, EchoOf(view), default);
        return (tenant, maker, saved, (await maker.Connections.GetAsync(saved.ConnectionId, default)).Connection.Name);
    }

    /// <summary>The published manifest of the live connection with its one operation moved to another path (new content for a Draft version).</summary>
    private static async Task<string> ChangedManifestAsync(WizardActor actor, WizardSaveResult saved, string path) =>
        (await actor.Definitions.GetVersionAsync(saved.DefinitionVersionId!.Value, default)).ManifestJson.Replace("\"/vendors\"", "\"" + path + "\"", StringComparison.Ordinal);

    /// <summary>WA-F01: the person who INSERTED the owned Draft version through a path that bypasses the wizard (here the store, as the legacy draft save did) is a contributor: they cannot approve, in the service or in SQL, even though the connection had no Draft revision when they wrote it.</summary>
    [Fact]
    public async Task InsertedDraftVersionAuthor_Refused()
    {
        var (tenant, a, saved, name) = await LiveAsync();
        var b = await AnotherAsync(a, CheckerCodes);
        var store = new AgentPlatform.AgentCatalog.Infrastructure.Persistence.SqlConnectorDefinitionStore(ConnectionString);
        var insertedVersion = await store.SaveDraftAsync(tenant, saved.DefinitionId, b.UserId, await ChangedManifestAsync(a, saved, "/vendors-b"), default);
        await a.Wizard.SaveDraftAsync(Save(connectionId: saved.ConnectionId, name: name, operations: new[] { Operation("list_vendors", "/vendors-b") }), default);
        var submission = await a.Approvals.SubmitAsync(saved.ConnectionId, default);
        var (view, token) = await LoadAsync(b, submission.SubmissionId);
        Assert.Equal(insertedVersion, submission.DefinitionVersionId);
        Assert.Contains(b.UserId, view.Contributors);

        await Assert.ThrowsAsync<ConnectorMakerCheckerException>(() => b.Approvals.ApproveAsync(submission.SubmissionId, token, EchoOf(view), default));

        Assert.Contains(b.Audit.Events, e => e.Action == WizardAuditAction.Approved && e.Outcome == WizardAuditOutcome.Denied && e.ReasonCode == "MAKER_CHECKER" && e.SubmissionId == submission.SubmissionId);
        var decide = await Assert.ThrowsAsync<SqlException>(() => ExecAsync(
            "UPDATE connectors.ConnectionSubmissions SET Status = N'Approved', DecidedBy = @U, DecidedAt = SYSUTCDATETIME() WHERE SubmissionId = @S;", ("@U", b.UserId), ("@S", submission.SubmissionId)));
        Assert.Equal(50494, decide.Number);
        await ExecAsync("UPDATE connectors.ConnectionRevisions SET Status = N'Superseded' WHERE ConnectionId = @C AND Status = N'Active';", ("@C", saved.ConnectionId)); // free the one-Active slot so the activation reaches the trigger
        var activation = await Assert.ThrowsAsync<SqlException>(() => ConnectorFrameworkSupport.ActivateRevisionAsync(view.Submission.RevisionId, b.UserId));
        Assert.Equal(50495, activation.Number);
        Assert.Equal("Draft", await TextAsync("SELECT Status FROM connectors.ConnectionRevisions WHERE RevisionId = @R;", ("@R", view.Submission.RevisionId)));
        var outsider = await AnotherAsync(a, CheckerCodes);
        await outsider.Approvals.ApproveAsync(submission.SubmissionId, token, EchoOf(view), default);
        Assert.Equal("Published", await TextAsync("SELECT Status FROM connectors.ConnectorDefinitionVersions WHERE DefinitionVersionId = @V;", ("@V", insertedVersion)));
    }

    /// <summary>WA-F01: every INSERT and UPDATE of an owned Draft version is recorded against the VERSION whether or not the connection has a Draft revision: two different writers, two rows, and none on the connection's revision contributors.</summary>
    [Fact]
    public async Task DraftVersionEditWithoutDraftRevision_Recorded()
    {
        var (tenant, a, saved, _) = await LiveAsync();
        var b = await AnotherAsync(a, CheckerCodes);
        var c = await AnotherAsync(a, CheckerCodes);
        var store = new AgentPlatform.AgentCatalog.Infrastructure.Persistence.SqlConnectorDefinitionStore(ConnectionString);
        Assert.Equal(0, await ScalarAsync("SELECT COUNT(*) FROM connectors.ConnectionRevisions WHERE ConnectionId = @C AND Status = N'Draft';", ("@C", saved.ConnectionId)));

        var inserted = await store.SaveDraftAsync(tenant, saved.DefinitionId, b.UserId, await ChangedManifestAsync(a, saved, "/vendors-b"), default);
        var updated = await store.SaveDraftAsync(tenant, saved.DefinitionId, c.UserId, await ChangedManifestAsync(a, saved, "/vendors-c"), default);

        Assert.Equal(inserted, updated);
        Assert.Equal(2, await ScalarAsync("SELECT COUNT(*) FROM connectors.DefinitionDraftContributors WHERE DefinitionVersionId = @V AND UserId IN (@B, @C);", ("@V", inserted), ("@B", b.UserId), ("@C", c.UserId)));
        Assert.Equal(0, await ScalarAsync("SELECT COUNT(*) FROM connectors.ConnectionDraftContributors WHERE ConnectionId = @C AND UserId IN (@B, @X);", ("@C", saved.ConnectionId), ("@B", b.UserId), ("@X", c.UserId)));
        var manifestD = await ChangedManifestAsync(a, saved, "/vendors-d");
        var again = await Assert.ThrowsAsync<AgentCatalogConflictException>(() => a.Definitions.SaveDraftAsync(saved.DefinitionId, manifestD, default));
        Assert.Equal("USE_CONNECTION_WIZARD", again.Code);
    }

    /// <summary>WA-F01: the version contributor check also holds in SQL when the DefinitionVersionId contributor row is the only link (direct UPDATE of the submission by a version contributor).</summary>
    [Fact]
    public async Task VersionContributorRow_BlocksTheSqlBackstopToo()
    {
        var (tenant, a, saved, name) = await LiveAsync();
        var b = await AnotherAsync(a, CheckerCodes);
        var store = new AgentPlatform.AgentCatalog.Infrastructure.Persistence.SqlConnectorDefinitionStore(ConnectionString);
        await store.SaveDraftAsync(tenant, saved.DefinitionId, b.UserId, await ChangedManifestAsync(a, saved, "/vendors-b"), default);
        await a.Wizard.SaveDraftAsync(Save(connectionId: saved.ConnectionId, name: name, operations: new[] { Operation("list_vendors", "/vendors-b") }), default);
        var submission = await a.Approvals.SubmitAsync(saved.ConnectionId, default);
        await ExecAsync("DELETE FROM connectors.ConnectionDraftContributors WHERE RevisionId = @R AND UserId = @U;", ("@R", submission.RevisionId), ("@U", b.UserId));

        var decide = await Assert.ThrowsAsync<SqlException>(() => ExecAsync(
            "UPDATE connectors.ConnectionSubmissions SET Status = N'Approved', DecidedBy = @U, DecidedAt = SYSUTCDATETIME() WHERE SubmissionId = @S;", ("@U", b.UserId), ("@S", submission.SubmissionId)));

        Assert.Equal(50494, decide.Number);
    }
}
