// File: LinkBindingTests.cs
// [DB] build-project-connections D9 SE-P02 and SE-P05 through the REAL SqlRevisionBindingReader and CredentialHostPolicy on the test database named by AGENTPLATFORM_TEST_DATABASE (migrations 0069
// and 0070 applied), with rows written by raw SQL through the real constraints and triggers:
//   * SE-P02: IsScopeReferencedAsync is true for a pair named only by a Pending, Approved or Superseded revision of any link, removed included (SE-A02; so a connection-less lease for it is HostBindingRequired); false for a Rejected
//     revision's pair, another tenant's link and a pair nothing names;
//   * SE-P05: an Approved link revision makes its pair "ever approved" and adds the Active-revision destination of the link's connection to the Approved set, so a submitted Draft with the
//     link-only pair at ANOTHER host is ScopeBoundElsewhere for Test, Discover and run, while the link connection's own destination is still delivered; a Pending link binds nothing.
// CredentialHostRules.Decide is unchanged: only the reader that feeds it is proved here.

using AgentPlatform.CredentialHosts.Application;
using AgentPlatform.CredentialHosts.Domain;
using AgentPlatform.CredentialHosts.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using static AgentPlatform.CredentialHosts.Tests.BindingFixture;
using static AgentPlatform.CredentialHosts.Tests.DbFixture;

namespace AgentPlatform.CredentialHosts.Tests;

/// <summary>Link revisions in the binding reader.</summary>
public sealed class LinkBindingTests
{
    private static SqlRevisionBindingReader Reader() => new(() => ConnectionString, NullLogger<SqlRevisionBindingReader>.Instance);

    private static CredentialHostPolicy Policy() => new(Reader(), NullLogger<CredentialHostPolicy>.Instance);

    private static CredentialHost Host(string name, int port = 443) => CredentialHostNormalizer.FromServer(name, port).Value!;

    private static Task<CredentialHostDecision> AskAsync(BindingTenant t, Guid revision, string scope, CredentialHost host, CredentialHostPurpose purpose, CredentialRevisionState state) =>
        Policy().EvaluateAsync(new CredentialHostQuery(t.TenantId, "HttpApi", scope, host, state, purpose, revision), CancellationToken.None);

    /// <summary>Creates a link of a connection with one revision naming a pair (through a shared Credential asset), in the given status; Approved goes through the legal UPDATE path.</summary>
    private static async Task<Guid> LinkAsync(BindingTenant t, Guid connection, string scope, string status = "Approved", bool removed = false)
    {
        var asset = Guid.NewGuid();
        var project = Guid.NewGuid(); // one live link per (connection, project): every link here gets its own project
        await ExecAsync("INSERT INTO projects.Projects (ProjectId, TenantId, Name, StatusId, CreatedBy) VALUES (@P, @T, @N, 1, @U);", ("@P", project), ("@T", t.TenantId), ("@N", "proj-" + project.ToString("N")), ("@U", t.Maker));
        var link = Guid.NewGuid();
        var revision = Guid.NewGuid();
        await ExecAsync("INSERT INTO assets.Assets (AssetId, TenantId, Name, AssetTypeId, CredentialTargetType, CredentialScopeName) VALUES (@A, @T, @N, 5, N'HttpApi', @S);",
            ("@A", asset), ("@T", t.TenantId), ("@N", "asset-" + asset.ToString("N")), ("@S", scope));
        await ExecAsync("INSERT INTO connectors.ProjectConnectionLinks (LinkId, TenantId, ConnectionId, ProjectId, Origin, CreatedBy) VALUES (@L, @T, @C, @P, N'Requested', @U);",
            ("@L", link), ("@T", t.TenantId), ("@C", connection), ("@P", project), ("@U", t.Maker));
        await ExecAsync(
            "INSERT INTO connectors.ProjectConnectionLinkRevisions (RevisionId, LinkId, TenantId, RevisionNumber, ChangeKind, Status, CredentialAssetId, CredentialTargetType, CredentialScopeName, DataScope, RequestedBy) VALUES (@R, @L, @T, 1, N'Create', N'Pending', @A, N'HttpApi', @S, N'All', @U);",
            ("@R", revision), ("@L", link), ("@T", t.TenantId), ("@A", asset), ("@S", scope), ("@U", t.Maker));
        if (status is "Approved" or "Superseded")
        {
            await ExecAsync("UPDATE connectors.ProjectConnectionLinkRevisions SET Status = N'Approved', DecidedBy = @B, DecidedAt = SYSUTCDATETIME() WHERE RevisionId = @R;", ("@B", t.Checker), ("@R", revision));
            await ExecAsync("UPDATE connectors.ProjectConnectionLinks SET ApprovedRevisionId = @R WHERE LinkId = @L;", ("@R", revision), ("@L", link));
        }

        if (status == "Superseded")
        {
            await ExecAsync("UPDATE connectors.ProjectConnectionLinks SET ApprovedRevisionId = NULL WHERE LinkId = @L;", ("@L", link));
            await ExecAsync("UPDATE connectors.ProjectConnectionLinkRevisions SET Status = N'Superseded' WHERE RevisionId = @R;", ("@R", revision));
        }

        if (status == "Rejected")
        {
            await ExecAsync("UPDATE connectors.ProjectConnectionLinkRevisions SET Status = N'Rejected', DecidedBy = @B, DecidedAt = SYSUTCDATETIME() WHERE RevisionId = @R;", ("@B", t.Checker), ("@R", revision));
        }

        if (removed)
        {
            await ExecAsync("UPDATE connectors.ProjectConnectionLinks SET RemovedAt = SYSUTCDATETIME(), RemovedBy = @U WHERE LinkId = @L;", ("@U", t.Checker), ("@L", link));
        }

        return link;
    }

