// File: RealBindingPolicyTests.cs
// [DB] The REAL implementation of the decision service (CredentialHostPolicy over SqlRevisionBindingReader) against the real test database named by AGENTPLATFORM_TEST_DATABASE, with
// rows written by raw SQL through the real constraints and triggers. Proves, end to end: an Active revision gets the credential for its own destination only (HTTP, SQL and mailbox);
// a shared scope delivers to each connection's own destination only; a Draft is refused before submission (NotSubmitted), delivered after it for its own destination on a fresh scope,
// refused again after a later save supersedes the submission, and refused with ScopeBoundElsewhere while an Active revision binds the scope to another destination (reachability
// without a credential is not decided here, so it still works); a foreign tenant and an archived connection are the same RevisionNotUsable; and the D2 usage question.

using AgentPlatform.CredentialHosts.Application;
using AgentPlatform.CredentialHosts.Domain;
using AgentPlatform.CredentialHosts.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using static AgentPlatform.CredentialHosts.Tests.BindingFixture;
using static AgentPlatform.CredentialHosts.Tests.DbFixture;

namespace AgentPlatform.CredentialHosts.Tests;

/// <summary>The binding rule through the real SQL reader.</summary>
public sealed class RealBindingPolicyTests
{
    private static CredentialHostPolicy Policy() =>
        new(new SqlRevisionBindingReader(() => ConnectionString, NullLogger<SqlRevisionBindingReader>.Instance), NullLogger<CredentialHostPolicy>.Instance);

    private static CredentialHost Host(string name, int port = 443) => CredentialHostNormalizer.FromServer(name, port).Value!;

    private static Task<CredentialHostDecision> AskAsync(BindingTenant t, Guid revision, string type, string scope, CredentialHost host, CredentialRevisionState state = CredentialRevisionState.Active) =>
        Policy().EvaluateAsync(new CredentialHostQuery(t.TenantId, type, scope, host, state, CredentialHostPurpose.RunCall, revision), CancellationToken.None);

    /// <summary>HTTP: an Active revision gets its base URL's destination and no other host or port.</summary>
    [Fact]
    public async Task Http_Active_OwnDestinationOnly()
    {
        var t = await NewTenantAsync2();
        var (_, revision, scope) = await ActiveHttpAsync(t, "https://api.one.example.test/v1");

        Assert.True((await AskAsync(t, revision, "HttpApi", scope, Host("api.one.example.test"))).MayDeliver);
        Assert.Equal(CredentialHostRefusal.DestinationMismatch, (await AskAsync(t, revision, "HttpApi", scope, Host("api.other.example.test"))).Refusal);
        Assert.Equal(CredentialHostRefusal.DestinationMismatch, (await AskAsync(t, revision, "HttpApi", scope, Host("api.one.example.test", 8443))).Refusal);
        // the credential pair is the revision's own: another scope name is refused
        Assert.Equal(CredentialHostRefusal.ScopeInvalid, (await AskAsync(t, revision, "HttpApi", "some-other-scope", Host("api.one.example.test"))).Refusal);
    }

    /// <summary>A shared scope: two Active connections use one scope; each gets the credential only for its own destination.</summary>
    [Fact]
    public async Task SharedScope_EachConnectionOnlyItsOwnDestination()
    {
        var t = await NewTenantAsync2();
        var (_, r1, scope) = await ActiveHttpAsync(t, "https://one.example.test/");
        var (_, r2, _) = await ActiveHttpAsync(t, "https://two.example.test/", scope);

        Assert.True((await AskAsync(t, r1, "HttpApi", scope, Host("one.example.test"))).MayDeliver);
        Assert.True((await AskAsync(t, r2, "HttpApi", scope, Host("two.example.test"))).MayDeliver);
        Assert.Equal(CredentialHostRefusal.DestinationMismatch, (await AskAsync(t, r1, "HttpApi", scope, Host("two.example.test"))).Refusal);
        Assert.Equal(CredentialHostRefusal.DestinationMismatch, (await AskAsync(t, r2, "HttpApi", scope, Host("one.example.test"))).Refusal);
    }

    /// <summary>SQL: an Active relational revision gets its details' server and port only (a named instance keeps its host part).</summary>
    [Fact]
    public async Task Relational_Active_ServerAndPortOnly()
    {
        var t = await NewTenantAsync2();
        var scope = await NewScopeAsync("Relational");
        var connection = await NewConnectionAsync(t);
        var revision = await NewDraftAsync(t, connection, 1, "https://sql.placeholder.test/", "Relational", scope);
        await AddRelationalDetailsAsync(t, connection, revision, "localhost\\SRI", 1433);
        await SubmitAsync(t, connection, revision);
        await ApproveAsync(t, connection, revision);

        Assert.True((await AskAsync(t, revision, "Relational", scope, Host("localhost", 1433))).MayDeliver);
        Assert.Equal(CredentialHostRefusal.DestinationMismatch, (await AskAsync(t, revision, "Relational", scope, Host("localhost", 6633))).Refusal);
        Assert.Equal(CredentialHostRefusal.DestinationMismatch, (await AskAsync(t, revision, "Relational", scope, Host("otherserver", 1433))).Refusal);
    }

