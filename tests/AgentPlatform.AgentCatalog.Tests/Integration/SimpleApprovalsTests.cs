// File: SimpleApprovalsTests.cs
// [DB] build-simple-approvals (owner decision 2026-12-02: "just one person approval") against the REAL services and the REAL SQL triggers of the test database (migration 0085 applied). Proven here:
//   * the tenant setting "Require a second person" is ON for the fixed tenants by default and the settings service stores a change with who made it;
//   * a tool author and an agent author are refused while the setting is on and allowed while it is off (the SQL triggers read the same setting), and the connection's maker likewise;
//   * a connection's maker approving their own submission while the setting is off is audited with the self-approved flag; with it on the same call is refused (MAKER_CHECKER);
//   * the first project link requested with a connection is approved by the SAME Approve in one transaction, is withdrawn when the submission is withdrawn or superseded, needs a project admin to request,
//     and the link decision trigger (50526) follows the setting.
// This class holds the Test Settings tenant (LockAsync through SettingsTenantTests) because it changes the setting; every test restores it to ON in a finally.

using AgentPlatform.AgentCatalog.Application.Connectors.Wizard;
using AgentPlatform.AgentCatalog.Application.ProjectLinks;
using AgentPlatform.AgentCatalog.Application.Services;
using AgentPlatform.AgentCatalog.Domain.Enums;
using AgentPlatform.AgentCatalog.Domain.Exceptions;
using AgentPlatform.AgentCatalog.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using static AgentPlatform.AgentCatalog.Tests.Integration.CatalogTestSupport;
using static AgentPlatform.AgentCatalog.Tests.Integration.ConnectionWizardSupport;
using static AgentPlatform.AgentCatalog.Tests.Integration.ProjectLinkTestSupport;

namespace AgentPlatform.AgentCatalog.Tests.Integration;

/// <summary>The one-approval rule, the tenant setting, the triggers and the first project link, on real SQL.</summary>
[Collection(SchemaMutatingCollection.Name)]
public sealed class SimpleApprovalsTests : SettingsTenantTests
{
    /// <summary>Runs a test body with the held tenant's setting turned OFF and restores it to ON afterwards, whatever happens.</summary>
    /// <param name="tenant">The held tenant.</param>
    /// <param name="user">A fixed user of the tenant, recorded as who changed it.</param>
    /// <param name="body">The body.</param>
    /// <returns>A task.</returns>
    private static async Task WithSettingOffAsync(Guid tenant, Guid user, Func<Task> body)
    {
        await SetRequireSecondPersonAsync(tenant, false, user);
        try
        {
            await body();
        }
        finally
        {
            await SetRequireSecondPersonAsync(tenant, true, user);
        }
    }

    /// <summary>Builds the real connection approval service for a caller, with the real policy and an optional link service.</summary>
    private static ConnectionApprovalService ApprovalsFor(Guid tenant, Guid user, IEnumerable<string> codes, RecordingWizardAudit audit, IProjectConnectionLinkService? links) =>
        new(
            new SqlConnectionApprovalStore(ConnectionString), new SqlConnectionStore(ConnectionString), new SqlRegisteredEngineSource(ConnectionString),
            new AgentPlatform.AgentToolkit.Application.Manifests.ConnectorManifestValidator(), ConnectorServiceSupport.Policy, GuardFor(tenant, user, codes.ToArray()),
            NullLogger<ConnectionApprovalService>.Instance, audit, HostPolicy, null, Markers, new SqlProjectConnectionLinkStore(ConnectionString), links, ApprovalPolicyFor());

    /// <summary>Builds the real link service for a caller with the real policy.</summary>
    private static ProjectConnectionLinkService LinkServiceFor(Guid tenant, Guid user, ProjectConnectionLinkServiceTests.FakeAccess access) =>
        new(
            new SqlProjectConnectionLinkStore(ConnectionString), access, new ProjectConnectionLinkServiceTests.RecordingAudit(), new ProjectConnectionLinkServiceTests.Limit(),
            new ProjectConnectionLinkServiceTests.FakeLogins(), GuardFor(tenant, user, new[] { "connectors.manage" }), NullLogger<ProjectConnectionLinkService>.Instance, ApprovalPolicyFor());

    /// <summary>The fixed tenants default to "Require a second person" ON (the migration seeds it as data; no row also means ON).</summary>
    [Fact]
    public async Task Setting_DefaultsToRequired_ForTheFixedTenants()
    {
        var policy = ApprovalPolicyFor();

        Assert.True(await policy.RequireSecondPersonAsync(HeldTenant, default));
        Assert.True(await policy.RequireSecondPersonAsync(await MainTenantAsync(), default));
        Assert.True(await policy.RequireSecondPersonAsync(Guid.NewGuid(), default)); // no row: fail closed
    }