    /// <summary>SE-P02, SE-A02: a Pending, Approved or Superseded revision of any link (removed included) makes its pair referenced; a Rejected one or an unnamed pair does not.</summary>
    [Fact]
    public async Task IsScopeReferenced_CountsPendingAndApprovedLinkRevisionsOfLiveLinks()
    {
        var t = await NewTenantAsync2();
        var (connection, _, _) = await ActiveHttpAsync(t, "https://own.example.test/");
        var pending = await NewScopeAsync();
        var approved = await NewScopeAsync();
        var removed = await NewScopeAsync();
        var rejected = await NewScopeAsync();
        var superseded = await NewScopeAsync();
        var unnamed = await NewScopeAsync();
        await LinkAsync(t, connection, pending, "Pending");
        await LinkAsync(t, connection, approved);
        await LinkAsync(t, connection, removed, removed: true);
        await LinkAsync(t, connection, rejected, "Rejected");
        await LinkAsync(t, connection, superseded, "Superseded");

        var reader = Reader();
        Assert.True(await reader.IsScopeReferencedAsync(t.TenantId, "HttpApi", pending, CancellationToken.None));
        Assert.True(await reader.IsScopeReferencedAsync(t.TenantId, "HttpApi", approved, CancellationToken.None));
        Assert.True(await reader.IsScopeReferencedAsync(t.TenantId, "HttpApi", approved.ToUpperInvariant(), CancellationToken.None));
        Assert.True(await reader.IsScopeReferencedAsync(t.TenantId, "HttpApi", removed, CancellationToken.None)); // SE-A02: a removed link's pair stays referenced
        Assert.False(await reader.IsScopeReferencedAsync(t.TenantId, "HttpApi", rejected, CancellationToken.None));
        Assert.True(await reader.IsScopeReferencedAsync(t.TenantId, "HttpApi", superseded, CancellationToken.None)); // SE-A02
        Assert.False(await reader.IsScopeReferencedAsync(t.TenantId, "HttpApi", unnamed, CancellationToken.None));

        var other = await NewTenantAsync2();
        Assert.False(await reader.IsScopeReferencedAsync(other.TenantId, "HttpApi", approved, CancellationToken.None));
    }

