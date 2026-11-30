// File: ProjectLinkApprovalNotesTests.cs
// [DB] build-project-connections D9 SE-P07 and SE-P16 in the CONNECTION approval view (the submission the approver reads): when the submitted revision changes the connection's login pair,
// the credential line says how many live project links use the current login and will stop until re-linked (a removed link does not count; a revision that keeps the pair says nothing);
// and when the submitted pair is a login added for a project the line says "Project login of <project>". The real wizard, approval service and SQL stores are used; only the link store
// is the real SqlProjectConnectionLinkStore composed through ConnectionWizardSupport.Links.

using AgentPlatform.AgentCatalog.Application.Connectors.Wizard;
using AgentPlatform.AgentCatalog.Infrastructure.Persistence;
using AgentPlatform.AgentToolkit.Application.Manifests;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using static AgentPlatform.AgentCatalog.Tests.Integration.CatalogTestSupport;
using static AgentPlatform.AgentCatalog.Tests.Integration.ConnectionWizardSupport;
using static AgentPlatform.AgentCatalog.Tests.Integration.ProjectLinkTestSupport;

namespace AgentPlatform.AgentCatalog.Tests.Integration;

/// <summary>The project link notes on the connection submission view.</summary>
public sealed class ProjectLinkApprovalNotesTests : SettingsTenantTests
{
    private static async Task<Guid> ActivateConnectionAsync(WizardActor maker, WizardActor checker, string scope)
    {
        var saved = await maker.Wizard.SaveDraftAsync(Save(scope: scope), default);
        var submission = await maker.Approvals.SubmitAsync(saved.ConnectionId, default);
        var view = await checker.Approvals.GetAsync(submission.SubmissionId, default);
        await checker.Approvals.ApproveAsync(submission.SubmissionId, view.RevisionRowVersion, EchoOf(view), default);
        return saved.ConnectionId;
    }

    private static async Task<Guid> ApprovedLinkAsync(Guid tenant, Guid connection, Guid project, Guid asset, string scope, Guid maker, Guid checker)
    {
        var link = Guid.NewGuid();
        var revision = Guid.NewGuid();
        await ExecAsync("INSERT INTO connectors.ProjectConnectionLinks (LinkId, TenantId, ConnectionId, ProjectId, Origin, CreatedBy) VALUES (@L, @T, @C, @P, N'Requested', @U);", ("@L", link), ("@T", tenant), ("@C", connection), ("@P", project), ("@U", maker));
        await ExecAsync(
            "INSERT INTO connectors.ProjectConnectionLinkRevisions (RevisionId, LinkId, TenantId, RevisionNumber, ChangeKind, Status, CredentialAssetId, CredentialTargetType, CredentialScopeName, DataScope, RequestedBy) VALUES (@R, @L, @T, 1, N'Create', N'Pending', @A, N'HttpApi', @S, N'All', @U);",
            ("@R", revision), ("@L", link), ("@T", tenant), ("@A", asset), ("@S", scope), ("@U", maker));
        await ExecAsync("UPDATE connectors.ProjectConnectionLinkRevisions SET Status = N'Approved', DecidedBy = @B, DecidedAt = SYSUTCDATETIME() WHERE RevisionId = @R;", ("@B", checker), ("@R", revision));
        await ExecAsync("UPDATE connectors.ProjectConnectionLinks SET ApprovedRevisionId = @R WHERE LinkId = @L;", ("@R", revision), ("@L", link));
        return link;
    }

