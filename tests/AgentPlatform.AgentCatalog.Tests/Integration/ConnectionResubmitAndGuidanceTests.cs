// File: ConnectionResubmitAndGuidanceTests.cs
// build-starter-agents phase 2, revision 1: the connection approval dead ends the owner hit, over the REAL approval service, stores and triggers:
//   * a Pending submission that is awaiting Discover is REPLACED, atomically, when its submitter or a tenant Admin submits again (old one Superseded, new one Pending, both audited);
//     another maker is refused 409 SUBMISSION_ALREADY_PENDING with the submitter's display name; a READY submission is never replaced;
//   * the submission view tells the CALLER whether they can approve and why (contributor, awaiting Discover, no permission, not pending), and lists who could (names only);
//   * a user holding only connectors.publish (with the agents.view every persona has) reads what the approval panel needs and approves, and can do nothing that needs connectors.manage;
//   * the seeded Approver persona holds connectors.publish (migration 0062) and still does not hold connectors.manage.
// The guidance lists the tenant's eligible approvers by persona, which is whole-tenant state, so every test holds the fixed Test Settings tenant under its cross-process lock (TestTenantHold):
// the persona grants are stripped when the hold is taken, each test grants exactly the personas it needs to the fixed Settings users, and the lock's reset restores names and grants.

using AgentPlatform.AgentCatalog.Application.Connectors.Wizard;
using AgentPlatform.AgentCatalog.Domain.Exceptions;
using Microsoft.Data.SqlClient;
using Xunit;
using static AgentPlatform.AgentCatalog.Tests.Integration.CatalogTestSupport;
using static AgentPlatform.AgentCatalog.Tests.Integration.ConnectionWizardSupport;

namespace AgentPlatform.AgentCatalog.Tests.Integration;

/// <summary>Resubmission of an awaiting submission, the approval guidance and the approve-only access.</summary>
public sealed class ConnectionResubmitAndGuidanceTests : IAsyncLifetime
{
    private TestTenantHold? _hold;

    /// <summary>The held Test Settings tenant every test of this class works in.</summary>
    private static Guid Tenant => FixedTestData.TestSettings;

    /// <summary>Takes the hold on Test Settings (personas stripped) before each test.</summary>
    /// <returns>A task that completes when the hold is taken.</returns>
    /// <remarks>Steps: 1. Arrange the HttpApi rows and the fixed data. 2. Take the Test Settings lock with its persona strip and purge.</remarks>
    public async Task InitializeAsync()
    {
        await MainTenantAsync();
        _hold = await TestTenantHold.AcquireAsync();
    }

    /// <summary>Releases the hold (purge, then the lock's reset restores names and grants).</summary>
    /// <returns>A task that completes when the lock is released.</returns>
    public async Task DisposeAsync()
    {
        if (_hold is not null)
        {
            await _hold.DisposeAsync();
        }
    }

    private const string NoOneElse = "No one else in this tenant can approve connections: give someone the Approver or Admin persona.";

    /// <summary>Takes the next unused fixed Test Settings user (already a member of the tenant), gives it a display name and (optionally) a persona.</summary>
    /// <param name="tenant">The held tenant.</param>
    /// <param name="displayName">The display name to show (the lock's reset restores the fixed one).</param>
    /// <param name="persona">A seeded persona name, or null for a member with none.</param>
    /// <returns>The user id.</returns>
    /// <remarks>Steps: 1. Take the next fixed user of the hold. 2. Rename it. 3. Grant the persona by name (the reset removes the grant at release).</remarks>
    private async Task<Guid> PersonAsync(Guid tenant, string displayName, string? persona)
    {
        var userId = _hold!.NextUser(tenant);
        await ExecAsync("UPDATE tenancy.Users SET DisplayName = @N WHERE UserId = @U;", ("@N", displayName), ("@U", userId));
        if (persona is not null)
        {
            await using var connection = new SqlConnection(ConnectionString);
            await connection.OpenAsync();
            await TestTenantHold.GrantAsync(connection, tenant, userId, persona);
        }

        return userId;
    }