    /// <summary>The settings service stores the new value with the acting user and reads it back; only the migration's seed has no actor.</summary>
    [Fact]
    public async Task SettingsService_StoresTheChangeWithTheActor()
    {
        var tenant = HeldTenant;
        var user = UserFor(tenant, 0);
        var service = new TenantApprovalSettingsService(new SqlApprovalSettingsStore(ConnectionString), NullLogger<TenantApprovalSettingsService>.Instance);
        try
        {
            var off = await service.SetAsync(tenant, false, user, default);
            Assert.False(off.RequireSecondPerson);
            Assert.Equal(user, off.UpdatedByUserId);
            Assert.NotNull(off.UpdatedAt);
            Assert.False((await service.GetAsync(tenant, default)).RequireSecondPerson);
        }
        finally
        {
            var on = await service.SetAsync(tenant, true, user, default);
            Assert.True(on.RequireSecondPerson);
        }
    }

    /// <summary>A tool author cannot publish their own writing tool while the setting is on; while it is off they can, and the SQL trigger lets it through.</summary>
    [Fact]
    public async Task ToolPublish_ByTheAuthor_FollowsTheSetting()
    {
        var tenant = HeldTenant;
        var admin = ActAs(tenant, UserFor(tenant, 0), AdminCodes);
        var toolId = await admin.Tools.CreateToolAsync(new AgentPlatform.AgentCatalog.Application.Models.CreateToolRequest(null, UniqueToolName(), "Does a thing."), default);
        var versionId = await admin.Tools.SaveDraftVersionAsync(toolId, ToolDraft(write: true), default);

        await Assert.ThrowsAsync<AgentCatalogMakerCheckerException>(() => PublishToolAsync(admin, versionId));

        await WithSettingOffAsync(tenant, UserFor(tenant, 0), async () =>
        {
            await PublishToolAsync(admin, versionId);
            var published = (await admin.ToolReader.GetVersionsAsync(tenant, new[] { versionId }, default)).Single();
            Assert.Equal(DefinitionStatus.Published, published.Status);
            Assert.Equal(published.AuthoredBy, published.PublishedBy);
        });
    }

    /// <summary>An agent version's author cannot publish it (a pinned tool writes) while the setting is on; while it is off they can.</summary>
    [Fact]
    public async Task AgentPublish_ByTheAuthor_FollowsTheSetting()
    {
        var tenant = HeldTenant;
        var admin = ActAs(tenant, UserFor(tenant, 0), AdminCodes);
        var approver = ActAs(tenant, UserFor(tenant, 2), ApproverCodes);
        var (_, toolVersion) = await NewToolAsync(admin);
        await PublishToolAsync(approver, toolVersion);
        var agentId = await admin.Agents.CreateAgentAsync(new AgentPlatform.AgentCatalog.Application.Models.CreateAgentRequest(null, FixedTestData.UniqueName("Self"), "d"), default);
        var agentVersion = await admin.Agents.SaveDraftVersionAsync(agentId, AgentDraft(toolVersion), default);

        await Assert.ThrowsAsync<AgentCatalogMakerCheckerException>(() => PublishAgentAsync(admin, agentVersion));

        await WithSettingOffAsync(tenant, UserFor(tenant, 0), async () =>
        {
            await PublishAgentAsync(admin, agentVersion);
            Assert.Equal(DefinitionStatus.Published, (await admin.AgentReader.GetVersionAsync(tenant, agentVersion, default))!.Status);
        });
    }

    /// <summary>Creates a writing tool draft as the actor.</summary>
    private static async Task<(Guid ToolId, Guid VersionId)> NewToolAsync(Actor actor)
    {
        var toolId = await actor.Tools.CreateToolAsync(new AgentPlatform.AgentCatalog.Application.Models.CreateToolRequest(null, UniqueToolName(), "Does a thing."), default);
        return (toolId, await actor.Tools.SaveDraftVersionAsync(toolId, ToolDraft(write: true), default));
    }

