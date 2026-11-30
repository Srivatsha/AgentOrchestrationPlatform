// File: ConnectionApprovalQueryTests.cs
// Proofs of the APPROVAL side of queries (build-project-connections-b, slice B3b) over the REAL approval service, the REAL SQL stores and the REAL triggers of the test database
// (AGENTPLATFORM_TEST_DATABASE), one tenant and fresh users per test. The Runner is not started: a test plays the Runner with plain SQL as the database owner where it must (completing a Connection Test or
// a query test job), because the Platform API's own SQL principal is denied those columns. Covered:
//   * SE-B11 owner change (2026-11-27): approving a submission that adds or changes a query is refused 409 WRITABLE_LOGIN_NOT_ALLOWED (audited Denied) when the newest write-rights result reports that the
//     login can change data (write, alter, execute, sysadmin), is unknown, or does not exist; allowed for a checked read-only login; a submission without query changes is unaffected; the newest result wins;
//     a query test on the Active revision counts only for the same login; the submission view carries writeRights and queryApprovalBlocked;
//   * SE-B10 at approval: a Draft forged by SQL (it got past the save check) is refused 400 OPERATION_KEY_REUSED and audited Denied, nothing is applied;
//   * SE-B09: the Granted approved record carries the query counts and keys and never SQL text;
//   * D7: the review view lists Relational operations in full, shows the SQL and reads-from only to connectors.manage and connectors.publish holders (SE-B14), decides "changed" by fingerprint and column set
//     (SE-B10), shows "test-run" by text and declaration hash (SE-B17), the columns a table gains with the number of links that picked it, and the tools pinned to a removed key (SE-B18).

using System.Text.Json;
using AgentPlatform.AgentCatalog.Application.Connectors;
using AgentPlatform.AgentCatalog.Application.Connectors.Data;
using AgentPlatform.AgentCatalog.Application.Connectors.Wizard;
using AgentPlatform.AgentCatalog.Domain.Exceptions;
using Xunit;
using static AgentPlatform.AgentCatalog.Tests.Integration.CatalogTestSupport;
using static AgentPlatform.AgentCatalog.Tests.Integration.ConnectionWizardSupport;
using static AgentPlatform.AgentCatalog.Tests.Integration.ConnectorFrameworkSupport;

namespace AgentPlatform.AgentCatalog.Tests.Integration;

/// <summary>Approval of queries: the read-only login rule, the key rule at approval, the audit counts and the approver's diff.</summary>
[Collection(SchemaMutatingCollection.Name)]
public sealed class ConnectionApprovalQueryTests : SettingsTenantTests
{
    private const string Code = "WRITABLE_LOGIN_NOT_ALLOWED";

    /// <summary>An Active connection with a saved (Draft) query, optionally with a Connection Test of the Draft revision, submitted by the maker.</summary>
    private static async Task<(Guid TenantId, DataActor Maker, DataActor Checker, DataActor Viewer, Guid Connection, SubmissionRecord Submission)> PendingQueryAsync(string? testWarnings, bool test = true)
    {
        var (tenant, maker, checker, viewer) = await DataSupport.NewTenantAsync(HeldTenant);
        var connection = await DataSupport.ActiveConnectionAsync(maker, checker);
        await maker.Data.SaveQueryAsync(connection, DataSupport.Query(), default);
        if (test)
        {
            await DataSupport.RecordTestAsync(maker, connection, testWarnings);
        }

        var submission = await maker.Rel.Approvals.SubmitAsync(connection, default);
        return (tenant, maker, checker, viewer, connection, submission);
    }

    /// <summary>Test helper: approve.</summary>
    private static async Task ApproveAsync(DataActor checker, SubmissionRecord submission)
    {
        var view = await checker.Rel.Approvals.GetAsync(submission.SubmissionId, default);
        await checker.Rel.Approvals.ApproveAsync(submission.SubmissionId, view.RevisionRowVersion, new ApprovalEcho(view.ManifestSha256, view.RevisionSha256), default);
    }

    /// <summary>Test helper: assert nothing applied.</summary>
    private static async Task AssertNothingAppliedAsync(Guid connection, SubmissionRecord submission)
    {
        Assert.Equal("Pending", await TextAsync("SELECT Status FROM connectors.ConnectionSubmissions WHERE SubmissionId = @S;", ("@S", submission.SubmissionId)));
        Assert.Equal("Draft", await TextAsync("SELECT Status FROM connectors.ConnectionRevisions WHERE RevisionId = @R;", ("@R", submission.RevisionId)));
        Assert.Equal("Draft", await TextAsync("SELECT Status FROM connectors.ConnectorDefinitionVersions WHERE DefinitionVersionId = @V;", ("@V", submission.DefinitionVersionId)));
        Assert.NotEqual(submission.RevisionId.ToString().ToUpperInvariant(), (await TextAsync("SELECT CONVERT(NVARCHAR(40), ActiveRevisionId) FROM connectors.Connections WHERE ConnectionId = @C;", ("@C", connection)))?.ToUpperInvariant());
    }

    // ------------------------------------------------------------------ SE-B11, owner change

