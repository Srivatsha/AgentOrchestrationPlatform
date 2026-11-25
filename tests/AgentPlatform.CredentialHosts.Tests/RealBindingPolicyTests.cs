// File: RealBindingPolicyTests.cs
// [DB] The REAL implementation of the decision service (CredentialHostPolicy over SqlRevisionBindingReader) against the real test database named by AGENTPLATFORM_TEST_DATABASE, with
// rows written by raw SQL through the real constraints and triggers. Proves, end to end: an Active revision gets the credential for its own destination only (HTTP, SQL and mailbox);
// a shared scope delivers to each connection's own destination only; a Draft is refused before submission (NotSubmitted), delivered after it for its own destination on a fresh scope,
// refused again after a later save supersedes the submission, and refused with ScopeBoundElsewhere while an Active revision binds the scope to another destination (reachability
// without a credential is not decided here, so it still works); a foreign tenant and an archived connection are the same RevisionNotUsable; and the D2 usage question.
// SE-D01/SE-D02 (revision cycle 1): archiving the Active connection does not free its scope; an earlier open claim of another connection binds a fresh scope until it is withdrawn;
// relational and mailbox server or port changes are ScopeBoundElsewhere; a Graph mailbox's destination is graph.microsoft.com:443.
// SE-D09/SE-D10 (revision cycle 2): only CURRENT approved destinations match on an approved scope (a Superseded one is retired; an archived connection's last Active one still
// binds); claims are ignored once a scope was approved; on a fresh scope only the earliest claim's destination is delivered (no chain of claims; a tie elsewhere refuses all).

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

    /// <summary>SE-D01: archiving the Active connection does NOT free its scope. A maker's new connection on the same scope at another host is refused ScopeBoundElsewhere even when submitted; at the archived connection's approved destination it is delivered.</summary>
    [Fact]
    public async Task Draft_AfterActiveConnectionArchived_ScopeBoundElsewhere()
    {
        var t = await NewTenantAsync2();
        var (archived, _, scope) = await ActiveHttpAsync(t, "https://erp.corp.example.test/");
        await ArchiveAsync(t, archived);

        var attacker = await NewConnectionAsync(t);
        var evil = await NewDraftAsync(t, attacker, 1, "https://attacker.example.test/", "HttpApi", scope);
        await SubmitAsync(t, attacker, evil);
        Assert.Equal(CredentialHostRefusal.ScopeBoundElsewhere, (await AskAsync(t, evil, "HttpApi", scope, Host("attacker.example.test"), CredentialRevisionState.Draft)).Refusal);

        var same = await NewConnectionAsync(t);
        var sameDraft = await NewDraftAsync(t, same, 1, "https://erp.corp.example.test/v2", "HttpApi", scope);
        await SubmitAsync(t, same, sameDraft);
        Assert.True((await AskAsync(t, sameDraft, "HttpApi", scope, Host("erp.corp.example.test"), CredentialRevisionState.Draft)).MayDeliver);
    }

    /// <summary>SE-D10: a Superseded revision's destination is RETIRED (a decommissioned or compromised server must not come back without a second person), so a submitted Draft at it is refused ScopeBoundElsewhere; a Draft at the current Active destination is delivered; a destination nobody ever approved is refused.</summary>
    [Fact]
    public async Task Draft_AtSupersededDestination_Refused_AtCurrentActiveAllowed()
    {
        var t = await NewTenantAsync2();
        var (connection, _, scope) = await ActiveHttpAsync(t, "https://old.example.test/");
        var moved = await NewDraftAsync(t, connection, 2, "https://new.example.test/", "HttpApi", scope);
        await SubmitAsync(t, connection, moved);
        await ApproveAsync(t, connection, moved); // old.example.test is now Superseded, new.example.test Active

        var back = await NewDraftAsync(t, connection, 3, "https://old.example.test/", "HttpApi", scope);
        await SubmitAsync(t, connection, back);
        Assert.Equal(CredentialHostRefusal.ScopeBoundElsewhere, (await AskAsync(t, back, "HttpApi", scope, Host("old.example.test"), CredentialRevisionState.Draft)).Refusal);

        var current = await NewConnectionAsync(t);
        var atCurrent = await NewDraftAsync(t, current, 1, "https://new.example.test/v2", "HttpApi", scope);
        await SubmitAsync(t, current, atCurrent);
        Assert.True((await AskAsync(t, atCurrent, "HttpApi", scope, Host("new.example.test"), CredentialRevisionState.Draft)).MayDeliver);

        var other = await NewConnectionAsync(t);
        var never = await NewDraftAsync(t, other, 1, "https://never.example.test/", "HttpApi", scope);
        await SubmitAsync(t, other, never);
        Assert.Equal(CredentialHostRefusal.ScopeBoundElsewhere, (await AskAsync(t, never, "HttpApi", scope, Host("never.example.test"), CredentialRevisionState.Draft)).Refusal);
    }

    /// <summary>SE-D02 ("first claim wins until approval"): on a fresh scope, another connection's EARLIER open submission at a different destination refuses this Draft ScopeBoundElsewhere while the earlier claim is still delivered; withdrawing the earlier submission frees the scope.</summary>
    [Fact]
    public async Task Draft_OtherConnectionsOpenSubmission_DifferentDestination_ScopeBoundElsewhere()
    {
        var t = await NewTenantAsync2();
        var scope = await NewScopeAsync();
        var first = await NewConnectionAsync(t);
        var firstDraft = await NewDraftAsync(t, first, 1, "https://first.example.test/", "HttpApi", scope);
        await SubmitAsync(t, first, firstDraft, secondsAgo: 60);
        var second = await NewConnectionAsync(t);
        var secondDraft = await NewDraftAsync(t, second, 1, "https://second.example.test/", "HttpApi", scope);
        await SubmitAsync(t, second, secondDraft);

        Assert.Equal(CredentialHostRefusal.ScopeBoundElsewhere, (await AskAsync(t, secondDraft, "HttpApi", scope, Host("second.example.test"), CredentialRevisionState.Draft)).Refusal);
        Assert.True((await AskAsync(t, firstDraft, "HttpApi", scope, Host("first.example.test"), CredentialRevisionState.Draft)).MayDeliver);

        await WithdrawAsync(t, firstDraft);
        Assert.True((await AskAsync(t, secondDraft, "HttpApi", scope, Host("second.example.test"), CredentialRevisionState.Draft)).MayDeliver);
    }

    /// <summary>SE-D09 scenario A (reviewer probe): on an APPROVED scope (Active at erp), a maker's first Draft at evil is refused, and a second Draft at evil is refused too: an open claim never adds a destination to an approved scope.</summary>
    [Fact]
    public async Task ApprovedScope_TwoDraftsAtEvil_BothRefused()
    {
        var t = await NewTenantAsync2();
        var (_, _, scope) = await ActiveHttpAsync(t, "https://erp.corp.example.test/");
        var c1 = await NewConnectionAsync(t);
        var d1 = await NewDraftAsync(t, c1, 1, "https://evil.example.test/", "HttpApi", scope);
        await SubmitAsync(t, c1, d1, secondsAgo: 60);
        var c2 = await NewConnectionAsync(t);
        var d2 = await NewDraftAsync(t, c2, 1, "https://evil.example.test/", "HttpApi", scope);
        await SubmitAsync(t, c2, d2);

        Assert.Equal(CredentialHostRefusal.ScopeBoundElsewhere, (await AskAsync(t, d1, "HttpApi", scope, Host("evil.example.test"), CredentialRevisionState.Draft)).Refusal);
        Assert.Equal(CredentialHostRefusal.ScopeBoundElsewhere, (await AskAsync(t, d2, "HttpApi", scope, Host("evil.example.test"), CredentialRevisionState.Draft)).Refusal);
    }

    /// <summary>SE-D09 scenario B (reviewer probe): on a fresh scope, claim a (earliest), claim b refused, and claim b again refused: a refused claim never makes another claim deliverable.</summary>
    [Fact]
    public async Task FreshScope_ThirdClaimAtRefusedSecondsDestination_Refused()
    {
        var t = await NewTenantAsync2();
        var scope = await NewScopeAsync();
        var c1 = await NewConnectionAsync(t);
        var d1 = await NewDraftAsync(t, c1, 1, "https://a.example.test/", "HttpApi", scope);
        await SubmitAsync(t, c1, d1, secondsAgo: 120);
        var c2 = await NewConnectionAsync(t);
        var d2 = await NewDraftAsync(t, c2, 1, "https://b.example.test/", "HttpApi", scope);
        await SubmitAsync(t, c2, d2, secondsAgo: 60);
        var c3 = await NewConnectionAsync(t);
        var d3 = await NewDraftAsync(t, c3, 1, "https://b.example.test/", "HttpApi", scope);
        await SubmitAsync(t, c3, d3);

        Assert.True((await AskAsync(t, d1, "HttpApi", scope, Host("a.example.test"), CredentialRevisionState.Draft)).MayDeliver);
        Assert.Equal(CredentialHostRefusal.ScopeBoundElsewhere, (await AskAsync(t, d2, "HttpApi", scope, Host("b.example.test"), CredentialRevisionState.Draft)).Refusal);
        Assert.Equal(CredentialHostRefusal.ScopeBoundElsewhere, (await AskAsync(t, d3, "HttpApi", scope, Host("b.example.test"), CredentialRevisionState.Draft)).Refusal);
    }

    /// <summary>SE-D09: two claims submitted at the same earliest time with different destinations refuse both claimants.</summary>
    [Fact]
    public async Task FreshScope_TieAtEarliestTime_DifferentDestinations_BothRefused()
    {
        var t = await NewTenantAsync2();
        var scope = await NewScopeAsync();
        var now = DateTime.UtcNow;
        var at = new DateTime(now.Year, now.Month, now.Day, now.Hour, now.Minute, now.Second, DateTimeKind.Utc).AddSeconds(-30);
        var c1 = await NewConnectionAsync(t);
        var d1 = await NewDraftAsync(t, c1, 1, "https://a.example.test/", "HttpApi", scope);
        await SubmitAtAsync(t, c1, d1, at);
        var c2 = await NewConnectionAsync(t);
        var d2 = await NewDraftAsync(t, c2, 1, "https://b.example.test/", "HttpApi", scope);
        await SubmitAtAsync(t, c2, d2, at);

        Assert.Equal(CredentialHostRefusal.ScopeBoundElsewhere, (await AskAsync(t, d1, "HttpApi", scope, Host("a.example.test"), CredentialRevisionState.Draft)).Refusal);
        Assert.Equal(CredentialHostRefusal.ScopeBoundElsewhere, (await AskAsync(t, d2, "HttpApi", scope, Host("b.example.test"), CredentialRevisionState.Draft)).Refusal);
    }

    /// <summary>SE-D09: on a fresh scope, a later claim at the SAME destination as the earliest claim is delivered (it widens nothing), even when a refused claim elsewhere sits between them.</summary>
    [Fact]
    public async Task FreshScope_LaterClaimAtEarliestDestination_Allowed()
    {
        var t = await NewTenantAsync2();
        var scope = await NewScopeAsync();
        var c1 = await NewConnectionAsync(t);
        var d1 = await NewDraftAsync(t, c1, 1, "https://a.example.test/", "HttpApi", scope);
        await SubmitAsync(t, c1, d1, secondsAgo: 120);
        var c2 = await NewConnectionAsync(t);
        var d2 = await NewDraftAsync(t, c2, 1, "https://b.example.test/", "HttpApi", scope);
        await SubmitAsync(t, c2, d2, secondsAgo: 60);
        var c3 = await NewConnectionAsync(t);
        var d3 = await NewDraftAsync(t, c3, 1, "https://a.example.test/v2", "HttpApi", scope);
        await SubmitAsync(t, c3, d3);

        Assert.True((await AskAsync(t, d3, "HttpApi", scope, Host("a.example.test"), CredentialRevisionState.Draft)).MayDeliver);
        Assert.Equal(CredentialHostRefusal.ScopeBoundElsewhere, (await AskAsync(t, d2, "HttpApi", scope, Host("b.example.test"), CredentialRevisionState.Draft)).Refusal);
    }

    /// <summary>Option 2 through the real reader and SE-D01: a scope approved only on an ARCHIVED connection still lets an UNSUBMITTED Draft at that exact destination Test (ApprovedDestination); its retired Superseded destination, another port and a run purpose are still refused NotSubmitted.</summary>
    [Fact]
    public async Task Option2_ArchivedApprovedScope_UnsubmittedDraftAtExactDestination()
    {
        var t = await NewTenantAsync2();
        var (archived, _, scope) = await ActiveHttpAsync(t, "https://old.example.test/");
        var moved = await NewDraftAsync(t, archived, 2, "https://last.example.test/", "HttpApi", scope);
        await SubmitAsync(t, archived, moved);
        await ApproveAsync(t, archived, moved);
        await ArchiveAsync(t, archived);

        Task<CredentialHostDecision> Probe(Guid revision, CredentialHost host, CredentialHostPurpose purpose) =>
            Policy().EvaluateAsync(new CredentialHostQuery(t.TenantId, "HttpApi", scope, host, CredentialRevisionState.Draft, purpose, revision), CancellationToken.None);

        var atLast = await NewConnectionAsync(t);
        var lastDraft = await NewDraftAsync(t, atLast, 1, "https://last.example.test/", "HttpApi", scope);
        var allowed = await Probe(lastDraft, Host("last.example.test"), CredentialHostPurpose.ConnectionTest);
        Assert.True(allowed.MayDeliver);
        Assert.Equal("ApprovedDestination", allowed.HostPolicy);
        Assert.Equal(CredentialHostRefusal.NotSubmitted, (await Probe(lastDraft, Host("last.example.test"), CredentialHostPurpose.RunCall)).Refusal);

        var atOld = await NewConnectionAsync(t);
        var oldDraft = await NewDraftAsync(t, atOld, 1, "https://old.example.test/", "HttpApi", scope);
        Assert.Equal(CredentialHostRefusal.NotSubmitted, (await Probe(oldDraft, Host("old.example.test"), CredentialHostPurpose.ConnectionTest)).Refusal);

        var atPort = await NewConnectionAsync(t);
        var portDraft = await NewDraftAsync(t, atPort, 1, "https://last.example.test:8443/", "HttpApi", scope);
        Assert.Equal(CredentialHostRefusal.NotSubmitted, (await Probe(portDraft, Host("last.example.test", 8443), CredentialHostPurpose.ConnectionTest)).Refusal);
    }

    /// <summary>SE-D01/SE-D10: an archived connection's LAST Active destination stays matchable and still binds the scope; its earlier, Superseded destination is not matchable.</summary>
    [Fact]
    public async Task ArchivedConnection_LastActiveDestination_StillMatchesAndBinds()
    {
        var t = await NewTenantAsync2();
        var (archived, _, scope) = await ActiveHttpAsync(t, "https://old.example.test/");
        var moved = await NewDraftAsync(t, archived, 2, "https://last.example.test/", "HttpApi", scope);
        await SubmitAsync(t, archived, moved);
        await ApproveAsync(t, archived, moved);
        await ArchiveAsync(t, archived);

        var atLast = await NewConnectionAsync(t);
        var lastDraft = await NewDraftAsync(t, atLast, 1, "https://last.example.test/", "HttpApi", scope);
        await SubmitAsync(t, atLast, lastDraft);
        Assert.True((await AskAsync(t, lastDraft, "HttpApi", scope, Host("last.example.test"), CredentialRevisionState.Draft)).MayDeliver);

        var atOld = await NewConnectionAsync(t);
        var oldDraft = await NewDraftAsync(t, atOld, 1, "https://old.example.test/", "HttpApi", scope);
        await SubmitAsync(t, atOld, oldDraft);
        Assert.Equal(CredentialHostRefusal.ScopeBoundElsewhere, (await AskAsync(t, oldDraft, "HttpApi", scope, Host("old.example.test"), CredentialRevisionState.Draft)).Refusal);

        var atNew = await NewConnectionAsync(t);
        var newDraft = await NewDraftAsync(t, atNew, 1, "https://elsewhere.example.test/", "HttpApi", scope);
        await SubmitAsync(t, atNew, newDraft);
        Assert.Equal(CredentialHostRefusal.ScopeBoundElsewhere, (await AskAsync(t, newDraft, "HttpApi", scope, Host("elsewhere.example.test"), CredentialRevisionState.Draft)).Refusal);
    }

    /// <summary>QA-D02: a relational Draft on a bound scope is refused when the server changes (sql-a:1433 vs sql-b:1433) or only the port changes (sql-a:1434); the same server and port is delivered.</summary>
    [Fact]
    public async Task Relational_Draft_ChangedServer_ScopeBoundElsewhere()
    {
        var t = await NewTenantAsync2();
        var scope = await NewScopeAsync("Relational");
        var (connection, active) = await SubmittedRelationalDraftAsync(t, scope, "sql-a.corp.example.test", 1433);
        await ApproveAsync(t, connection, active);

        var (_, otherServer) = await SubmittedRelationalDraftAsync(t, scope, "sql-b.corp.example.test", 1433);
        Assert.Equal(CredentialHostRefusal.ScopeBoundElsewhere, (await AskAsync(t, otherServer, "Relational", scope, Host("sql-b.corp.example.test", 1433), CredentialRevisionState.Draft)).Refusal);

        var (_, otherPort) = await SubmittedRelationalDraftAsync(t, scope, "sql-a.corp.example.test", 1434);
        Assert.Equal(CredentialHostRefusal.ScopeBoundElsewhere, (await AskAsync(t, otherPort, "Relational", scope, Host("sql-a.corp.example.test", 1434), CredentialRevisionState.Draft)).Refusal);

        var (_, same) = await SubmittedRelationalDraftAsync(t, scope, "sql-a.corp.example.test", 1433);
        Assert.True((await AskAsync(t, same, "Relational", scope, Host("sql-a.corp.example.test", 1433), CredentialRevisionState.Draft)).MayDeliver);
    }

    /// <summary>QA-D02: the mailbox mirror: imap-a:993 bound; imap-b:993 and imap-a:143 refused; imap-a:993 delivered.</summary>
    [Fact]
    public async Task Mailbox_Draft_ChangedServer_ScopeBoundElsewhere()
    {
        var t = await NewTenantAsync2();
        var scope = await NewScopeAsync("Mailbox");
        var (connection, active) = await SubmittedMailboxDraftAsync(t, scope, "imap-a.corp.example.test", 993);
        await ApproveAsync(t, connection, active);

        var (_, otherServer) = await SubmittedMailboxDraftAsync(t, scope, "imap-b.corp.example.test", 993);
        Assert.Equal(CredentialHostRefusal.ScopeBoundElsewhere, (await AskAsync(t, otherServer, "Mailbox", scope, Host("imap-b.corp.example.test", 993), CredentialRevisionState.Draft)).Refusal);

        var (_, otherPort) = await SubmittedMailboxDraftAsync(t, scope, "imap-a.corp.example.test", 143);
        Assert.Equal(CredentialHostRefusal.ScopeBoundElsewhere, (await AskAsync(t, otherPort, "Mailbox", scope, Host("imap-a.corp.example.test", 143), CredentialRevisionState.Draft)).Refusal);

        var (_, same) = await SubmittedMailboxDraftAsync(t, scope, "imap-a.corp.example.test", 993);
        Assert.True((await AskAsync(t, same, "Mailbox", scope, Host("imap-a.corp.example.test", 993), CredentialRevisionState.Draft)).MayDeliver);
    }

    /// <summary>QA-D02: a Graph mailbox revision's destination is graph.microsoft.com:443, whatever its base URL says.</summary>
    [Fact]
    public async Task Mailbox_Graph_DestinationIsGraphHost()
    {
        var t = await NewTenantAsync2();
        var scope = await NewScopeAsync("Mailbox");
        var connection = await NewConnectionAsync(t);
        var revision = await NewDraftAsync(t, connection, 1, "https://mail.placeholder.test/", "Mailbox", scope);
        await ExecAsync(
            "INSERT INTO connectors.MailboxConnectionDetails (TenantId, ConnectionId, RevisionId, Protocol, ServerName, Port, SecurityMode, MailboxAddress) VALUES (@T, @C, @R, N'graph', NULL, 443, NULL, N'ap@corp.example.test');",
            ("@T", t.TenantId), ("@C", connection), ("@R", revision));
        await SubmitAsync(t, connection, revision);
        await ApproveAsync(t, connection, revision);

        Assert.True((await AskAsync(t, revision, "Mailbox", scope, Host("graph.microsoft.com", 443))).MayDeliver);
        Assert.Equal(CredentialHostRefusal.DestinationMismatch, (await AskAsync(t, revision, "Mailbox", scope, Host("mail.placeholder.test", 443))).Refusal);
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

    /// <summary>Migration 0061: the retired permission credentials.hosts.manage is in no catalog row and no role grant.</summary>
    [Fact]
    public async Task RetiredPermission_IsGone()
    {
        Assert.Equal(0, (int)(await ScalarAsync("SELECT COUNT(*) FROM tenancy.Permissions WHERE Code = N'credentials.hosts.manage';"))!);
        Assert.Equal(0, (int)(await ScalarAsync("SELECT COUNT(*) FROM tenancy.RolePermissions rp JOIN tenancy.Permissions p ON p.PermissionId = rp.PermissionId WHERE p.Code = N'credentials.hosts.manage';"))!);
    }
}