    /// <summary>The maker approving their own connection is refused while the setting is on and succeeds, audited as self-approved, while it is off.</summary>
    [Fact]
    public async Task Connection_SelfApproval_FollowsTheSetting_AndIsAuditedAsSelfApproved()
    {
        var tenant = HeldTenant;
        var makerId = UserFor(tenant, 0);
        var audit = new RecordingWizardAudit();
        var maker = ActAsWizard(tenant, makerId, MakerCodes, audit);
        var both = ActAsWizard(tenant, makerId, CheckerCodes, audit);
        var saved = await maker.Wizard.SaveDraftAsync(Save(), default);
        var submission = await maker.Approvals.SubmitAsync(saved.ConnectionId, default);
        var view = await both.Approvals.GetAsync(submission.SubmissionId, default);
        Assert.Contains(view.Approval!.ReasonCode, new[] { "MAKER", "NO_ELIGIBLE_APPROVER" }); // nobody else holds connectors.publish here, so the guidance may say so
        Assert.False(view.Approval.CanApprove);

        await Assert.ThrowsAsync<ConnectorMakerCheckerException>(() => both.Approvals.ApproveAsync(submission.SubmissionId, view.RevisionRowVersion, EchoOf(view), default));

        await WithSettingOffAsync(tenant, makerId, async () =>
        {
            var viewOff = await both.Approvals.GetAsync(submission.SubmissionId, default);
            Assert.Equal(("CAN_APPROVE_OWN", true, true), (viewOff.Approval!.ReasonCode, viewOff.Approval.CanApprove, viewOff.Approval.SelfApproval));

            await both.Approvals.ApproveAsync(submission.SubmissionId, viewOff.RevisionRowVersion, EchoOf(viewOff), default);

            Assert.Equal("Active", await TextAsync("SELECT Status FROM connectors.ConnectionRevisions WHERE RevisionId = @R;", ("@R", saved.RevisionId)));
            Assert.Contains(audit.Events, e => e.Action == WizardAuditAction.Approved && e.Outcome == WizardAuditOutcome.Granted && e.SubmissionId == submission.SubmissionId && e.SelfApproved == true);
        });
    }

    /// <summary>A second person's approval carries no self-approved mark.</summary>
    [Fact]
    public async Task Connection_ApprovalByAnotherPerson_IsNotMarked()
    {
        var (_, maker, checker) = await NewTenantAsync(HeldTenant);
        var saved = await maker.Wizard.SaveDraftAsync(Save(), default);
        var submission = await maker.Approvals.SubmitAsync(saved.ConnectionId, default);
        var view = await checker.Approvals.GetAsync(submission.SubmissionId, default);

        await checker.Approvals.ApproveAsync(submission.SubmissionId, view.RevisionRowVersion, EchoOf(view), default);

        Assert.DoesNotContain(maker.Audit.Events, e => e.Action == WizardAuditAction.Approved && e.SubmissionId == submission.SubmissionId && e.SelfApproved == true);
        Assert.Equal(("CAN_APPROVE", false), (view.Approval!.ReasonCode, view.Approval.SelfApproval));
    }

    /// <summary>The first project link is requested with the connection and approved by the same Approve, in one transaction.</summary>
    [Fact]
    public async Task FirstLink_IsApprovedWithTheConnection_InOneTransaction()
    {
        var w = await NewWorldAsync(HeldTenant);
        var access = new ProjectConnectionLinkServiceTests.FakeAccess();
        access.Owner(w.Maker, w.ProjectA);
        var audit = new RecordingWizardAudit();
        var maker = ActAsWizard(w.TenantId, w.Maker, MakerCodes, audit);
        var makerApprovals = ApprovalsFor(w.TenantId, w.Maker, MakerCodes, audit, LinkServiceFor(w.TenantId, w.Maker, access));
        var checkerApprovals = ApprovalsFor(w.TenantId, w.Checker, CheckerCodes, audit, null);
        var saved = await maker.Wizard.SaveDraftAsync(Save(), default);

        var submission = await makerApprovals.SubmitAsync(saved.ConnectionId, default, new SubmissionLinkRequest(w.ProjectA, null, "all", null));

        var tied = await TextAsync("SELECT CONVERT(NVARCHAR(40), RevisionId) FROM connectors.ConnectionSubmissionLinks WHERE SubmissionId = @S;", ("@S", submission.SubmissionId));
        Assert.NotNull(tied);
        Assert.Equal("Pending", await TextAsync("SELECT Status FROM connectors.ProjectConnectionLinkRevisions WHERE RevisionId = @R;", ("@R", Guid.Parse(tied!))));
        Assert.Contains(audit.Events, e => e.Action == WizardAuditAction.Submitted && e.LinkRevisionId == Guid.Parse(tied!));
        var view = await checkerApprovals.GetAsync(submission.SubmissionId, default);
        Assert.Equal(("Pending", w.ProjectA), (view.Link!.Status, view.Link.ProjectId!.Value));

        await checkerApprovals.ApproveAsync(submission.SubmissionId, view.RevisionRowVersion, EchoOf(view), default);

        Assert.Equal("Active", await TextAsync("SELECT Status FROM connectors.ConnectionRevisions WHERE RevisionId = @R;", ("@R", saved.RevisionId)));
        Assert.Equal("Approved", await TextAsync("SELECT Status FROM connectors.ProjectConnectionLinkRevisions WHERE RevisionId = @R;", ("@R", Guid.Parse(tied!))));
        Assert.Equal(w.Checker.ToString(), (await TextAsync("SELECT CONVERT(NVARCHAR(40), DecidedBy) FROM connectors.ProjectConnectionLinkRevisions WHERE RevisionId = @R;", ("@R", Guid.Parse(tied!))))!, ignoreCase: true);
        Assert.Equal(tied, await TextAsync("SELECT CONVERT(NVARCHAR(40), ApprovedRevisionId) FROM connectors.ProjectConnectionLinks WHERE ConnectionId = @C AND RemovedAt IS NULL;", ("@C", saved.ConnectionId)), ignoreCase: true);
        Assert.Contains(audit.Events, e => e.Action == WizardAuditAction.Approved && e.Outcome == WizardAuditOutcome.Granted && e.LinkRevisionId == Guid.Parse(tied!));
    }