    /// <summary>The owner's rule: a login that can change data (write, alter, execute or sysadmin) blocks approving a new query: 409 WRITABLE_LOGIN_NOT_ALLOWED with the fixed message, audited Denied, nothing applied; the view says so first.</summary>
    [Theory]
    [InlineData("LOGIN_CAN_WRITE")]
    [InlineData("LOGIN_CAN_ALTER")]
    [InlineData("LOGIN_CAN_EXECUTE")]
    [InlineData("LOGIN_IS_SYSADMIN")]
    [InlineData("LOGIN_CAN_REACH_OTHER_DATABASES,LOGIN_CAN_WRITE")]
    public async Task Approve_IsRefused_ForALoginThatCanChangeData(string warnings)
    {
        var (_, _, checker, _, connection, submission) = await PendingQueryAsync(warnings);

        var view = await checker.Rel.Approvals.GetAsync(submission.SubmissionId, default);
        var refused = await Assert.ThrowsAsync<AgentCatalogConflictException>(() => checker.Rel.Approvals.ApproveAsync(submission.SubmissionId, view.RevisionRowVersion, new ApprovalEcho(view.ManifestSha256, view.RevisionSha256), default));

        Assert.Equal(Code, refused.Code);
        Assert.Equal("This connection's login can change data. Ask your DBA for a read-only login, then check the login again.", refused.Message);
        Assert.True(view.QueryApprovalBlocked);
        Assert.Equal((Code, refused.Message), (view.QueryApprovalBlockedCode, view.QueryApprovalBlockedMessage));
        Assert.Equal((true, true), (view.WriteRights!.Checked, view.WriteRights.LoginCanWrite));
        Assert.Contains(checker.WizardAudit!.Events, e => e.Action == WizardAuditAction.Approved && e.Outcome == WizardAuditOutcome.Denied && e.ReasonCode == Code && e.SubmissionId == submission.SubmissionId);
        Assert.DoesNotContain(checker.WizardAudit.Events, e => e.Action == WizardAuditAction.Approved && e.Outcome == WizardAuditOutcome.Granted && e.SubmissionId == submission.SubmissionId);
        await AssertNothingAppliedAsync(connection, submission);
    }

    /// <summary>A login that was never checked blocks approving a new query the same way: no result exists.</summary>
    [Fact]
    public async Task Approve_IsRefused_ForAnUncheckedLogin()
    {
        var (_, _, checker, _, connection, submission) = await PendingQueryAsync(null, test: false);

        var view = await checker.Rel.Approvals.GetAsync(submission.SubmissionId, default);
        var refused = await Assert.ThrowsAsync<AgentCatalogConflictException>(() => checker.Rel.Approvals.ApproveAsync(submission.SubmissionId, view.RevisionRowVersion, new ApprovalEcho(view.ManifestSha256, view.RevisionSha256), default));

        Assert.Equal(Code, refused.Code);
        Assert.Null(view.WriteRights);
        Assert.True(view.QueryApprovalBlocked);
        Assert.Contains(checker.WizardAudit!.Events, e => e.Outcome == WizardAuditOutcome.Denied && e.ReasonCode == Code);
        await AssertNothingAppliedAsync(connection, submission);
    }

    /// <summary>A Test whose write-rights probe did not answer (the Runner marks it LOGIN_RIGHTS_UNKNOWN) is NOT a read-only check: the login is unknown, so approval is refused and the view says it was not checked.</summary>
    [Fact]
    public async Task Approve_IsRefused_WhenTheProbeDidNotAnswer()
    {
        var (_, _, checker, _, connection, submission) = await PendingQueryAsync("LOGIN_RIGHTS_UNKNOWN");

        var view = await checker.Rel.Approvals.GetAsync(submission.SubmissionId, default);
        var refused = await Assert.ThrowsAsync<AgentCatalogConflictException>(() => checker.Rel.Approvals.ApproveAsync(submission.SubmissionId, view.RevisionRowVersion, new ApprovalEcho(view.ManifestSha256, view.RevisionSha256), default));

        Assert.Equal(Code, refused.Code);
        Assert.Equal((false, false), (view.WriteRights!.Checked, view.WriteRights.LoginCanWrite));
        Assert.True(view.QueryApprovalBlocked);
        await AssertNothingAppliedAsync(connection, submission);
    }

    /// <summary>A checked read-only login (no warning, or only the other-databases note) needs nothing more: approval publishes the version and activates the revision; the view is not blocked.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("LOGIN_CAN_REACH_OTHER_DATABASES")]
    public async Task Approve_IsAllowed_ForACheckedReadOnlyLogin(string? warnings)
    {
        var (_, _, checker, _, connection, submission) = await PendingQueryAsync(warnings);

        var view = await checker.Rel.Approvals.GetAsync(submission.SubmissionId, default);
        await checker.Rel.Approvals.ApproveAsync(submission.SubmissionId, view.RevisionRowVersion, new ApprovalEcho(view.ManifestSha256, view.RevisionSha256), default);

        Assert.False(view.QueryApprovalBlocked);
        Assert.Null(view.QueryApprovalBlockedCode);
        Assert.Equal((true, false), (view.WriteRights!.Checked, view.WriteRights.LoginCanWrite));
        Assert.Equal("Published", await TextAsync("SELECT Status FROM connectors.ConnectorDefinitionVersions WHERE DefinitionVersionId = @V;", ("@V", submission.DefinitionVersionId)));
        Assert.Equal("Active", await TextAsync("SELECT Status FROM connectors.ConnectionRevisions WHERE RevisionId = @R;", ("@R", submission.RevisionId)));
        Assert.Equal(submission.RevisionId.ToString().ToUpperInvariant(), (await TextAsync("SELECT CONVERT(NVARCHAR(40), ActiveRevisionId) FROM connectors.Connections WHERE ConnectionId = @C;", ("@C", connection)))?.ToUpperInvariant());
    }