    /// <summary>Mailbox: an Active mailbox revision gets its IMAP server and port only.</summary>
    [Fact]
    public async Task Mailbox_Active_ServerAndPortOnly()
    {
        var t = await NewTenantAsync2();
        var scope = await NewScopeAsync("Mailbox");
        var connection = await NewConnectionAsync(t);
        var revision = await NewDraftAsync(t, connection, 1, "https://mail.placeholder.test/", "Mailbox", scope);
        await AddMailboxDetailsAsync(t, connection, revision, "imap.corp.example.test", 993);
        await SubmitAsync(t, connection, revision);
        await ApproveAsync(t, connection, revision);

        Assert.True((await AskAsync(t, revision, "Mailbox", scope, Host("imap.corp.example.test", 993))).MayDeliver);
        Assert.Equal(CredentialHostRefusal.DestinationMismatch, (await AskAsync(t, revision, "Mailbox", scope, Host("imap.evil.example.test", 993))).Refusal);
        Assert.Equal(CredentialHostRefusal.DestinationMismatch, (await AskAsync(t, revision, "Mailbox", scope, Host("imap.corp.example.test", 143))).Refusal);
    }

    /// <summary>D1 on a fresh scope: the Draft is refused before submission, delivered for its own destination after it, and refused again once a later save supersedes the submission.</summary>
    [Fact]
    public async Task Draft_FreshScope_NeedsASubmissionThatStillMatches()
    {
        var t = await NewTenantAsync2();
        var scope = await NewScopeAsync();
        var connection = await NewConnectionAsync(t);
        var draft = await NewDraftAsync(t, connection, 1, "https://fresh.example.test/", "HttpApi", scope);

        Assert.Equal(CredentialHostRefusal.NotSubmitted, (await AskAsync(t, draft, "HttpApi", scope, Host("fresh.example.test"), CredentialRevisionState.Draft)).Refusal);

        await SubmitAsync(t, connection, draft);
        Assert.True((await AskAsync(t, draft, "HttpApi", scope, Host("fresh.example.test"), CredentialRevisionState.Draft)).MayDeliver);
        Assert.Equal(CredentialHostRefusal.DestinationMismatch, (await AskAsync(t, draft, "HttpApi", scope, Host("evil.example.test"), CredentialRevisionState.Draft)).Refusal);

        // a later save of the Draft (here: a changed base URL) supersedes the Pending submission (trigger of migration 0054)
        await ExecAsync("UPDATE connectors.ConnectionRevisions SET BaseUrl = N'https://changed.example.test/' WHERE RevisionId = @R;", ("@R", draft));
        Assert.Equal(CredentialHostRefusal.NotSubmitted, (await AskAsync(t, draft, "HttpApi", scope, Host("changed.example.test"), CredentialRevisionState.Draft)).Refusal);
        Assert.Equal(CredentialHostRefusal.DestinationMismatch, (await AskAsync(t, draft, "HttpApi", scope, Host("fresh.example.test"), CredentialRevisionState.Draft)).Refusal);
    }

    /// <summary>D1: a destination changed in a Draft is refused (ScopeBoundElsewhere) while an Active revision binds the scope to the old one, even when the Draft is submitted; the old destination still works for the Active revision.</summary>
    [Fact]
    public async Task Draft_ChangedDestination_RefusedWhileActiveBindsTheScopeElsewhere()
    {
        var t = await NewTenantAsync2();
        var (connection, active, scope) = await ActiveHttpAsync(t, "https://approved.example.test/");
        var draft = await NewDraftAsync(t, connection, 2, "https://changed.example.test/", "HttpApi", scope);
        await SubmitAsync(t, connection, draft);

        var refused = await AskAsync(t, draft, "HttpApi", scope, Host("changed.example.test"), CredentialRevisionState.Draft);
        Assert.False(refused.MayDeliver);
        Assert.Equal(CredentialHostRefusal.ScopeBoundElsewhere, refused.Refusal);
        // the approved destination keeps working for the Active revision, and the Draft may not borrow it
        Assert.True((await AskAsync(t, active, "HttpApi", scope, Host("approved.example.test"))).MayDeliver);
        Assert.Equal(CredentialHostRefusal.DestinationMismatch, (await AskAsync(t, draft, "HttpApi", scope, Host("approved.example.test"), CredentialRevisionState.Draft)).Refusal);

        // a second person approves the new destination: it is then Active and gets its own destination only; the old Active revision is superseded
        await ApproveAsync(t, connection, draft);
        Assert.True((await AskAsync(t, draft, "HttpApi", scope, Host("changed.example.test"))).MayDeliver);
        Assert.Equal(CredentialHostRefusal.RevisionNotUsable, (await AskAsync(t, active, "HttpApi", scope, Host("approved.example.test"))).Refusal);
    }