    /// <summary>SE-P05: an Approved link revision binds its pair to the link connection's Active destination: a submitted Draft elsewhere is ScopeBoundElsewhere for Test, Discover and run.</summary>
    [Fact]
    public async Task ApprovedLink_BindsItsPairToTheConnectionsDestination()
    {
        var t = await NewTenantAsync2();
        var (connection, own, _) = await ActiveHttpAsync(t, "https://own.example.test/");
        var pair = await NewScopeAsync();
        var elsewhereConnection = await NewConnectionAsync(t);
        var elsewhere = await NewDraftAsync(t, elsewhereConnection, 1, "https://elsewhere.example.test/", "HttpApi", pair);
        await SubmitAsync(t, elsewhereConnection, elsewhere);

        // Before any link the pair is fresh: the submitted Draft is delivered for its own destination.
        Assert.True((await AskAsync(t, elsewhere, pair, Host("elsewhere.example.test"), CredentialHostPurpose.RunCall, CredentialRevisionState.Draft)).MayDeliver);

        // A PENDING link binds nothing.
        await LinkAsync(t, connection, pair, "Pending");
        Assert.True((await AskAsync(t, elsewhere, pair, Host("elsewhere.example.test"), CredentialHostPurpose.RunCall, CredentialRevisionState.Draft)).MayDeliver);

        // An Approved link on the connection at own.example.test binds the pair there.
        var other = await NewConnectionAsync(t);
        var approvedPair = await NewScopeAsync();
        var draft = await NewDraftAsync(t, other, 1, "https://elsewhere.example.test/", "HttpApi", approvedPair);
        await SubmitAsync(t, other, draft);
        await LinkAsync(t, connection, approvedPair);
        foreach (var purpose in new[] { CredentialHostPurpose.ConnectionTest, CredentialHostPurpose.Introspection, CredentialHostPurpose.RunCall })
        {
            var refused = await AskAsync(t, draft, approvedPair, Host("elsewhere.example.test"), purpose, CredentialRevisionState.Draft);
            Assert.False(refused.MayDeliver);
            Assert.Equal(CredentialHostRefusal.ScopeBoundElsewhere, refused.Refusal);
        }

        // The link connection's own destination is still delivered (the Draft sits at the bound destination).
        var same = await NewConnectionAsync(t);
        var sameDraft = await NewDraftAsync(t, same, 1, "https://own.example.test/v2", "HttpApi", approvedPair);
        await SubmitAsync(t, same, sameDraft);
        Assert.True((await AskAsync(t, sameDraft, approvedPair, Host("own.example.test"), CredentialHostPurpose.RunCall, CredentialRevisionState.Draft)).MayDeliver);
        Assert.NotEqual(Guid.Empty, own);
    }

    /// <summary>SE-A02: the pair of a REMOVED link, and of a SUPERSEDED link revision, stays bound: a manage holder's submitted Draft at another host is refused for Test, Discover and run (never delivered).</summary>
    [Theory]
    [InlineData(true, "Approved")]
    [InlineData(false, "Superseded")]
    public async Task RemovedOrSupersededLinkPair_StaysBound_DraftElsewhereIsRefused(bool removed, string status)
    {
        var t = await NewTenantAsync2();
        var (connection, _, _) = await ActiveHttpAsync(t, "https://own.example.test/");
        var pair = await NewScopeAsync();
        await LinkAsync(t, connection, pair, status, removed);
        var other = await NewConnectionAsync(t);
        var draft = await NewDraftAsync(t, other, 1, "https://elsewhere.example.test/", "HttpApi", pair);
        await SubmitAsync(t, other, draft);

        foreach (var purpose in new[] { CredentialHostPurpose.ConnectionTest, CredentialHostPurpose.Introspection, CredentialHostPurpose.RunCall })
        {
            var refused = await AskAsync(t, draft, pair, Host("elsewhere.example.test"), purpose, CredentialRevisionState.Draft);
            Assert.False(refused.MayDeliver);
            Assert.Equal(CredentialHostRefusal.ScopeBoundElsewhere, refused.Refusal);
        }

        // A connection-less lease for the pair is HostBindingRequired (it is referenced).
        Assert.True(await Reader().IsScopeReferencedAsync(t.TenantId, "HttpApi", pair, CancellationToken.None));
    }

    /// <summary>SE-P05: another tenant's link never binds.</summary>
    [Fact]
    public async Task ForeignLink_BindsNothing()
    {
        var t = await NewTenantAsync2();
        var pair = await NewScopeAsync();
        var other = await NewConnectionAsync(t);
        var draft = await NewDraftAsync(t, other, 1, "https://elsewhere.example.test/", "HttpApi", pair);
        await SubmitAsync(t, other, draft);

        var foreign = await NewTenantAsync2();
        var (foreignConnection, _, _) = await ActiveHttpAsync(foreign, "https://foreign.example.test/");
        await LinkAsync(foreign, foreignConnection, pair);
        Assert.True((await AskAsync(t, draft, pair, Host("elsewhere.example.test"), CredentialHostPurpose.RunCall, CredentialRevisionState.Draft)).MayDeliver);
    }
}
