// File: SimpleApprovalsTests.cs
// [DB] build-simple-approvals (owner decision 2026-12-02: "just one person approval") against the REAL services and the REAL SQL triggers of the test database (migration 0085 applied). Proven here:
//   * the tenant setting "Require a second person" is ON for the fixed tenants by default and the settings service stores a change with who made it;
//   * a tool author and an agent author are refused while the setting is on and allowed while it is off (the SQL triggers read the same setting), and the connection's maker likewise;
//   * a connection's maker approving their own submission while the setting is off is audited with the self-approved flag; with it on the same call is refused (MAKER_CHECKER);
//   * the first project link requested with a connection is approved by the SAME Approve in one transaction, is withdrawn when the submission is withdrawn or superseded, needs a project admin to request,
//     and the link decision trigger (50526) follows the setting.
// Revision 1 adds: every SQL trigger that reads the setting is proven directly (raw SQL, service bypassed) ON refused and OFF allowed with the same maker (connection revision activation 50365/50495, tool
// version publish 50336, definition version publish 50354, capability publish 50348, agent publish 50324, link decision 50526); a tenant with NO setting row is still refused (fail closed); a self-approved
// first link is decided by the maker with both approvals audited self-approved; and an unreachable project is the same refusal as a missing one.
// This class holds the Test Settings tenant (LockAsync through SettingsTenantTests) because it changes the setting; every test restores it to ON in a finally.

