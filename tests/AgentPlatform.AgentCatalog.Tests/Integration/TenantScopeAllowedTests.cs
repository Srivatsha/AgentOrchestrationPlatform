// File: TenantScopeAllowedTests.cs
// [DB] build-browser-connection-wizard A3 and A6 over the REAL SQL stores of the test database (migration 0065 applied): "scope allowed" is the platform list OR the CALLER'S OWN tenant row of
// security.TenantCredentialScopes, never another tenant's row.
//   * SqlConnectionStore.IsScopeAllowedAsync: platform list, own tenant row, another tenant's row, a row of another target type, no row.
//   * The wizard's save and the ONE approval (Mailbox type, the real services): a scope only the tenant registered saves, submits and is approved; the same scope registered by ANOTHER tenant is
//     refused at save (CONNECTION_INVALID with CREDENTIAL_SCOPE_NOT_ALLOWED) and, if a row disappears between save and approval, at approval.
//   * A6: connection summaries carry credentialTargetType and credentialScopeName of the Active revision, else the Draft, and null for a connection with no credential.

using AgentPlatform.AgentCatalog.Domain.Exceptions;
using AgentPlatform.AgentCatalog.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Xunit;
using static AgentPlatform.AgentCatalog.Tests.Integration.CatalogTestSupport;
using static AgentPlatform.AgentCatalog.Tests.Integration.ConnectionWizardSupport;

namespace AgentPlatform.AgentCatalog.Tests.Integration;

/// <summary>The tenant scope rule through the real store and services.</summary>
public sealed class TenantScopeAllowedTests
{
    private static string NewScope() => FixedTestData.UniqueName("t");

    /// <summary>Registers a tenant credential scope row (unique name; removed by key when the test process ends).</summary>
    /// <param name="tenant">The tenant that registers it.</param>
    /// <param name="target">The credential target type.</param>
    /// <param name="scope">The scope name.</param>
    private static async Task RegisterAsync(Guid tenant, string target, string scope)
    {
        await using var connection = new SqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "INSERT INTO security.TenantCredentialScopes (TenantId, TargetType, ScopeName, CreatedBy) VALUES (@T, @Ty, @S, @U);";
        command.Parameters.AddWithValue("@T", tenant);
        command.Parameters.AddWithValue("@Ty", target);
        command.Parameters.AddWithValue("@S", scope);
        command.Parameters.AddWithValue("@U", FixedUser(0));
        await command.ExecuteNonQueryAsync();
        TrackCleanup("DELETE FROM security.TenantCredentialScopes WHERE TenantId = @T AND TargetType = @Ty AND ScopeName = @S;", ("@T", tenant), ("@Ty", target), ("@S", scope));
    }

    /// <summary>The store allows the platform list and the tenant's own row, and nothing else.</summary>
    [Fact]
    public async Task IsScopeAllowed_PlatformList_OwnRow_NeverAnotherTenantsRow()
    {
        var mine = await MainTenantAsync();
        var other = await OtherTenantAsync();
        var scope = NewScope();
        await RegisterAsync(other, "Mailbox", scope);
        var store = new SqlConnectionStore(ConnectionString);

        Assert.True(await store.IsScopeAllowedAsync(mine, "HttpApi", "invoke", default)); // the platform list, any tenant
        Assert.False(await store.IsScopeAllowedAsync(mine, "Mailbox", scope, default)); // another tenant's row
        Assert.True(await store.IsScopeAllowedAsync(other, "Mailbox", scope, default));
        await RegisterAsync(mine, "Mailbox", scope);
        Assert.True(await store.IsScopeAllowedAsync(mine, "Mailbox", scope, default));
        Assert.False(await store.IsScopeAllowedAsync(mine, "Browser", scope, default)); // a row of another target type
        Assert.False(await store.IsScopeAllowedAsync(mine, "Mailbox", NewScope(), default));
    }

    /// <summary>A scope only the tenant registered saves, submits and is approved by a second person (the platform list is not involved).</summary>
    [Fact]
    public async Task OwnTenantScope_SavesSubmitsAndIsApproved()
    {
        var (maker, checker) = await MailboxWizardSupport.NewTenantAsync("imap");
        var scope = NewScope();
        await RegisterAsync(maker.TenantId, "Mailbox", scope);

        var saved = await maker.Wizard.SaveDraftAsync(MailboxWizardSupport.Save(scope: scope), default);
        var submission = await maker.Approvals.SubmitAsync(saved.ConnectionId, default);
        var view = await checker.Approvals.GetAsync(submission.SubmissionId, default);
        await checker.Approvals.ApproveAsync(submission.SubmissionId, view.RevisionRowVersion, EchoOf(view), default);

        Assert.Equal("Active", await TextAsync("SELECT Status FROM connectors.ConnectionRevisions WHERE RevisionId = @R;", ("@R", saved.RevisionId)));
    }