    /// <summary>SE-P07: a new Draft with another pair, read by the approver, says how many live links use the current login; the same pair says nothing; a removed link is not counted.</summary>
    [Fact]
    public async Task ChangingThePair_TellsTheApproverHowManyLinksWillStop()
    {
        Links = new SqlProjectConnectionLinkStore(ConnectionString);
        try
        {
            var (tenant, maker, checker) = await NewTenantAsync(HeldTenant);
            var current = FixedTestData.UniqueName("cur");
            var next = FixedTestData.UniqueName("nxt");
            await ExecAsync("INSERT INTO registry.AllowedCredentialScopes (TargetType, ScopeName) VALUES (N'HttpApi', @A), (N'HttpApi', @B);", ("@A", current), ("@B", next));
            var connection = await ActivateConnectionAsync(maker, checker, current);
            var asset = await NewCredentialAssetAsync(tenant, null, "HttpApi", current);
            var projectA = await CreateProjectAsync(tenant, maker.UserId);
            var projectB = await CreateProjectAsync(tenant, maker.UserId);
            await ApprovedLinkAsync(tenant, connection, projectA, asset, current, maker.UserId, checker.UserId);
            var removed = await ApprovedLinkAsync(tenant, connection, projectB, asset, current, maker.UserId, checker.UserId);

            // The same pair again: nothing to say.
            var same = await maker.Wizard.SaveDraftAsync(Save(connectionId: connection, scope: current), default);
            var samePending = await maker.Approvals.SubmitAsync(same.ConnectionId, default);
            var sameView = await checker.Approvals.GetAsync(samePending.SubmissionId, default);
            Assert.Equal((0, null), (sameView.Credential.ProjectLinksAffected, sameView.Credential.ProjectLinksText));

            // Another pair: two links stop.
            var changed = await maker.Wizard.SaveDraftAsync(Save(connectionId: connection, scope: next), default);
            var pending = await maker.Approvals.SubmitAsync(changed.ConnectionId, default);
            var view = await checker.Approvals.GetAsync(pending.SubmissionId, default);
            Assert.Equal(2, view.Credential.ProjectLinksAffected);
            Assert.Equal("2 project links use the current login and will stop until re-linked.", view.Credential.ProjectLinksText);

            // One link removed: one stops (the sentence is singular).
            await ExecAsync("UPDATE connectors.ProjectConnectionLinks SET RemovedBy = @U, RemovedAt = SYSUTCDATETIME() WHERE LinkId = @L;", ("@U", maker.UserId), ("@L", removed));
            var after = await checker.Approvals.GetAsync(pending.SubmissionId, default);
            Assert.Equal((1, "1 project link uses the current login and will stop until re-linked."), (after.Credential.ProjectLinksAffected, after.Credential.ProjectLinksText));
        }
        finally
        {
            Links = null;
        }
    }

    /// <summary>SE-P16: a submitted pair that is a login added for a project says "Project login of &lt;project&gt;" on the credential line; a platform-list pair says nothing. A Browser connection is used because the registry only holds Browser, Relational and Mailbox logins.</summary>
    [Fact]
    public async Task ASubmittedProjectLogin_IsNamedOnTheCredentialLine()
    {
        var (maker, checker) = await BrowserWizardSupport.NewTenantAsync(HeldTenant);
        var project = await CreateProjectAsync(maker.TenantId, maker.UserId);
        var projectName = await TextAsync("SELECT Name FROM projects.Projects WHERE ProjectId = @P;", ("@P", project));
        var scope = FixedTestData.UniqueName("pl");
        var plain = FixedTestData.UniqueName("pf");
        await ExecAsync("INSERT INTO security.TenantCredentialScopes (TenantId, TargetType, ScopeName, CreatedBy, ProjectId) VALUES (@T, N'Browser', @S, @U, @P);", ("@T", maker.TenantId), ("@S", scope), ("@U", maker.UserId), ("@P", project));
        await ExecAsync("INSERT INTO registry.AllowedCredentialScopes (TargetType, ScopeName) VALUES (N'Browser', @A);", ("@A", plain));
        var withLinks = new ConnectionApprovalService(
            new SqlConnectionApprovalStore(ConnectionString), new SqlConnectionStore(ConnectionString), new BrowserEngines(true), new ConnectorManifestValidator(), ConnectorServiceSupport.Policy,
            GuardFor(maker.TenantId, checker.UserId, CheckerCodes), NullLogger<ConnectionApprovalService>.Instance, new RecordingWizardAudit(), null, null, null, new SqlProjectConnectionLinkStore(ConnectionString));

        var projectLogin = await maker.Wizard.SaveDraftAsync(BrowserWizardSupport.Save(scope: scope), default);
        var projectView = await withLinks.GetAsync((await maker.Approvals.SubmitAsync(projectLogin.ConnectionId, default)).SubmissionId, default);
        var platform = await maker.Wizard.SaveDraftAsync(BrowserWizardSupport.Save(scope: plain), default);
        var platformView = await withLinks.GetAsync((await maker.Approvals.SubmitAsync(platform.ConnectionId, default)).SubmissionId, default);

        Assert.Equal("Project login of " + projectName, projectView.Credential.LoginOrigin);
        Assert.Null(platformView.Credential.LoginOrigin);
    }

    private static async Task<string?> TextAsync(string sql, params (string Name, object? Value)[] parameters)
    {
        await using var connection = new Microsoft.Data.SqlClient.SqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        return await command.ExecuteScalarAsync() is { } scalar && scalar is not DBNull ? Convert.ToString(scalar) : null;
    }
}