    /// <summary>Withdrawing the submission withdraws the tied link request and removes the link; a later save supersedes the submission and does the same.</summary>
    [Fact]
    public async Task FirstLink_IsWithdrawn_WithTheSubmission_AndWhenItIsSuperseded()
    {
        var w = await NewWorldAsync(HeldTenant);
        var access = new ProjectConnectionLinkServiceTests.FakeAccess();
        access.Owner(w.Maker, w.ProjectA);
        var audit = new RecordingWizardAudit();
        var maker = ActAsWizard(w.TenantId, w.Maker, MakerCodes, audit);
        var makerApprovals = ApprovalsFor(w.TenantId, w.Maker, MakerCodes, audit, LinkServiceFor(w.TenantId, w.Maker, access));
        var saved = await maker.Wizard.SaveDraftAsync(Save(), default);

        var first = await makerApprovals.SubmitAsync(saved.ConnectionId, default, new SubmissionLinkRequest(w.ProjectA, null, null, null));
        await makerApprovals.WithdrawAsync(first.SubmissionId, default);

        Assert.Equal(1, await ScalarAsync("SELECT COUNT(*) FROM connectors.ProjectConnectionLinkRevisions r JOIN connectors.ConnectionSubmissionLinks s ON s.RevisionId = r.RevisionId WHERE s.SubmissionId = @S AND r.Status = N'Withdrawn';", ("@S", first.SubmissionId)));
        Assert.Equal(0, await ScalarAsync("SELECT COUNT(*) FROM connectors.ProjectConnectionLinks WHERE ConnectionId = @C AND RemovedAt IS NULL;", ("@C", saved.ConnectionId)));

        var second = await makerApprovals.SubmitAsync(saved.ConnectionId, default, new SubmissionLinkRequest(w.ProjectA, null, null, null));
        await maker.Wizard.SaveDraftAsync(Save(connectionId: saved.ConnectionId, name: FixedTestData.UniqueName("edited")), default);

        Assert.Equal("Superseded", await TextAsync("SELECT Status FROM connectors.ConnectionSubmissions WHERE SubmissionId = @S;", ("@S", second.SubmissionId)));
        Assert.Equal(1, await ScalarAsync("SELECT COUNT(*) FROM connectors.ProjectConnectionLinkRevisions r JOIN connectors.ConnectionSubmissionLinks s ON s.RevisionId = r.RevisionId WHERE s.SubmissionId = @S AND r.Status = N'Withdrawn';", ("@S", second.SubmissionId)));
        Assert.Equal(0, await ScalarAsync("SELECT COUNT(*) FROM connectors.ProjectConnectionLinks WHERE ConnectionId = @C AND RemovedAt IS NULL;", ("@C", saved.ConnectionId)));
    }