    /// <summary>The same scope registered only by ANOTHER tenant is refused at save with CREDENTIAL_SCOPE_NOT_ALLOWED; nothing is stored.</summary>
    [Fact]
    public async Task AnotherTenantsScope_IsRefusedAtSave()
    {
        var (maker, _) = await MailboxWizardSupport.NewTenantAsync("imap");
        var scope = NewScope();
        await RegisterAsync(await OtherTenantAsync(), "Mailbox", scope);
        var name = FixedTestData.UniqueName("mbx");

        var error = await Assert.ThrowsAsync<AgentCatalogValidationException>(() => maker.Wizard.SaveDraftAsync(MailboxWizardSupport.Save(name: name, scope: scope), default));

        Assert.Contains(error.Details!, d => d.Code == "CREDENTIAL_SCOPE_NOT_ALLOWED");
        Assert.Equal(0, await ScalarAsync("SELECT COUNT(*) FROM connectors.Connections WHERE TenantId = @T AND Name = @N;", ("@T", maker.TenantId), ("@N", name)));
    }

    /// <summary>Approval re-checks the scope: when the tenant's row is gone (removed by a DBA; the application cannot delete) the approval is refused and the revision stays a Draft.</summary>
    [Fact]
    public async Task Approval_RechecksTheTenantScope()
    {
        var (maker, checker) = await MailboxWizardSupport.NewTenantAsync("imap");
        var scope = NewScope();
        await RegisterAsync(maker.TenantId, "Mailbox", scope);
        var saved = await maker.Wizard.SaveDraftAsync(MailboxWizardSupport.Save(scope: scope), default);
        var submission = await maker.Approvals.SubmitAsync(saved.ConnectionId, default);
        var view = await checker.Approvals.GetAsync(submission.SubmissionId, default);
        await using (var connection = new SqlConnection(ConnectionString))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "DELETE FROM security.TenantCredentialScopes WHERE TenantId = @T AND ScopeName = @S;";
            command.Parameters.AddWithValue("@T", maker.TenantId);
            command.Parameters.AddWithValue("@S", scope);
            await command.ExecuteNonQueryAsync(); // the test login is a DBA, which is not subject to the application role's DENY DELETE
        }

        await Assert.ThrowsAnyAsync<Exception>(() => checker.Approvals.ApproveAsync(submission.SubmissionId, view.RevisionRowVersion, EchoOf(view), default));

        Assert.Equal("Draft", await TextAsync("SELECT Status FROM connectors.ConnectionRevisions WHERE RevisionId = @R;", ("@R", saved.RevisionId)));
    }

    /// <summary>A6: the summary carries the Draft's credential pair, then the Active revision's once approved, and null for a connection with no credential.</summary>
    [Fact]
    public async Task Summaries_CarryTheCredentialPair_ActiveElseDraft()
    {
        var (maker, checker) = await MailboxWizardSupport.NewTenantAsync("imap");
        var scope = NewScope();
        await RegisterAsync(maker.TenantId, "Mailbox", scope);
        var withCredential = await maker.Wizard.SaveDraftAsync(MailboxWizardSupport.Save(scope: scope), default);
        var without = await maker.Wizard.SaveDraftAsync(MailboxWizardSupport.Save(scope: null), default);
        var store = new SqlConnectionStore(ConnectionString);

        var draft = (await store.ListAsync(maker.TenantId, null, false, default)).Single(c => c.ConnectionId == withCredential.ConnectionId);
        Assert.Equal(("Mailbox", scope), (draft.CredentialTargetType, draft.CredentialScopeName));
        var none = (await store.ListAsync(maker.TenantId, null, false, default)).Single(c => c.ConnectionId == without.ConnectionId);
        Assert.Null(none.CredentialTargetType);
        Assert.Null(none.CredentialScopeName);

        var submission = await maker.Approvals.SubmitAsync(withCredential.ConnectionId, default);
        var view = await checker.Approvals.GetAsync(submission.SubmissionId, default);
        await checker.Approvals.ApproveAsync(submission.SubmissionId, view.RevisionRowVersion, EchoOf(view), default);
        var active = (await store.ListAsync(maker.TenantId, null, false, default)).Single(c => c.ConnectionId == withCredential.ConnectionId);
        Assert.NotNull(active.ActiveRevisionId);
        Assert.Equal(("Mailbox", scope), (active.CredentialTargetType, active.CredentialScopeName));
    }
}