    /// <summary>The NEWEST result counts: a read-only check followed by a write-capable one refuses; a write-capable one followed by a read-only one allows.</summary>
    [Fact]
    public async Task TheNewestResultWins()
    {
        var (_, maker, checker, _, _, submission) = await PendingQueryAsync(null);
        await DataSupport.RecordTestAsync(maker, submission.ConnectionId, "LOGIN_CAN_WRITE");
        await Assert.ThrowsAsync<AgentCatalogConflictException>(() => ApproveAsync(checker, submission));

        await DataSupport.RecordTestAsync(maker, submission.ConnectionId, null);
        await ApproveAsync(checker, submission);

        Assert.Equal("Approved", await TextAsync("SELECT Status FROM connectors.ConnectionSubmissions WHERE SubmissionId = @S;", ("@S", submission.SubmissionId)));
    }

    /// <summary>A submission without query changes (a table is added) is unaffected by the rule: no Test is needed. Removing a query is not an added or changed query either.</summary>
    [Fact]
    public async Task ASubmissionWithoutQueryChanges_IsUnaffected()
    {
        var (tenant, maker, checker, _) = await DataSupport.NewTenantAsync(HeldTenant);
        var connection = await DataSupport.ActiveConnectionAsync(maker, checker);
        var job = await DataSupport.DiscoverAsync(maker, connection, DataSupport.ClashProposal);
        await maker.Data.AddTablesAsync(connection, new AddTablesRequest(job, new[] { "read_vendors" }), default);
        await DataSupport.ApproveAsync(maker, checker, connection, readOnlyCheck: false);
        Assert.Equal(2, DataSupport.Keys(await DataSupport.PublishedManifestAsync(connection)).Length);

        await maker.Data.SaveQueryAsync(connection, DataSupport.Query(), default);
        await DataSupport.ApproveAsync(maker, checker, connection); // a clean Test first: the query is new
        await maker.Data.RemoveItemAsync(connection, "vendor_by_id", default);
        await DataSupport.ApproveAsync(maker, checker, connection, readOnlyCheck: false); // only a removal: no check needed

        Assert.Equal(new[] { "read_orders", "read_vendors" }, DataSupport.Keys(await DataSupport.PublishedManifestAsync(connection)));
        Assert.NotEqual(Guid.Empty, tenant);
    }

    // ------------------------------------------------------------------ SE-B11, query tests as evidence

    /// <summary>Test helper: test request.</summary>
    private static QueryTestRequest TestRequest(string sql = DataSupport.VendorQuery, string type = "integer", bool required = true) =>
        new(sql, new[] { new QueryParameterInput("id", type, required) }, new Dictionary<string, JsonElement> { ["id"] = JsonDocument.Parse(type == "integer" ? "5" : "\"5\"").RootElement.Clone() }, null);

    /// <summary>Plays the Runner for a query test: claimed, Completed with the outcome, and the result document stored with its purge time (plain SQL as the database owner).</summary>
    private static async Task CompleteQueryTestAsync(Guid jobId, string resultJson, string outcome = "OK", int purgeAfterMinutes = 15)
    {
        await ExecAsync("UPDATE connectors.RelationalIntrospectionJobs SET Status = N'Running', ClaimedAt = SYSUTCDATETIME(), ClaimedBy = N'test' WHERE JobId = @J;", ("@J", jobId));
        await ExecAsync("UPDATE connectors.RelationalIntrospectionJobs SET Status = N'Completed', CompletedAt = SYSUTCDATETIME(), OutcomeCode = @O, ElapsedMs = 12 WHERE JobId = @J;", ("@J", jobId), ("@O", outcome));
        await ExecAsync(
            "UPDATE connectors.RelationalQueryTestPayloads SET SampleValuesJson = NULL, ResultJson = @R, ResultPurgeAfter = DATEADD(MINUTE, @M, SYSUTCDATETIME()) WHERE JobId = @J;",
            ("@J", jobId), ("@R", resultJson), ("@M", purgeAfterMinutes));
    }

    /// <summary>Test helper: result.</summary>
    private static string Result(bool isChecked, string warnings = "", bool canWrite = false) =>
        "{\"version\":1,\"outcomeCode\":\"OK\",\"message\":null,\"elapsedMs\":12,\"columns\":[{\"name\":\"VendorId\",\"sqlType\":\"int\",\"readable\":true}],\"columnsTruncated\":false,\"rows\":[[\"1\"]],\"rowCount\":1,"
        + "\"truncated\":false,\"cellsTruncated\":false,\"writeRights\":{\"checked\":" + (isChecked ? "true" : "false") + ",\"warnings\":[" + warnings + "],\"loginCanWrite\":" + (canWrite ? "true" : "false") + "}}";

    /// <summary>A query test on the ACTIVE revision counts as evidence when the Draft revision has the SAME login and server: a checked read-only result allows approval; a result that reports write rights refuses; an unchecked one refuses.</summary>
    [Theory]
    [InlineData(true, "", false, true)]
    [InlineData(true, "\"LOGIN_CAN_EXECUTE\"", true, false)]
    [InlineData(false, "", false, false)]
    public async Task AQueryTestOnTheActiveRevision_CountsForTheSameLogin(bool isChecked, string warnings, bool canWrite, bool allowed)
    {
        var (_, maker, checker, _, connection, submission) = await PendingQueryAsync(null, test: false);
        var accepted = await maker.Tests.RequestAsync(connection, TestRequest(), default);
        await CompleteQueryTestAsync(accepted.JobId, Result(isChecked, warnings, canWrite));

        if (allowed)
        {
            await ApproveAsync(checker, submission);
            Assert.Equal("Approved", await TextAsync("SELECT Status FROM connectors.ConnectionSubmissions WHERE SubmissionId = @S;", ("@S", submission.SubmissionId)));
        }
        else
        {
            var refused = await Assert.ThrowsAsync<AgentCatalogConflictException>(() => ApproveAsync(checker, submission));
            Assert.Equal(Code, refused.Code);
        }
    }