    /// <summary>D1: a new connection's submitted Draft on a scope another connection already uses elsewhere is refused; at the same destination it is delivered.</summary>
    [Fact]
    public async Task Draft_OfAnotherConnection_OnABoundScope()
    {
        var t = await NewTenantAsync2();
        var (_, _, scope) = await ActiveHttpAsync(t, "https://approved.example.test/");
        var other = await NewConnectionAsync(t);
        var elsewhere = await NewDraftAsync(t, other, 1, "https://elsewhere.example.test/", "HttpApi", scope);
        await SubmitAsync(t, other, elsewhere);
        Assert.Equal(CredentialHostRefusal.ScopeBoundElsewhere, (await AskAsync(t, elsewhere, "HttpApi", scope, Host("elsewhere.example.test"), CredentialRevisionState.Draft)).Refusal);

        var same = await NewConnectionAsync(t);
        var sameDraft = await NewDraftAsync(t, same, 1, "https://approved.example.test/v2", "HttpApi", scope);
        await SubmitAsync(t, same, sameDraft);
        Assert.True((await AskAsync(t, sameDraft, "HttpApi", scope, Host("approved.example.test"), CredentialRevisionState.Draft)).MayDeliver);
    }

    /// <summary>A revision of another tenant and one of an archived connection are the same RevisionNotUsable; nothing about them is revealed.</summary>
    [Fact]
    public async Task ForeignTenantAndArchived_AreNotUsable()
    {
        var t = await NewTenantAsync2();
        var foreign = await NewTenantAsync2();
        var (connection, revision, scope) = await ActiveHttpAsync(t, "https://api.one.example.test/");

        Assert.Equal(CredentialHostRefusal.RevisionNotUsable, (await AskAsync(foreign, revision, "HttpApi", scope, Host("api.one.example.test"))).Refusal);

        await ExecAsync("UPDATE connectors.Connections SET ArchivedAt = SYSUTCDATETIME(), ArchivedBy = @U WHERE ConnectionId = @C;", ("@U", t.Maker), ("@C", connection));
        Assert.Equal(CredentialHostRefusal.RevisionNotUsable, (await AskAsync(t, revision, "HttpApi", scope, Host("api.one.example.test"))).Refusal);
    }

    /// <summary>D2: a scope any connection revision of the tenant references is Bound (a run lease must name its connection); an unreferenced scope, and the same scope in another tenant, are Unbound.</summary>
    [Fact]
    public async Task ScopeUsage_IsReadFromRevisions()
    {
        var t = await NewTenantAsync2();
        var foreign = await NewTenantAsync2();
        var (_, _, scope) = await ActiveHttpAsync(t, "https://api.one.example.test/");
        var unused = await NewScopeAsync();

        var policy = Policy();
        Assert.Equal(CredentialScopeBindingState.Bound, await policy.GetStateAsync(t.TenantId, "HttpApi", scope, CancellationToken.None));
        Assert.Equal(CredentialScopeBindingState.Bound, await policy.GetStateAsync(t.TenantId, "HttpApi", scope.ToUpperInvariant(), CancellationToken.None));
        Assert.Equal(CredentialScopeBindingState.Unbound, await policy.GetStateAsync(t.TenantId, "HttpApi", unused, CancellationToken.None));
        Assert.Equal(CredentialScopeBindingState.Unbound, await policy.GetStateAsync(foreign.TenantId, "HttpApi", scope, CancellationToken.None));
    }

    /// <summary>Migration 0060: the retired permission credentials.hosts.manage is in no catalog row and no role grant.</summary>
    [Fact]
    public async Task RetiredPermission_IsGone()
    {
        Assert.Equal(0, (int)(await ScalarAsync("SELECT COUNT(*) FROM tenancy.Permissions WHERE Code = N'credentials.hosts.manage';"))!);
        Assert.Equal(0, (int)(await ScalarAsync("SELECT COUNT(*) FROM tenancy.RolePermissions rp JOIN tenancy.Permissions p ON p.PermissionId = rp.PermissionId WHERE p.Code = N'credentials.hosts.manage';"))!);
    }
}