    /// <summary>A relational actor (the SQL Server wizard), sharing the audit recorder.</summary>
    private static RelActor Rel(Guid tenant, Guid userId, IEnumerable<string> codes, RecordingWizardAudit audit) =>
        RelationalWizardSupport.Act(tenant, userId, codes, audit, new RecordingRelationalAudit());

    /// <summary>A tenant where "Dev User" saved a SQL Server draft (placeholder, tables not chosen) and submitted it early: the awaiting-Discover state.</summary>
    private async Task<(Guid Tenant, RelActor Maker, Guid MakerId, RecordingWizardAudit Audit, WizardSaveResult Saved, SubmissionRecord First)> AwaitingAsync()
    {
        var tenant = Tenant;
        var audit = new RecordingWizardAudit();
        var makerId = await PersonAsync(tenant, "Dev User", "Author");
        var maker = Rel(tenant, makerId, MakerCodes, audit);
        var saved = await maker.Wizard.SaveDraftAsync(RelationalWizardSupport.Save(), default);
        var first = await maker.Approvals.SubmitAsync(saved.ConnectionId, default);
        return (tenant, maker, makerId, audit, saved, first);
    }

    /// <summary>The status of a submission by plain SQL.</summary>
    private static Task<string?> StatusAsync(Guid submissionId) =>
        TextAsync("SELECT Status FROM connectors.ConnectionSubmissions WHERE SubmissionId = @S;", ("@S", submissionId));

    /// <summary>The submitter replaces their own awaiting-Discover submission: old Superseded, new Pending, one Pending only, and both writes audited.</summary>
    [Fact]
    public async Task Submitter_ReplacesTheirAwaitingSubmission_Atomically()
    {
        var (tenant, maker, makerId, audit, saved, first) = await AwaitingAsync();
        Assert.True((await maker.Approvals.GetAsync(first.SubmissionId, default)).AwaitingDiscovery);

        var second = await maker.Approvals.SubmitAsync(saved.ConnectionId, default);

        Assert.NotEqual(first.SubmissionId, second.SubmissionId);
        Assert.Equal("Superseded", await StatusAsync(first.SubmissionId));
        Assert.Equal("Pending", await StatusAsync(second.SubmissionId));
        Assert.Equal(1, await ScalarAsync("SELECT COUNT(*) FROM connectors.ConnectionSubmissions WHERE ConnectionId = @C AND Status = N'Pending';", ("@C", saved.ConnectionId)));
        Assert.Equal(makerId.ToString(), await TextAsync("SELECT CONVERT(NVARCHAR(40), DecidedBy) FROM connectors.ConnectionSubmissions WHERE SubmissionId = @S;", ("@S", first.SubmissionId)), ignoreCase: true);
        var events = audit.Events.Where(e => e.TenantId == tenant).ToList();
        Assert.Contains(events, e => e.Action == WizardAuditAction.Withdrawn && e.Outcome == WizardAuditOutcome.Granted && e.ReasonCode == "REPLACED_ON_RESUBMIT" && e.SubmissionId == first.SubmissionId);
        Assert.Contains(events, e => e.Action == WizardAuditAction.Submitted && e.Outcome == WizardAuditOutcome.Granted && e.SubmissionId == second.SubmissionId);
    }

    /// <summary>A tenant Admin (personas.manage) who is not the submitter can replace the awaiting submission too.</summary>
    [Fact]
    public async Task TenantAdmin_ReplacesAnotherMakersAwaitingSubmission()
    {
        var (tenant, _, _, audit, saved, first) = await AwaitingAsync();
        var admin = Rel(tenant, await PersonAsync(tenant, "Alice Admin", "Admin"), MakerCodes.Append("personas.manage"), audit);

        var second = await admin.Approvals.SubmitAsync(saved.ConnectionId, default);

        Assert.Equal("Superseded", await StatusAsync(first.SubmissionId));
        Assert.Equal("Pending", await StatusAsync(second.SubmissionId));
        Assert.Equal(second.SubmissionId, (await admin.Approvals.GetLatestAsync(saved.ConnectionId, default)).Submission.SubmissionId);
    }