    /// <summary>A query test on the Active revision is NOT evidence about a Draft revision that names another server or database: that login was never checked, so approval is refused.</summary>
    [Fact]
    public async Task AQueryTestOnTheActiveRevision_IsNotEvidenceForAnotherLogin()
    {
        var (_, maker, checker, _, connection, _) = await PendingQueryAsync(null, test: false);
        var accepted = await maker.Tests.RequestAsync(connection, TestRequest(), default);
        await CompleteQueryTestAsync(accepted.JobId, Result(true));
        await ExecAsync(
            @"UPDATE d SET DatabaseName = N'OtherDatabase' FROM connectors.RelationalConnectionDetails d INNER JOIN connectors.ConnectionRevisions r ON r.RevisionId = d.RevisionId
              WHERE r.ConnectionId = @C AND r.Status = N'Draft';", ("@C", connection));
        var refreshed = await maker.Rel.Approvals.SubmitAsync(connection, default); // the SQL change superseded the first submission

        var refused = await Assert.ThrowsAsync<AgentCatalogConflictException>(() => ApproveAsync(checker, refreshed));

        Assert.Equal(Code, refused.Code);
    }

    // ------------------------------------------------------------------ SE-B11, evidence bound to the tested target (revision cycle 1)

    /// <summary>Approves and expects the owner-rule refusal, audited Denied for that submission.</summary>
    /// <param name="checker">The approver.</param>
    /// <param name="submission">The submission.</param>
    private static async Task AssertRefusedAsync(DataActor checker, SubmissionRecord submission)
    {
        var refused = await Assert.ThrowsAsync<AgentCatalogConflictException>(() => ApproveAsync(checker, submission));
        Assert.Equal(Code, refused.Code);
        Assert.Contains(checker.WizardAudit!.Events, e => e.Action == WizardAuditAction.Approved && e.Outcome == WizardAuditOutcome.Denied && e.ReasonCode == Code && e.SubmissionId == submission.SubmissionId);
        Assert.DoesNotContain(checker.WizardAudit.Events, e => e.Action == WizardAuditAction.Approved && e.Outcome == WizardAuditOutcome.Granted && e.SubmissionId == submission.SubmissionId);
    }

    /// <summary>The connection's current name (the wizard save repeats it).</summary>
    /// <param name="maker">The caller.</param>
    /// <param name="connection">The connection.</param>
    /// <returns>The name.</returns>
    private static async Task<string> NameOfAsync(DataActor maker, Guid connection) => (await maker.Rel.Connections.GetAsync(connection, default)).Connection.Name;

    /// <summary>Switches the Draft's credential pair through the wizard save (the Draft revision is edited in place).</summary>
    /// <param name="maker">The caller.</param>
    /// <param name="connection">The connection.</param>
    /// <remarks>Steps: register the scope for the tenant (the platform list holds only db-read), then save the wizard form with the other scope name and the connection's current manifest (the Draft's, else the published one), so the queries stay.</remarks>
    private static async Task SwitchPairThroughTheWizardAsync(DataActor maker, Guid connection)
    {
        await RegisterWriterScopeAsync(maker);
        var manifest = await DataSupport.DraftManifestAsync(connection) ?? await DataSupport.PublishedManifestAsync(connection);
        await maker.Rel.Wizard.SaveDraftAsync(
            RelationalWizardSupport.Save(connectionId: connection, name: await NameOfAsync(maker, connection), scope: "db-writer") with { ManifestJson = manifest }, default);
    }

    /// <summary>Registers the scope name "db-writer" for the caller's tenant (the platform list holds only db-read); idempotent.</summary>
    /// <param name="maker">The caller.</param>
    private static Task RegisterWriterScopeAsync(DataActor maker) => ExecAsync(
        "IF NOT EXISTS (SELECT 1 FROM security.TenantCredentialScopes WHERE TenantId = @T AND TargetType = N'Relational' AND ScopeName = N'db-writer') INSERT INTO security.TenantCredentialScopes (TenantId, TargetType, ScopeName, CreatedBy) VALUES (@T, N'Relational', N'db-writer', @U);",
        ("@T", maker.TenantId), ("@U", maker.UserId));

    /// <summary>SE-B11 (blocking finding): a clean Test of the read-only pair is no evidence once the wizard switches the Draft to another pair: the new query is refused, audited Denied, nothing applied.</summary>
    [Fact]
    public async Task ACleanTest_IsNotEvidence_AfterTheWizardSwitchesThePair()
    {
        var (_, maker, checker, _, connection, _) = await PendingQueryAsync(null);
        await SwitchPairThroughTheWizardAsync(maker, connection);
        var refreshed = await maker.Rel.Approvals.SubmitAsync(connection, default);

        var view = await checker.Rel.Approvals.GetAsync(refreshed.SubmissionId, default);
        Assert.True(view.QueryApprovalBlocked);
        Assert.Null(view.WriteRights);
        await AssertRefusedAsync(checker, refreshed);
        await AssertNothingAppliedAsync(connection, refreshed);
    }

    /// <summary>SE-B11 (case): a query test on the Active revision is NOT evidence for a Draft whose scope name differs only by letter case (the target hash is case-sensitive, so the pair comparison is too).</summary>
    [Fact]
    public async Task AQueryTestOnTheActiveRevision_IsNotEvidenceForACaseVariantScope()
    {
        var (_, maker, checker, _, connection, _) = await PendingQueryAsync(null, test: false);
        var accepted = await maker.Tests.RequestAsync(connection, TestRequest(), default);
        await CompleteQueryTestAsync(accepted.JobId, Result(true));
        await ExecAsync("UPDATE connectors.ConnectionRevisions SET CredentialScopeName = UPPER(CredentialScopeName) WHERE ConnectionId = @C AND Status = N'Draft';", ("@C", connection));
        var refreshed = await maker.Rel.Approvals.SubmitAsync(connection, default);

        var refused = await Assert.ThrowsAsync<AgentCatalogConflictException>(() => ApproveAsync(checker, refreshed));

        Assert.Equal(Code, refused.Code);
    }

    /// <summary>SE-B11: the same through the details route when the server or the database is changed after the Test.</summary>
    [Theory]
    [InlineData("server")]
    [InlineData("database")]
    public async Task ACleanTest_IsNotEvidence_AfterTheDetailsRouteChangesTheDestination(string what)
    {
        var (_, maker, checker, _, connection, _) = await PendingQueryAsync(null);
        var input = what == "server"
            ? RelationalWizardSupport.Details(server: "db2.example.test")
            : new RelationalDetailsInput(RelationalWizardSupport.Server, 1433, "OtherDatabase", "Mandatory", false, true, null, null);
        await maker.Rel.Relational.PutDraftDetailsAsync(connection, input, default);
        var refreshed = await maker.Rel.Approvals.SubmitAsync(connection, default);

        await AssertRefusedAsync(checker, refreshed);
    }

    /// <summary>SE-B11: the same through the legacy connection route (a Draft revision saved with another credential pair).</summary>
    [Fact]
    public async Task ACleanTest_IsNotEvidence_AfterTheLegacyRouteSwitchesThePair()
    {
        var (_, maker, checker, _, connection, _) = await PendingQueryAsync(null);
        await RegisterWriterScopeAsync(maker);
        var draft = (await maker.Rel.Connections.GetAsync(connection, default)).Revisions.Single(r => r.Status == "Draft");
        // The service refuses a relational connection on this route (it has its own wizard), so the store behind it is called directly: the store is the layer that edits the Draft in place.
        await new AgentPlatform.AgentCatalog.Infrastructure.Persistence.SqlConnectionStore(ConnectionString).SaveDraftRevisionAsync(
            maker.TenantId, connection, maker.UserId, new ConnectionRevisionContent(draft.BaseUrl, draft.ParametersJson, draft.CredentialTargetType, "db-writer", draft.MaxRecordsPerCall), default);
        var refreshed = await maker.Rel.Approvals.SubmitAsync(connection, default);

        await AssertRefusedAsync(checker, refreshed);
    }

    /// <summary>SE-B11: a Test re-run AFTER the change, clean, is evidence for the new pair: approval succeeds.</summary>
    [Fact]
    public async Task ATestRerunAfterTheChange_IsEvidenceForTheNewPair()
    {
        var (_, maker, checker, _, connection, _) = await PendingQueryAsync(null);
        await SwitchPairThroughTheWizardAsync(maker, connection);
        await DataSupport.RecordTestAsync(maker, connection, null);
        var refreshed = await maker.Rel.Approvals.SubmitAsync(connection, default);

        await ApproveAsync(checker, refreshed);

        Assert.Equal("Approved", await TextAsync("SELECT Status FROM connectors.ConnectionSubmissions WHERE SubmissionId = @S;", ("@S", refreshed.SubmissionId)));
    }

    /// <summary>SE-B11: a Test row with no target hash (every job from before migration 0073, or a test the Runner could not pin) is never evidence, even though it is clean.</summary>
    [Fact]
    public async Task ATestWithNoTargetHash_IsNotEvidence()
    {
        var (_, maker, checker, _) = await DataSupport.NewTenantAsync(HeldTenant);
        var connection = await DataSupport.ActiveConnectionAsync(maker, checker);
        await maker.Data.SaveQueryAsync(connection, DataSupport.Query(), default);
        await DataSupport.RecordTestAsync(maker, connection, null, bindTarget: false);
        var submission = await maker.Rel.Approvals.SubmitAsync(connection, default);

        var view = await checker.Rel.Approvals.GetAsync(submission.SubmissionId, default);
        Assert.Null(view.WriteRights);
        Assert.True(view.QueryApprovalBlocked);
        await AssertRefusedAsync(checker, submission);
    }

    /// <summary>E1 (owner rule, fail-closed): a pair swap with UNCHANGED queries is refused when the new login was never checked, and allowed once a clean Test of the new pair exists.</summary>
    [Fact]
    public async Task ALoginSwap_WithUnchangedQueries_IsRefusedUntilTheNewLoginIsChecked()
    {
        var (_, maker, checker, _) = await DataSupport.NewTenantAsync(HeldTenant);
        var connection = await DataSupport.ActiveConnectionAsync(maker, checker);
        await maker.Data.SaveQueryAsync(connection, DataSupport.Query(), default);
        await DataSupport.ApproveAsync(maker, checker, connection); // the query is published with a read-only login
        await SwitchPairThroughTheWizardAsync(maker, connection);
        var swap = await maker.Rel.Approvals.SubmitAsync(connection, default);

        var view = await checker.Rel.Approvals.GetAsync(swap.SubmissionId, default);
        Assert.Empty(view.QueriesAdded!);
        Assert.True(view.QueryApprovalBlocked);
        await AssertRefusedAsync(checker, swap);

        await DataSupport.RecordTestAsync(maker, connection, "LOGIN_CAN_WRITE"); // checked, and the new login can write: still refused
        await AssertRefusedAsync(checker, swap); // a Test changes no revision content, so the same submission is still the one waiting

        await DataSupport.RecordTestAsync(maker, connection, null);
        await ApproveAsync(checker, swap);
        Assert.Equal("Approved", await TextAsync("SELECT Status FROM connectors.ConnectionSubmissions WHERE SubmissionId = @S;", ("@S", swap.SubmissionId)));
    }

    /// <summary>E1: with queries published and NO change of login or destination, a submission is unaffected by the rule (a table is added, no Test needed).</summary>
    [Fact]
    public async Task UnchangedQueries_WithNoLoginChange_AreUnaffected()
    {
        var (_, maker, checker, _) = await DataSupport.NewTenantAsync(HeldTenant);
        var connection = await DataSupport.ActiveConnectionAsync(maker, checker);
        await maker.Data.SaveQueryAsync(connection, DataSupport.Query(), default);
        await DataSupport.ApproveAsync(maker, checker, connection);
        var job = await DataSupport.DiscoverAsync(maker, connection, DataSupport.ClashProposal);
        await maker.Data.AddTablesAsync(connection, new AddTablesRequest(job, new[] { "read_vendors" }), default);

        await DataSupport.ApproveAsync(maker, checker, connection, readOnlyCheck: false);

        Assert.Contains("read_vendors", DataSupport.Keys(await DataSupport.PublishedManifestAsync(connection)));
    }

    // ------------------------------------------------------------------ SE-B10 at approval

    /// <summary>D5 at approval: a Draft forged by SQL so that a published key reads other SQL is refused 400 OPERATION_KEY_REUSED (audited Denied) and nothing is applied, even with a read-only check.</summary>
    [Fact]
    public async Task Approve_RefusesAForgedDraft_ThatChangesAPublishedKey()
    {
        var (_, maker, checker, _) = await DataSupport.NewTenantAsync(HeldTenant);
        var connection = await DataSupport.ActiveConnectionAsync(maker, checker);
        await maker.Data.SaveQueryAsync(connection, DataSupport.Query(), default);
        await DataSupport.ApproveAsync(maker, checker, connection); // vendor_by_id is now published
        await maker.Data.SaveQueryAsync(connection, DataSupport.Query(name: "Another one"), default);
        await ExecAsync(
            @"UPDATE v SET ManifestJson = REPLACE(ManifestJson, N'VendorId = @id', N'VendorId <> @id') FROM connectors.ConnectorDefinitionVersions v
              INNER JOIN connectors.Connections c ON c.DefinitionId = v.DefinitionId WHERE c.ConnectionId = @C AND v.Status = N'Draft';", ("@C", connection));
        await DataSupport.RecordTestAsync(maker, connection, null);
        var submission = await maker.Rel.Approvals.SubmitAsync(connection, default);

        var view = await checker.Rel.Approvals.GetAsync(submission.SubmissionId, default);
        var refused = await Assert.ThrowsAsync<AgentCatalogValidationException>(() => checker.Rel.Approvals.ApproveAsync(submission.SubmissionId, view.RevisionRowVersion, new ApprovalEcho(view.ManifestSha256, view.RevisionSha256), default));

        Assert.Equal("OPERATION_KEY_REUSED", refused.Code);
        Assert.Contains(refused.Details!, d => d.Path.Contains("vendor_by_id", StringComparison.Ordinal));
        Assert.Contains(checker.WizardAudit!.Events, e => e.Action == WizardAuditAction.Approved && e.Outcome == WizardAuditOutcome.Denied && e.ReasonCode == "OPERATION_KEY_REUSED");
        Assert.DoesNotContain(checker.WizardAudit.Events, e => e.Action == WizardAuditAction.Approved && e.Outcome == WizardAuditOutcome.Granted && e.SubmissionId == submission.SubmissionId);
        await AssertNothingAppliedAsync(connection, submission);
    }

    // ------------------------------------------------------------------ SE-B09

    /// <summary>The Granted approved record carries the counts and the keys of the queries and tables the approval adds and removes, and never SQL text.</summary>
    [Fact]
    public async Task TheApprovedAuditRecord_CarriesQueryCountsAndKeys_NeverSql()
    {
        var (_, maker, checker, _, connection, submission) = await PendingQueryAsync(null);
        var job = await DataSupport.DiscoverAsync(maker, connection, DataSupport.ClashProposal);
        await maker.Data.AddTablesAsync(connection, new AddTablesRequest(job, new[] { "read_vendors" }), default); // supersedes the first submission
        submission = await maker.Rel.Approvals.SubmitAsync(connection, default);

        await ApproveAsync(checker, submission);

        var granted = Assert.Single(checker.WizardAudit!.Events, e => e.Action == WizardAuditAction.Approved && e.Outcome == WizardAuditOutcome.Granted && e.SubmissionId == submission.SubmissionId);
        Assert.Equal((1, 0, 1, "vendor_by_id", (string?)null), (granted.QueriesAdded, granted.QueriesRemoved, granted.ItemsAdded, granted.QueryKeysAdded, granted.QueryKeysRemoved));
        Assert.DoesNotContain("SELECT", granted.ToString(), StringComparison.OrdinalIgnoreCase);

        await maker.Data.RemoveItemAsync(connection, "vendor_by_id", default);
        var removal = await maker.Rel.Approvals.SubmitAsync(connection, default);
        await ApproveAsync(checker, removal);
        var removed = Assert.Single(checker.WizardAudit.Events, e => e.Outcome == WizardAuditOutcome.Granted && e.SubmissionId == removal.SubmissionId);
        Assert.Equal((0, 1, 0, (string?)null, "vendor_by_id"), (removed.QueriesAdded, removed.QueriesRemoved, removed.ItemsAdded, removed.QueryKeysAdded, removed.QueryKeysRemoved));
    }

    // ------------------------------------------------------------------ D7

    /// <summary>D7 and SE-B14: the view lists each Relational operation in full; the SQL and the reads-from names reach only connectors.manage and connectors.publish holders; inputs, columns and labels reach every viewer.</summary>
    [Fact]
    public async Task TheView_ListsOperationsInFull_AndHidesSqlFromViewers()
    {
        var (_, maker, checker, viewer, _, submission) = await PendingQueryAsync(null);

        var asMaker = await maker.Rel.Approvals.GetAsync(submission.SubmissionId, default);
        var asChecker = await checker.Rel.Approvals.GetAsync(submission.SubmissionId, default);
        var asViewer = await viewer.Rel.Approvals.GetAsync(submission.SubmissionId, default);

        foreach (var view in new[] { asMaker, asChecker })
        {
            var query = view.Definition.Operations.Single(o => o.Key == "vendor_by_id");
            Assert.Equal(("added", "approvedQuery", "Query", "Vendor by id"), (query.Change, query.Kind, query.KindLabel, query.DisplayName));
            Assert.Equal(DataSupport.VendorQuery, query.Sql);
            Assert.Equal(new[] { "dbo.Vendors" }, query.ReadsFrom);
            Assert.Null(query.TestedAt);
        }

        var hidden = asViewer.Definition.Operations.Single(o => o.Key == "vendor_by_id");
        Assert.Null(hidden.Sql);
        Assert.Null(hidden.ReadsFrom);
        Assert.Equal(new[] { "id" }, hidden.Parameters!.Select(p => p.Name).ToArray());
        Assert.Equal(("integer", true), (hidden.Parameters![0].Type, hidden.Parameters[0].Required));
        Assert.Equal(new[] { "VendorId", "Name" }, hidden.Columns!.Select(c => c.Name).ToArray());
        var table = asChecker.Definition.Operations.Single(o => o.Key == "read_orders");
        Assert.Equal(("unchanged", "readTable", "dbo.Orders", "Table or view"), (table.Change, table.Kind, table.SchemaObject, table.KindLabel));
        Assert.Equal(new[] { "dbo.Orders" }, table.ReadsFrom);
        Assert.Null(asViewer.Definition.Operations.Single(o => o.Key == "read_orders").ReadsFrom);
        Assert.Equal(new[] { "vendor_by_id" }, asChecker.QueriesAdded);
        Assert.Empty(asChecker.QueriesRemoved!);
    }

    /// <summary>SE-B17: "test-run" matches the exact SQL text AND the declared inputs; a test with other declarations, or other text, does not count; a matching Completed OK test sets testedAt.</summary>
    [Fact]
    public async Task TestedAt_MatchesTheTextAndTheDeclarations()
    {
        var (_, maker, checker, _, connection, submission) = await PendingQueryAsync(null);

        var other = await maker.Tests.RequestAsync(connection, TestRequest(type: "string"), default); // same text, other declarations
        await CompleteQueryTestAsync(other.JobId, Result(true));
        var differentText = await maker.Tests.RequestAsync(connection, TestRequest(sql: DataSupport.VendorQuery + " AND Name IS NOT NULL"), default);
        await CompleteQueryTestAsync(differentText.JobId, Result(true));
        var failed = await maker.Tests.RequestAsync(connection, TestRequest(), default); // right text and declarations, but the test did not succeed
        await CompleteQueryTestAsync(failed.JobId, Result(true), outcome: "DB_OBJECT_NOT_FOUND");
        Assert.Null((await checker.Rel.Approvals.GetAsync(submission.SubmissionId, default)).Definition.Operations.Single(o => o.Key == "vendor_by_id").TestedAt);

        var match = await maker.Tests.RequestAsync(connection, TestRequest(), default);
        await CompleteQueryTestAsync(match.JobId, Result(true));

        var testedAt = (await checker.Rel.Approvals.GetAsync(submission.SubmissionId, default)).Definition.Operations.Single(o => o.Key == "vendor_by_id").TestedAt;
        Assert.NotNull(testedAt);
        Assert.True(testedAt > DateTime.UtcNow.AddMinutes(-5));
    }

    /// <summary>SE-B10: "changed" follows the content fingerprint, not method and path: a changed limit (forged into the Draft) shows as changed.</summary>
    [Fact]
    public async Task Changed_FollowsTheFingerprint()
    {
        var (_, maker, checker, _) = await DataSupport.NewTenantAsync(HeldTenant);
        var connection = await DataSupport.ActiveConnectionAsync(maker, checker);
        await maker.Data.SaveQueryAsync(connection, DataSupport.Query(), default);
        await ExecAsync(
            @"UPDATE v SET ManifestJson = REPLACE(ManifestJson, N'""keyColumns"":[""OrderId""]', N'""keyColumns"":[""OrderId""],""limit"":5') FROM connectors.ConnectorDefinitionVersions v
              INNER JOIN connectors.Connections c ON c.DefinitionId = v.DefinitionId WHERE c.ConnectionId = @C AND v.Status = N'Draft';", ("@C", connection));
        Assert.Contains("\"limit\":5", await DataSupport.DraftManifestAsync(connection) ?? string.Empty, StringComparison.Ordinal);
        var submission = await maker.Rel.Approvals.SubmitAsync(connection, default);

        var view = await checker.Rel.Approvals.GetAsync(submission.SubmissionId, default);

        Assert.Equal("changed", view.Definition.Operations.Single(o => o.Key == "read_orders").Change);
        Assert.Equal("changed", view.Definition.Kind);
    }

    /// <summary>SE-B10: a table that gains a column under its key shows as changed with the added column and the number of live links that picked the key (Pending or Approved, Selected); a link that takes everything is not counted.</summary>
    [Fact]
    public async Task ColumnsAdded_ShowTheLinkCount()
    {
        var (tenant, maker, checker, _) = await DataSupport.NewTenantAsync(HeldTenant);
        var connection = await DataSupport.ActiveConnectionAsync(maker, checker);
        var projectA = await CreateProjectAsync(tenant, maker.UserId);
        var projectB = await CreateProjectAsync(tenant, maker.UserId);
        var projectC = await CreateProjectAsync(tenant, maker.UserId);
        var world = new LinkWorld(tenant, maker.UserId, checker.UserId, projectA, projectB);
        var selected = await ProjectLinkTestSupport.NewLinkAsync(world, connection, projectA);
        var pending = await ProjectLinkTestSupport.NewPendingRevisionAsync(world, selected, dataScope: "Selected");
        await ExecAsync("INSERT INTO connectors.ProjectConnectionLinkOperations (RevisionId, TenantId, OperationKey) VALUES (@R, @T, N'read_orders');", ("@R", pending), ("@T", tenant));
        var everything = await ProjectLinkTestSupport.NewLinkAsync(world, connection, projectB);
        await ProjectLinkTestSupport.NewPendingRevisionAsync(world, everything, dataScope: "All");
        Assert.NotEqual(Guid.Empty, projectC);
        await maker.Data.SaveQueryAsync(connection, DataSupport.Query(), default);
        await ExecAsync(
            @"UPDATE v SET ManifestJson = REPLACE(ManifestJson, N'{""name"":""OrderId"",""type"":""int""}', N'{""name"":""OrderId"",""type"":""int""},{""name"":""Extra"",""type"":""int""}') FROM connectors.ConnectorDefinitionVersions v
              INNER JOIN connectors.Connections c ON c.DefinitionId = v.DefinitionId WHERE c.ConnectionId = @C AND v.Status = N'Draft';", ("@C", connection));
        Assert.Contains("Extra", await DataSupport.DraftManifestAsync(connection) ?? string.Empty, StringComparison.Ordinal);
        var submission = await maker.Rel.Approvals.SubmitAsync(connection, default);

        var view = await checker.Rel.Approvals.GetAsync(submission.SubmissionId, default);

        var row = view.Definition.Operations.Single(o => o.Key == "read_orders");
        Assert.Equal("changed", row.Change);
        Assert.Equal(new[] { "Extra" }, row.ColumnsAdded!.Columns);
        Assert.Equal(1, row.ColumnsAdded.LinkCount);
    }

    /// <summary>SE-B18: the view of a removal lists the published tools pinned to the removed key (name and version): they keep running after approval.</summary>
    [Fact]
    public async Task ARemoval_ListsTheToolsPinnedToTheKey()
    {
        var (tenant, maker, checker, _) = await DataSupport.NewTenantAsync(HeldTenant);
        var connection = await DataSupport.ActiveConnectionAsync(maker, checker);
        await maker.Data.SaveQueryAsync(connection, DataSupport.Query(), default);
        await DataSupport.ApproveAsync(maker, checker, connection);
        var definitionVersion = Guid.Parse((await TextAsync(
            @"SELECT TOP (1) CONVERT(NVARCHAR(40), v.DefinitionVersionId) FROM connectors.ConnectorDefinitionVersions v INNER JOIN connectors.Connections c ON c.DefinitionId = v.DefinitionId
              WHERE c.ConnectionId = @C AND v.Status = N'Published' ORDER BY v.VersionNumber DESC;", ("@C", connection)))!);
        var tool = await NewToolAsync(tenant);
        var version = await InsertToolVersionAsync(tool, maker.UserId, definitionVersion, connection, "vendor_by_id", "definition");
        var toolName = await TextAsync("SELECT Name FROM agents.Tools WHERE ToolId = @T;", ("@T", tool));
        await ExecAsync(
            "UPDATE agents.ToolVersions SET Status = N'Published', PublishedAt = SYSUTCDATETIME(), PublishedBy = @U, CapturedToolName = @N, CapturedToolDescription = N'a tool' WHERE ToolVersionId = @V;",
            ("@U", checker.UserId), ("@V", version), ("@N", toolName));
        var unrelated = await NewToolAsync(tenant);
        await InsertToolVersionAsync(unrelated, maker.UserId, definitionVersion, connection, "read_orders", "definition");

        await maker.Data.RemoveItemAsync(connection, "vendor_by_id", default);
        var submission = await maker.Rel.Approvals.SubmitAsync(connection, default);
        var view = await checker.Rel.Approvals.GetAsync(submission.SubmissionId, default);

        var removed = view.Definition.Operations.Single(o => o.Key == "vendor_by_id");
        Assert.Equal("removed", removed.Change);
        Assert.Equal((toolName, 1), (removed.PinnedTools!.Single().Name, removed.PinnedTools!.Single().Version));
        Assert.Equal(new[] { "vendor_by_id" }, view.QueriesRemoved);
        Assert.False(view.QueryApprovalBlocked); // a removal needs no read-only check
    }
}