    /// <summary>Asking for a first link needs a project admin of that project (the one project-access policy): a maker who is not one is refused and no submission is written.</summary>
    [Fact]
    public async Task FirstLink_NeedsAProjectAdmin_AndWritesNothingWhenRefused()
    {
        var w = await NewWorldAsync(HeldTenant);
        var access = new ProjectConnectionLinkServiceTests.FakeAccess();
        access.Owner(w.Maker, w.ProjectA);
        access.Member(w.Maker, w.ProjectB); // reaches ProjectB but does not administer it
        var audit = new RecordingWizardAudit();
        var maker = ActAsWizard(w.TenantId, w.Maker, MakerCodes, audit);
        var makerApprovals = ApprovalsFor(w.TenantId, w.Maker, MakerCodes, audit, LinkServiceFor(w.TenantId, w.Maker, access));
        var saved = await maker.Wizard.SaveDraftAsync(Save(), default);

        var refused = await Assert.ThrowsAsync<ProjectConnectionLinkException>(() => makerApprovals.SubmitAsync(saved.ConnectionId, default, new SubmissionLinkRequest(w.ProjectB, null, null, null)));

        Assert.Equal("PROJECT_ADMIN_REQUIRED", refused.Code);
        Assert.Equal(0, await ScalarAsync("SELECT COUNT(*) FROM connectors.ConnectionSubmissions WHERE ConnectionId = @C;", ("@C", saved.ConnectionId)));
        Assert.Equal(0, await ScalarAsync("SELECT COUNT(*) FROM connectors.ProjectConnectionLinks WHERE ConnectionId = @C;", ("@C", saved.ConnectionId)));
        Assert.Contains(audit.Events, e => e.Action == WizardAuditAction.Submitted && e.Outcome == WizardAuditOutcome.Denied && e.ReasonCode == "PROJECT_ADMIN_REQUIRED");
    }

    /// <summary>A host with no link service refuses a submission that carries a link (fail closed) and writes nothing.</summary>
    [Fact]
    public async Task FirstLink_WithoutALinkService_IsRefused()
    {
        var w = await NewWorldAsync(HeldTenant);
        var audit = new RecordingWizardAudit();
        var maker = ActAsWizard(w.TenantId, w.Maker, MakerCodes, audit);
        var makerApprovals = ApprovalsFor(w.TenantId, w.Maker, MakerCodes, audit, null);
        var saved = await maker.Wizard.SaveDraftAsync(Save(), default);

        var refused = await Assert.ThrowsAsync<AgentCatalogConflictException>(() => makerApprovals.SubmitAsync(saved.ConnectionId, default, new SubmissionLinkRequest(w.ProjectA, null, null, null)));

        Assert.Equal("LINK_UNAVAILABLE", refused.Code);
        Assert.Equal(0, await ScalarAsync("SELECT COUNT(*) FROM connectors.ConnectionSubmissions WHERE ConnectionId = @C;", ("@C", saved.ConnectionId)));
    }

    /// <summary>The link decision trigger refuses the requester while the setting is on (50526) and accepts them while it is off; the old CHECK no longer decides.</summary>
    [Fact]
    public async Task LinkDecisionTrigger_FollowsTheSetting()
    {
        var w = await NewWorldAsync(HeldTenant);
        var connectionId = await NewConnectionWithPairAsync(w, null, null);
        var linkId = Guid.NewGuid();
        var revisionId = Guid.NewGuid();
        await ExecAsync("INSERT INTO connectors.ProjectConnectionLinks (LinkId, TenantId, ConnectionId, ProjectId, Origin, CreatedBy) VALUES (@L, @T, @C, @P, N'Requested', @U);",
            ("@L", linkId), ("@T", w.TenantId), ("@C", connectionId), ("@P", w.ProjectA), ("@U", w.Maker));
        await ExecAsync("INSERT INTO connectors.ProjectConnectionLinkRevisions (RevisionId, LinkId, TenantId, RevisionNumber, ChangeKind, Status, DataScope, RequestedBy) VALUES (@R, @L, @T, 1, N'Create', N'Pending', N'All', @U);",
            ("@R", revisionId), ("@L", linkId), ("@T", w.TenantId), ("@U", w.Maker));
        const string decide = "UPDATE connectors.ProjectConnectionLinkRevisions SET Status = N'Approved', DecidedBy = @U, DecidedAt = SYSUTCDATETIME() WHERE RevisionId = @R;";

        var refused = await Assert.ThrowsAsync<SqlException>(() => ExecAsync(decide, ("@U", w.Maker), ("@R", revisionId)));
        Assert.Equal(50526, refused.Number);

        await WithSettingOffAsync(w.TenantId, w.Maker, async () =>
        {
            await ExecAsync(decide, ("@U", w.Maker), ("@R", revisionId));
            Assert.Equal("Approved", await TextAsync("SELECT Status FROM connectors.ProjectConnectionLinkRevisions WHERE RevisionId = @R;", ("@R", revisionId)));
        });
    }
}