using AgentPlatform.AgentCatalog.Application.Connectors.Wizard;
using AgentPlatform.AgentCatalog.Application.ProjectLinks;
using AgentPlatform.AgentCatalog.Application.Models;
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
        // The hold strips every persona grant, so a second eligible approver must exist for the guidance to be exactly MAKER (not NO_ELIGIBLE_APPROVER): grant the Approver persona
        // (which holds connectors.publish) to another fixed user of the tenant; the lock's reset removes the grant at release.
        await using (var grant = new SqlConnection(ConnectionString))
        {
            await grant.OpenAsync();
            await TestTenantHold.GrantAsync(grant, tenant, UserFor(tenant, 2), "Approver");
        }

        var view = await both.Approvals.GetAsync(submission.SubmissionId, default);
        Assert.Equal(("MAKER", false), (view.Approval!.ReasonCode, view.Approval.CanApprove));
        Assert.NotEmpty(view.Approval.EligibleApprovers);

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
    /// <summary>Deletes the held tenant's setting row (the state of a tenant that never had one); the reset of the hold and a finally restore it.</summary>
    /// <param name="tenant">The held tenant.</param>
    /// <returns>A task.</returns>
    private static Task DeleteSettingRowAsync(Guid tenant) => ExecAsync("DELETE FROM tenancy.TenantApprovalSettings WHERE TenantId = @T;", ("@T", tenant));

    /// <summary>Raw publish of a tool version as a given publisher (the captured identity the service would stamp is supplied from the tool row).</summary>
    private const string RawToolPublish =
        "UPDATE tv SET Status = 'Published', PublishedBy = @P, PublishedAt = SYSUTCDATETIME(), CapturedToolName = t.Name, CapturedToolDescription = t.Description FROM agents.ToolVersions tv INNER JOIN agents.Tools t ON t.ToolId = tv.ToolId WHERE tv.ToolVersionId = @V;";

    /// <summary>Raw publish of an agent version as a given publisher.</summary>
    private const string RawAgentPublish = "UPDATE agents.AgentVersions SET Status = 'Published', PublishedBy = @P, PublishedAt = SYSUTCDATETIME() WHERE AgentVersionId = @V;";

    /// <summary>The connection revision's activation trigger (50365, or 50495 when a submission is pending) refuses the author while the setting is on and lets the same author through while it is off.</summary>
    /// <remarks>Steps: 1. A connection with a Draft revision authored by the maker. 2. Raw activation by the maker: refused. 3. Setting off: the same activation succeeds. 4. The setting is restored in the helper's finally.</remarks>
    [Fact]
    public async Task ConnectionRevisionActivation_ByTheAuthor_FollowsTheSetting_InSql()
    {
        var w = await NewWorldAsync(HeldTenant);
        var connectionId = await NewConnectionWithPairAsync(w, null, null, activate: false);
        var revisionId = Guid.Parse((await TextAsync("SELECT TOP 1 CONVERT(NVARCHAR(40), RevisionId) FROM connectors.ConnectionRevisions WHERE ConnectionId = @C;", ("@C", connectionId)))!);

        var refused = await Assert.ThrowsAsync<SqlException>(() => ConnectorFrameworkSupport.ActivateRevisionAsync(revisionId, w.Maker));
        Assert.Contains(refused.Number, new[] { 50365, 50495 });
        Assert.Equal("Draft", await TextAsync("SELECT Status FROM connectors.ConnectionRevisions WHERE RevisionId = @R;", ("@R", revisionId)));

        await WithSettingOffAsync(w.TenantId, w.Maker, async () =>
        {
            await ConnectorFrameworkSupport.ActivateRevisionAsync(revisionId, w.Maker);
            Assert.Equal("Active", await TextAsync("SELECT Status FROM connectors.ConnectionRevisions WHERE RevisionId = @R;", ("@R", revisionId)));
        });
    }

    /// <summary>The tool version publish trigger (50336) refuses the author of a writing tool while the setting is on, and accepts the same author while it is off.</summary>
    [Fact]
    public async Task ToolVersionPublish_ByTheAuthor_FollowsTheSetting_InSql()
    {
        var tenant = HeldTenant;
        var author = UserFor(tenant, 0);
        var (_, versionId) = await NewToolAsync(ActAs(tenant, author, AdminCodes));

        var refused = await Assert.ThrowsAsync<SqlException>(() => ExecAsync(RawToolPublish, ("@P", author), ("@V", versionId)));
        Assert.Equal(50336, refused.Number);

        await WithSettingOffAsync(tenant, author, async () =>
        {
            await ExecAsync(RawToolPublish, ("@P", author), ("@V", versionId));
            Assert.Equal("Published", await TextAsync("SELECT Status FROM agents.ToolVersions WHERE ToolVersionId = @V;", ("@V", versionId)));
        });
    }

    /// <summary>The connector definition version publish trigger (50354) refuses the author while the setting is on and accepts the same author while it is off.</summary>
    [Fact]
    public async Task DefinitionVersionPublish_ByTheAuthor_FollowsTheSetting_InSql()
    {
        var w = await NewWorldAsync(HeldTenant);
        var definition = await ConnectorFrameworkSupport.NewDefinitionAsync(w.TenantId, w.Maker);
        var version = await ConnectorFrameworkSupport.NewVersionAsync(w.TenantId, definition, w.Maker);

        var refused = await Assert.ThrowsAsync<SqlException>(() => ConnectorFrameworkSupport.PublishVersionAsync(version, w.Maker));
        Assert.Equal(50354, refused.Number);

        await WithSettingOffAsync(w.TenantId, w.Maker, async () =>
        {
            await ConnectorFrameworkSupport.PublishVersionAsync(version, w.Maker);
            Assert.Equal("Published", await TextAsync("SELECT Status FROM connectors.ConnectorDefinitionVersions WHERE DefinitionVersionId = @V;", ("@V", version)));
        });
    }

    /// <summary>The capability publish trigger (50348) refuses the author of a version with a browser click capability while the setting is on, and accepts them while it is off.</summary>
    /// <remarks>Steps: 1. A Browser connection with an Active revision (authored and activated by two different users). 2. An agent draft by the author declaring browser click. 3. Raw publish by the author: refused, then allowed with the setting off.</remarks>
    [Fact]
    public async Task CapabilityPublish_ByTheAuthor_FollowsTheSetting_InSql()
    {
        var tenant = HeldTenant;
        var author = UserFor(tenant, 0);
        var checker = UserFor(tenant, 1);
        var definition = Guid.NewGuid();
        await ExecAsync(
            "INSERT INTO connectors.ConnectorDefinitions (DefinitionId, TenantId, [Key], EngineType, Provider, DisplayName, IconKey, CreatedBy) VALUES (@D, @T, @K, N'Browser', N'playwright', N'Capability test definition', N'globe', @U);",
            ("@D", definition), ("@T", tenant), ("@K", FixedTestData.UniqueName("capdef")), ("@U", author));
        var connection = await ConnectorFrameworkSupport.NewConnectionAsync(tenant, definition, author);
        var revision = await ConnectorFrameworkSupport.NewRevisionAsync(tenant, connection, author);
        await ConnectorFrameworkSupport.ActivateRevisionAsync(revision, checker);
        await ExecAsync("UPDATE connectors.Connections SET ActiveRevisionId = @R WHERE ConnectionId = @C;", ("@R", revision), ("@C", connection));
        var admin = ActAs(tenant, author, AdminCodes);
        var agentId = await admin.Agents.CreateAgentAsync(new CreateAgentRequest(null, FixedTestData.UniqueName("cap-agent"), null), default);
        var versionId = await admin.Agents.SaveDraftVersionAsync(agentId, AgentDraft() with { Capabilities = new[] { new CapabilityDeclaration("browser", connection, new[] { "click" }) } }, default);

        var refused = await Assert.ThrowsAsync<SqlException>(() => ExecAsync(RawAgentPublish, ("@P", author), ("@V", versionId)));
        Assert.Equal(50348, refused.Number);

        await WithSettingOffAsync(tenant, author, async () =>
        {
            await ExecAsync(RawAgentPublish, ("@P", author), ("@V", versionId));
            Assert.Equal("Published", await TextAsync("SELECT Status FROM agents.AgentVersions WHERE AgentVersionId = @V;", ("@V", versionId)));
        });
    }

    /// <summary>
    /// A tenant with NO setting row is still refused everywhere (fail closed): the agent publish trigger (50324) and the service, and the link decision trigger (50526).
    /// </summary>
    /// <remarks>
    /// Steps:
    /// 1. Delete the held tenant's setting row (the FixedTestData reset does the same between holders).
    /// 2. An agent version pinning a writing tool: the author's publish is refused by the service and by raw SQL (50324).
    /// 3. A pending link revision: its requester's decision is refused (50526).
    /// 4. Restore the row to ON in a finally.
    /// </remarks>
    [Fact]
    public async Task WithNoSettingRow_MakerPublishAndLinkDecision_AreStillRefused()
    {
        var tenant = HeldTenant;
        var author = UserFor(tenant, 0);
        var w = await NewWorldAsync(tenant);
        var admin = ActAs(tenant, author, AdminCodes);
        var approver = ActAs(tenant, UserFor(tenant, 2), ApproverCodes);
        var (_, toolVersion) = await NewToolAsync(admin);
        await PublishToolAsync(approver, toolVersion);
        var agentId = await admin.Agents.CreateAgentAsync(new CreateAgentRequest(null, FixedTestData.UniqueName("NoRow"), "d"), default);
        var agentVersion = await admin.Agents.SaveDraftVersionAsync(agentId, AgentDraft(toolVersion), default);
        var connectionId = await NewConnectionWithPairAsync(w, null, null);
        var linkId = Guid.NewGuid();
        var revisionId = Guid.NewGuid();
        await ExecAsync("INSERT INTO connectors.ProjectConnectionLinks (LinkId, TenantId, ConnectionId, ProjectId, Origin, CreatedBy) VALUES (@L, @T, @C, @P, N'Requested', @U);",
            ("@L", linkId), ("@T", tenant), ("@C", connectionId), ("@P", w.ProjectA), ("@U", w.Maker));
        await ExecAsync("INSERT INTO connectors.ProjectConnectionLinkRevisions (RevisionId, LinkId, TenantId, RevisionNumber, ChangeKind, Status, DataScope, RequestedBy) VALUES (@R, @L, @T, 1, N'Create', N'Pending', N'All', @U);",
            ("@R", revisionId), ("@L", linkId), ("@T", tenant), ("@U", w.Maker));
        try
        {
            await DeleteSettingRowAsync(tenant);

            await Assert.ThrowsAsync<AgentCatalogMakerCheckerException>(() => PublishAgentAsync(admin, agentVersion));
            Assert.Equal(50324, (await Assert.ThrowsAsync<SqlException>(() => ExecAsync(RawAgentPublish, ("@P", author), ("@V", agentVersion)))).Number);
            Assert.Equal(50526, (await Assert.ThrowsAsync<SqlException>(() => ExecAsync(
                "UPDATE connectors.ProjectConnectionLinkRevisions SET Status = N'Approved', DecidedBy = @U, DecidedAt = SYSUTCDATETIME() WHERE RevisionId = @R;", ("@U", w.Maker), ("@R", revisionId)))).Number);
            Assert.Equal("Draft", await TextAsync("SELECT Status FROM agents.AgentVersions WHERE AgentVersionId = @V;", ("@V", agentVersion)));
        }
        finally
        {
            await SetRequireSecondPersonAsync(tenant, true, author);
        }
    }

    /// <summary>
    /// A maker who approves their own connection together with its first project link, while the setting is off, decides both in one go: the link is Approved by the maker and the Approved audit
    /// carries SelfApproved and names the tied link revision.
    /// </summary>
    /// <remarks>
    /// Steps: 1. Setting off. 2. The maker saves, submits with a link to a project they own, reads the submission and approves it. 3. The connection is Active, the link revision is Approved with DecidedBy = the maker,
    /// and the Approved wizard audit (which also records the link's approval, as one transaction decides both) is Granted, self-approved, and tied to that link revision.
    /// </remarks>
    [Fact]
    public async Task FirstLink_SelfApproved_WhenTheSettingIsOff_DecidedByTheMaker()
    {
        var w = await NewWorldAsync(HeldTenant);
        var access = new ProjectConnectionLinkServiceTests.FakeAccess();
        access.Owner(w.Maker, w.ProjectA);
        var audit = new RecordingWizardAudit();
        var maker = ActAsWizard(w.TenantId, w.Maker, MakerCodes, audit);
        var approvals = ApprovalsFor(w.TenantId, w.Maker, CheckerCodes, audit, LinkServiceFor(w.TenantId, w.Maker, access));
        var saved = await maker.Wizard.SaveDraftAsync(Save(), default);

        await WithSettingOffAsync(w.TenantId, w.Maker, async () =>
        {
            var submission = await approvals.SubmitAsync(saved.ConnectionId, default, new SubmissionLinkRequest(w.ProjectA, null, "all", null));
            var tied = Guid.Parse((await TextAsync("SELECT CONVERT(NVARCHAR(40), RevisionId) FROM connectors.ConnectionSubmissionLinks WHERE SubmissionId = @S;", ("@S", submission.SubmissionId)))!);
            var view = await approvals.GetAsync(submission.SubmissionId, default);
            Assert.Equal(("CAN_APPROVE_OWN", true), (view.Approval!.ReasonCode, view.Approval.CanApprove));

            await approvals.ApproveAsync(submission.SubmissionId, view.RevisionRowVersion, EchoOf(view), default);

            Assert.Equal("Active", await TextAsync("SELECT Status FROM connectors.ConnectionRevisions WHERE RevisionId = @R;", ("@R", saved.RevisionId)));
            Assert.Equal("Approved", await TextAsync("SELECT Status FROM connectors.ProjectConnectionLinkRevisions WHERE RevisionId = @R;", ("@R", tied)));
            Assert.Equal(w.Maker.ToString(), (await TextAsync("SELECT CONVERT(NVARCHAR(40), DecidedBy) FROM connectors.ProjectConnectionLinkRevisions WHERE RevisionId = @R;", ("@R", tied)))!, ignoreCase: true);
            var approved = audit.Events.Where(e => e.Action == WizardAuditAction.Approved && e.SubmissionId == submission.SubmissionId).ToList();
            Assert.NotEmpty(approved);
            Assert.All(approved, e => Assert.Equal((WizardAuditOutcome.Granted, true), (e.Outcome, e.SelfApproved == true)));
            Assert.Contains(approved, e => e.LinkRevisionId == tied);
        });
    }

    /// <summary>A project the caller cannot reach is refused exactly like a project that does not exist (404 LINK_TARGET_NOT_FOUND, same message), and nothing is written (CLAUDE.md: unreachable equals missing).</summary>
    [Fact]
    public async Task FirstLink_UnreachableProject_IsTheSameRefusalAsAMissingOne()
    {
        var w = await NewWorldAsync(HeldTenant);
        var access = new ProjectConnectionLinkServiceTests.FakeAccess();
        access.Owner(w.Maker, w.ProjectA); // ProjectB exists but the maker does not reach it
        var audit = new RecordingWizardAudit();
        var maker = ActAsWizard(w.TenantId, w.Maker, MakerCodes, audit);
        var makerApprovals = ApprovalsFor(w.TenantId, w.Maker, MakerCodes, audit, LinkServiceFor(w.TenantId, w.Maker, access));
        var saved = await maker.Wizard.SaveDraftAsync(Save(), default);

        var unreachable = await Assert.ThrowsAsync<ProjectConnectionLinkException>(() => makerApprovals.SubmitAsync(saved.ConnectionId, default, new SubmissionLinkRequest(w.ProjectB, null, null, null)));
        var missing = await Assert.ThrowsAsync<ProjectConnectionLinkException>(() => makerApprovals.SubmitAsync(saved.ConnectionId, default, new SubmissionLinkRequest(Guid.NewGuid(), null, null, null)));

        Assert.Equal(("LINK_TARGET_NOT_FOUND", 404), (unreachable.Code, unreachable.Status));
        Assert.Equal((missing.Code, missing.Status, missing.Message), (unreachable.Code, unreachable.Status, unreachable.Message));
        Assert.Equal(0, await ScalarAsync("SELECT COUNT(*) FROM connectors.ConnectionSubmissions WHERE ConnectionId = @C;", ("@C", saved.ConnectionId)));
        Assert.Equal(0, await ScalarAsync("SELECT COUNT(*) FROM connectors.ProjectConnectionLinks WHERE ConnectionId = @C;", ("@C", saved.ConnectionId)));
    }
}