    /// <summary>Another maker who is neither the submitter nor an Admin is refused 409 SUBMISSION_ALREADY_PENDING naming the submitter (display name only); nothing changes.</summary>
    [Fact]
    public async Task AnotherMaker_IsRefused_NamingTheSubmitter()
    {
        var (tenant, _, _, audit, saved, first) = await AwaitingAsync();
        var other = Rel(tenant, await PersonAsync(tenant, "Other Maker", "Author"), MakerCodes, audit);

        var refused = await Assert.ThrowsAsync<AgentCatalogConflictException>(() => other.Approvals.SubmitAsync(saved.ConnectionId, default));

        Assert.Equal("SUBMISSION_ALREADY_PENDING", refused.Code);
        Assert.Contains("Dev User", refused.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("@", refused.Message, StringComparison.Ordinal);
        Assert.Equal("Pending", await StatusAsync(first.SubmissionId));
        Assert.Equal(1, await ScalarAsync("SELECT COUNT(*) FROM connectors.ConnectionSubmissions WHERE ConnectionId = @C;", ("@C", saved.ConnectionId)));
    }

    /// <summary>SE-3: a refused other maker leaves a Denied Submitted record (SUBMISSION_ALREADY_PENDING) and no Granted Submitted or Withdrawn record of theirs.</summary>
    [Fact]
    public async Task RefusedMaker_LeavesDeniedRecord_AndNoGrantedOne()
    {
        var (tenant, _, _, audit, saved, _) = await AwaitingAsync();
        var otherId = await PersonAsync(tenant, "Other Maker", "Author");
        var other = Rel(tenant, otherId, MakerCodes, audit);
        var before = audit.Events.Count;

        await Assert.ThrowsAsync<AgentCatalogConflictException>(() => other.Approvals.SubmitAsync(saved.ConnectionId, default));

        var added = audit.Events.Skip(before).Where(e => e.TenantId == tenant).ToList();
        Assert.Contains(added, e => e.Action == WizardAuditAction.Submitted && e.Outcome == WizardAuditOutcome.Denied && e.ReasonCode == "SUBMISSION_ALREADY_PENDING");
        Assert.DoesNotContain(added, e => e.Outcome == WizardAuditOutcome.Granted);
    }

    /// <summary>SE-1: the store refuses a replace id that is not the waiting Pending submission (409 SUBMISSION_CHANGED) and changes nothing.</summary>
    [Fact]
    public async Task Store_StaleReplaceId_IsSubmissionChanged_AndRollsBack()
    {
        var (tenant, _, makerId, _, saved, first) = await AwaitingAsync();
        var store = new AgentPlatform.AgentCatalog.Infrastructure.Persistence.SqlConnectionApprovalStore(CatalogTestSupport.ConnectionString);

        var stale = await Assert.ThrowsAsync<AgentCatalogConflictException>(() => store.InsertSubmissionAsync(
            tenant, makerId, saved.ConnectionId, Guid.NewGuid(), _ => true, _ => null!, Guid.NewGuid(), _ => true, default));
        Assert.Equal("SUBMISSION_CHANGED", stale.Code);
        Assert.Equal("Pending", await StatusAsync(first.SubmissionId));

        await ExecAsync("UPDATE connectors.ConnectionSubmissions SET Status = N'Withdrawn', DecidedBy = @U, DecidedAt = SYSUTCDATETIME() WHERE SubmissionId = @S;", ("@S", first.SubmissionId), ("@U", makerId));
        var none = await Assert.ThrowsAsync<AgentCatalogConflictException>(() => store.InsertSubmissionAsync(
            tenant, makerId, saved.ConnectionId, Guid.NewGuid(), _ => true, _ => null!, first.SubmissionId, _ => true, default));
        Assert.Equal("SUBMISSION_CHANGED", none.Code);
        Assert.Equal(1, await ScalarAsync("SELECT COUNT(*) FROM connectors.ConnectionSubmissions WHERE ConnectionId = @C;", ("@C", saved.ConnectionId)));
    }

    /// <summary>SE-4: a caller holding only agents.view gets no approver names (the reason and NoEligibleApprover stay).</summary>
    [Fact]
    public async Task AgentsViewOnly_GetsNoApproverNames()
    {
        var tenant = Tenant;
        var audit = new RecordingWizardAudit();
        var alice = Rel(tenant, await PersonAsync(tenant, "Alice Admin", "Admin"), CheckerCodes, audit);
        await PersonAsync(tenant, "Maya Approver", "Approver");
        var viewer = Rel(tenant, await PersonAsync(tenant, "View Only", null), new[] { "agents.view" }, audit);
        var saved = await alice.Wizard.SaveDraftAsync(RelationalWizardSupport.Save(), default);
        var submission = await alice.Approvals.SubmitAsync(saved.ConnectionId, default);

        var guidance = (await viewer.Approvals.GetAsync(submission.SubmissionId, default)).Approval!;

        Assert.Empty(guidance.EligibleApprovers);
        Assert.False(guidance.NoEligibleApprover);
        Assert.Equal("NO_PUBLISH_PERMISSION", guidance.ReasonCode);
    }

    /// <summary>A READY (not awaiting) Pending submission is never replaced by a resubmission, not even by its submitter or an Admin: only a withdrawal frees it.</summary>
    [Fact]
    public async Task ReadySubmission_IsNeverReplaced()
    {
        var tenant = Tenant;
        var audit = new RecordingWizardAudit();
        var maker = ActAsWizard(tenant, await PersonAsync(tenant, "Dev User", "Author"), MakerCodes, audit);
        var admin = ActAsWizard(tenant, await PersonAsync(tenant, "Alice Admin", "Admin"), MakerCodes.Append("personas.manage"), audit);
        var saved = await maker.Wizard.SaveDraftAsync(Save(), default);
        var first = await maker.Approvals.SubmitAsync(saved.ConnectionId, default);
        Assert.True((await maker.Approvals.GetAsync(first.SubmissionId, default)).ReadyForApproval);

        var bySubmitter = await Assert.ThrowsAsync<AgentCatalogConflictException>(() => maker.Approvals.SubmitAsync(saved.ConnectionId, default));
        var byAdmin = await Assert.ThrowsAsync<AgentCatalogConflictException>(() => admin.Approvals.SubmitAsync(saved.ConnectionId, default));

        Assert.Equal(("SUBMISSION_ALREADY_PENDING", "SUBMISSION_ALREADY_PENDING"), (bySubmitter.Code, byAdmin.Code));
        Assert.Equal("Pending", await StatusAsync(first.SubmissionId));
        Assert.DoesNotContain(audit.Events, e => e.ReasonCode == "REPLACED_ON_RESUBMIT");
    }

    /// <summary>The caller's guidance: awaiting Discover names the submitter, the maker is told someone else must approve (code MAKER), eligible approvers exclude the maker and are names only.</summary>
    [Fact]
    public async Task Guidance_AwaitingAndContributor_AndTheEligibleList()
    {
        var tenant = Tenant;
        var audit = new RecordingWizardAudit();
        var aliceId = await PersonAsync(tenant, "Alice Admin", "Admin");
        var alice = Rel(tenant, aliceId, CheckerCodes, audit);
        var maya = Rel(tenant, await PersonAsync(tenant, "Maya Approver", "Approver"), new[] { "agents.view", "connectors.publish" }, audit);
        var dev = Rel(tenant, await PersonAsync(tenant, "Dev User", "Author"), MakerCodes, audit);
        var saved = await alice.Wizard.SaveDraftAsync(RelationalWizardSupport.Save(), default);
        var submission = await alice.Approvals.SubmitAsync(saved.ConnectionId, default);

        var forMaya = (await maya.Approvals.GetAsync(submission.SubmissionId, default)).Approval!;
        var forAlice = (await alice.Approvals.GetLatestAsync(saved.ConnectionId, default)).Approval!;
        var forDev = (await dev.Approvals.GetAsync(submission.SubmissionId, default)).Approval!;

        Assert.Equal(("AWAITING_DISCOVERY", false), (forMaya.ReasonCode, forMaya.CanApprove));
        Assert.Equal("Waiting for Alice Admin to choose tables in Discover.", forMaya.Reason);
        Assert.Equal(new[] { "Maya Approver" }, forMaya.EligibleApprovers);
        Assert.False(forMaya.NoEligibleApprover);
        Assert.Equal(("MAKER", "You prepared or submitted this connection, so someone else must approve it."), (forAlice.ReasonCode, forAlice.Reason));
        Assert.Equal(new[] { "Maya Approver" }, forAlice.EligibleApprovers);
        Assert.Equal("NO_PUBLISH_PERMISSION", forDev.ReasonCode);
        Assert.False(forDev.CanApprove);
    }

    /// <summary>When nobody else holds connectors.publish the guidance says so in the fixed sentence, for the contributor and for a caller without the permission.</summary>
    [Fact]
    public async Task Guidance_NoEligibleApprover_SaysSo()
    {
        var tenant = Tenant;
        var audit = new RecordingWizardAudit();
        var alice = Rel(tenant, await PersonAsync(tenant, "Alice Admin", "Admin"), CheckerCodes, audit);
        var dev = Rel(tenant, await PersonAsync(tenant, "Dev User", "Author"), MakerCodes, audit);
        var saved = await alice.Wizard.SaveDraftAsync(RelationalWizardSupport.Save(), default);
        var submission = await alice.Approvals.SubmitAsync(saved.ConnectionId, default);

        var forAlice = (await alice.Approvals.GetAsync(submission.SubmissionId, default)).Approval!;
        var forDev = (await dev.Approvals.GetAsync(submission.SubmissionId, default)).Approval!;

        foreach (var guidance in new[] { forAlice, forDev })
        {
            Assert.Equal(("NO_ELIGIBLE_APPROVER", NoOneElse), (guidance.ReasonCode, guidance.Reason));
            Assert.True(guidance.NoEligibleApprover);
            Assert.Empty(guidance.EligibleApprovers);
            Assert.False(guidance.CanApprove);
        }
    }

    /// <summary>A ready submission shows CAN_APPROVE to an eligible second person, who approves; afterwards the view says NOT_PENDING.</summary>
    [Fact]
    public async Task Guidance_ReadyThenApproved()
    {
        var tenant = Tenant;
        var audit = new RecordingWizardAudit();
        var maker = ActAsWizard(tenant, await PersonAsync(tenant, "Dev User", "Author"), MakerCodes, audit);
        var maya = ActAsWizard(tenant, await PersonAsync(tenant, "Maya Approver", "Approver"), new[] { "agents.view", "connectors.publish" }, audit);
        var saved = await maker.Wizard.SaveDraftAsync(Save(), default);
        var submission = await maker.Approvals.SubmitAsync(saved.ConnectionId, default);

        var view = await maya.Approvals.GetAsync(submission.SubmissionId, default);
        Assert.Equal(("CAN_APPROVE", true), (view.Approval!.ReasonCode, view.Approval.CanApprove));
        await maya.Approvals.ApproveAsync(submission.SubmissionId, view.RevisionRowVersion, EchoOf(view), default);

        var after = (await maya.Approvals.GetAsync(submission.SubmissionId, default)).Approval!;
        Assert.Equal(("NOT_PENDING", false), (after.ReasonCode, after.CanApprove));
    }

    /// <summary>A user with connectors.publish and agents.view but NOT connectors.manage reads the connection, its revisions and both submission views and approves; every manage action is refused.</summary>
    [Fact]
    public async Task PublishOnlyUser_ReadsAndApproves_ButCannotManage()
    {
        var tenant = Tenant;
        var audit = new RecordingWizardAudit();
        var maker = ActAsWizard(tenant, await PersonAsync(tenant, "Dev User", "Author"), MakerCodes, audit);
        var publishOnly = new[] { "agents.view", "connectors.publish" };
        var approver = ActAsWizard(tenant, await PersonAsync(tenant, "Maya Approver", "Approver"), publishOnly, audit);
        var relApprover = Rel(tenant, approver.UserId, publishOnly, audit);
        var saved = await maker.Wizard.SaveDraftAsync(Save(), default);
        var submission = await maker.Approvals.SubmitAsync(saved.ConnectionId, default);

        Assert.Contains(await approver.Connections.ListAsync(null, false, default), c => c.ConnectionId == saved.ConnectionId);
        Assert.Equal(saved.ConnectionId, (await approver.Connections.GetAsync(saved.ConnectionId, default)).Connection.ConnectionId);
        Assert.Equal(saved.RevisionId, (await approver.Connections.GetRevisionAsync(saved.RevisionId, default)).RevisionId);
        Assert.Equal(submission.SubmissionId, (await approver.Approvals.GetLatestAsync(saved.ConnectionId, default)).Submission.SubmissionId);
        var view = await approver.Approvals.GetAsync(submission.SubmissionId, default);

        await Assert.ThrowsAsync<AgentCatalogAuthorizationException>(() => approver.Wizard.SaveDraftAsync(Save(connectionId: saved.ConnectionId), default));
        await Assert.ThrowsAsync<AgentCatalogAuthorizationException>(() => approver.Approvals.SubmitAsync(saved.ConnectionId, default));
        await Assert.ThrowsAsync<AgentCatalogAuthorizationException>(() => approver.Approvals.WithdrawAsync(submission.SubmissionId, default));
        await Assert.ThrowsAsync<AgentCatalogAuthorizationException>(() => approver.Connections.ArchiveAsync(saved.ConnectionId, default));
        await Assert.ThrowsAsync<AgentCatalogAuthorizationException>(() => approver.Connections.DiscardDraftAsync(saved.ConnectionId, default));
        await Assert.ThrowsAsync<AgentCatalogAuthorizationException>(() => approver.Connections.RequestTestAsync(saved.ConnectionId, null, default));
        await Assert.ThrowsAsync<AgentCatalogAuthorizationException>(() => relApprover.Relational.RequestJobAsync(saved.ConnectionId, "discover", default));
        Assert.Equal("Pending", await StatusAsync(submission.SubmissionId));

        await approver.Approvals.ApproveAsync(submission.SubmissionId, view.RevisionRowVersion, EchoOf(view), default);
        Assert.Equal("Approved", await StatusAsync(submission.SubmissionId));
    }

    /// <summary>Migration 0062: the Approver persona holds connectors.publish (and agents.view) but not connectors.manage.</summary>
    [Fact]
    public async Task ApproverPersona_HoldsPublish_ButNotManage()
    {
        async Task<long> HeldAsync(string code) => await ScalarAsync(
            @"SELECT COUNT(*) FROM tenancy.RolePermissions rp
              INNER JOIN tenancy.Roles r ON r.RoleId = rp.RoleId INNER JOIN tenancy.Permissions p ON p.PermissionId = rp.PermissionId
              WHERE r.Name = N'Approver' AND p.Code = @C;", ("@C", code));

        Assert.Equal(1, await HeldAsync("connectors.publish"));
        Assert.Equal(1, await HeldAsync("agents.view"));
        Assert.Equal(0, await HeldAsync("connectors.manage"));
    }
}
