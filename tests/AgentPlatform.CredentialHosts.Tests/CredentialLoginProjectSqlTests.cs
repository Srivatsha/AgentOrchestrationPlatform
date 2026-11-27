// File: CredentialLoginProjectSqlTests.cs
// [DB] build-project-connections A6 against the REAL SQL implementations on the test database named by AGENTPLATFORM_TEST_DATABASE (migrations 0069 and 0070 applied):
//   * SE-P03 the REAL SqlCredentialLoginScopes.GetStateAsync: a candidate scope is Taken when the tenant has, for the pair, ANY connection revision (any status), Credential asset, project
//     link revision, workflow credential declaration or scope registry row; another tenant's rows never count; an unwritten reservation is reusable ONLY by its creator for the same project;
//   * the project id is recorded on the registry row at reserve time and read back by FindRegistrationAsync (SE-P04), never for a platform-list pair;
//   * D7 the REAL SqlCredentialLoginAssetReader counts connections through live project links (Approved for the active count; Approved and Pending for the connection count), counts a
//     connection once when it reaches the pair twice, ignores removed links, returns the asset kind, and finds assets and project names by scope;
//   * A6 the REAL SqlCredentialLoginUsageReader lists, BY PAIR, connections and links with their statuses and the last-written marker; another tenant's rows never appear.
// Every test builds its own tenant, users and projects with unique ids; nothing is cleaned up.

using AgentPlatform.CredentialHosts.Application;
using AgentPlatform.CredentialHosts.Infrastructure;
using Xunit;
using static AgentPlatform.CredentialHosts.Tests.BindingFixture;
using static AgentPlatform.CredentialHosts.Tests.DbFixture;

namespace AgentPlatform.CredentialHosts.Tests;

/// <summary>The project-aware login SQL: scope state (SE-P03), registry project (SE-P04), asset counts and usage by pair.</summary>
public sealed class CredentialLoginProjectSqlTests
{
    private static SqlCredentialLoginScopes Scopes() => new(() => ConnectionString);

    private static string NewName() => "p" + Guid.NewGuid().ToString("N")[..14];

    private static async Task<Guid> NewProjectAsync(Guid tenant, Guid createdBy, string? name = null)
    {
        var id = Guid.NewGuid();
        await ExecAsync("INSERT INTO projects.Projects (ProjectId, TenantId, Name, StatusId, CreatedBy) VALUES (@P, @T, @N, 1, @U);", ("@P", id), ("@T", tenant), ("@N", name ?? "proj-" + id.ToString("N")), ("@U", createdBy));
        return id;
    }

    private static async Task<Guid> NewAssetAsync(Guid tenant, string target, string scope, Guid? project = null, string? kind = null, string? name = null)
    {
        var id = Guid.NewGuid();
        await ExecAsync(
            "INSERT INTO assets.Assets (AssetId, TenantId, ProjectId, Name, AssetTypeId, CredentialTargetType, CredentialScopeName, CredentialKind) VALUES (@A, @T, @P, @N, 5, @Ty, @S, @K);",
            ("@A", id), ("@T", tenant), ("@P", project), ("@N", name ?? "asset-" + id.ToString("N")), ("@Ty", target), ("@S", scope), ("@K", kind));
        return id;
    }

    /// <summary>A link with one revision: Pending or Approved (approved by the checker through the legal UPDATE path), optionally removed.</summary>
    private static async Task<(Guid LinkId, Guid RevisionId)> NewLinkAsync(BindingTenant t, Guid connection, Guid? project, Guid? asset, string? target, string? scope, bool approved, bool removed = false)
    {
        var link = Guid.NewGuid();
        var revision = Guid.NewGuid();
        await ExecAsync("INSERT INTO connectors.ProjectConnectionLinks (LinkId, TenantId, ConnectionId, ProjectId, Origin, CreatedBy) VALUES (@L, @T, @C, @P, N'Requested', @U);",
            ("@L", link), ("@T", t.TenantId), ("@C", connection), ("@P", project), ("@U", t.Maker));
        await ExecAsync(
            "INSERT INTO connectors.ProjectConnectionLinkRevisions (RevisionId, LinkId, TenantId, RevisionNumber, ChangeKind, Status, CredentialAssetId, CredentialTargetType, CredentialScopeName, DataScope, RequestedBy) VALUES (@R, @L, @T, 1, N'Create', N'Pending', @A, @Ty, @S, N'All', @U);",
            ("@R", revision), ("@L", link), ("@T", t.TenantId), ("@A", asset), ("@Ty", target), ("@S", scope), ("@U", t.Maker));
        if (approved)
        {
            await ExecAsync("UPDATE connectors.ProjectConnectionLinkRevisions SET Status = N'Approved', DecidedBy = @B, DecidedAt = SYSUTCDATETIME() WHERE RevisionId = @R;", ("@B", t.Checker), ("@R", revision));
            await ExecAsync("UPDATE connectors.ProjectConnectionLinks SET ApprovedRevisionId = @R WHERE LinkId = @L;", ("@R", revision), ("@L", link));
        }

        if (removed)
        {
            await ExecAsync("UPDATE connectors.ProjectConnectionLinks SET RemovedBy = @U, RemovedAt = SYSUTCDATETIME() WHERE LinkId = @L;", ("@U", t.Maker), ("@L", link));
        }

        return (link, revision);
    }

    private static async Task ActivateAsync(BindingTenant t, Guid revision) =>
        await ExecAsync("UPDATE connectors.ConnectionRevisions SET Status = N'Active', ActivatedBy = @U, ActivatedAt = SYSUTCDATETIME() WHERE RevisionId = @R;", ("@U", t.Checker), ("@R", revision));

    /// <summary>SE-P03: every kind of evidence makes the candidate Taken for ITS tenant only: a Draft connection revision, a Credential asset, a link revision, a workflow declaration and a registry row with a login; a free pair stays Free.</summary>
    [Fact]
    public async Task State_IsTakenByAnyEvidenceOfTheTenant_AndByNothingElse()
    {
        var t = await NewTenantAsync2();
        var other = await NewTenantAsync();
        var scopes = Scopes();
        var user = t.Maker;
        var project = await NewProjectAsync(t.TenantId, t.Maker);

        var free = NewName();
        Assert.Equal(LoginScopeState.Free, await scopes.GetStateAsync(t.TenantId, "Relational", free, user, null, CancellationToken.None));

        // 1. a connection revision of any status (a Draft)
        var draftScope = NewName();
        var connection = await NewConnectionAsync(t);
        await NewDraftAsync(t, connection, 1, "https://erp.example.test/", "Relational", draftScope);
        Assert.Equal(LoginScopeState.Taken, await scopes.GetStateAsync(t.TenantId, "Relational", draftScope, user, null, CancellationToken.None));
        Assert.Equal(LoginScopeState.Free, await scopes.GetStateAsync(other, "Relational", draftScope, user, null, CancellationToken.None));

        // 2. a Credential asset (no registry row at all)
        var assetScope = NewName();
        await NewAssetAsync(t.TenantId, "Relational", assetScope);
        Assert.Equal(LoginScopeState.Taken, await scopes.GetStateAsync(t.TenantId, "Relational", assetScope, user, project, CancellationToken.None));
        Assert.Equal(LoginScopeState.Free, await scopes.GetStateAsync(other, "Relational", assetScope, user, null, CancellationToken.None));

        // 3. a project link revision whose frozen pair names it (the asset carries the same pair)
        var linkScope = NewName();
        var linkAsset = await NewAssetAsync(t.TenantId, "Relational", linkScope);
        await NewLinkAsync(t, connection, project, linkAsset, "Relational", linkScope, approved: false);
        Assert.Equal(LoginScopeState.Taken, await scopes.GetStateAsync(t.TenantId, "Relational", linkScope, user, project, CancellationToken.None));

        // 4. a workflow credential declaration of the tenant
        var declScope = NewName();
        var workflow = Guid.NewGuid();
        var version = Guid.NewGuid();
        await ExecAsync("INSERT INTO registry.WorkflowDefinitions (WorkflowId, TenantId, Name, CreatedBy) VALUES (@W, @T, @N, @U);", ("@W", workflow), ("@T", t.TenantId), ("@N", "wf-" + workflow.ToString("N")), ("@U", t.Maker));
        await ExecAsync("INSERT INTO registry.WorkflowVersions (WorkflowVersionId, WorkflowId, VersionNumber, GraphDocument, ContentHash, Status, AuthorId) VALUES (@V, @W, 1, N'{}', 0x00, 'Draft', @U);", ("@V", version), ("@W", workflow), ("@U", t.Maker));
        await ExecAsync("INSERT INTO registry.CredentialScopeDeclarations (WorkflowVersionId, TargetType, ScopeName) VALUES (@V, N'Relational', @S);", ("@V", version), ("@S", declScope));
        Assert.Equal(LoginScopeState.Taken, await scopes.GetStateAsync(t.TenantId, "Relational", declScope, user, null, CancellationToken.None));
        Assert.Equal(LoginScopeState.Free, await scopes.GetStateAsync(other, "Relational", declScope, user, null, CancellationToken.None));

        // 5. a registry row with a login written
        var writtenScope = NewName();
        await ExecAsync("INSERT INTO security.TenantCredentialScopes (TenantId, TargetType, ScopeName, CreatedBy, LoginWrittenBy, LoginWrittenAt) VALUES (@T, N'Relational', @S, @U, @U, SYSUTCDATETIME());", ("@T", t.TenantId), ("@S", writtenScope), ("@U", user));
        Assert.Equal(LoginScopeState.Taken, await scopes.GetStateAsync(t.TenantId, "Relational", writtenScope, user, null, CancellationToken.None));
    }

    /// <summary>SE-P03: an unwritten reservation (a row from before revision 3) is reusable only by the caller who made it and only for the same project (null-safe); anyone else, or another project, sees it as Taken. A pair a login was created for (CreatedAsLoginAt, SE-R07) is Taken for everyone.</summary>
    [Fact]
    public async Task State_AnUnwrittenReservation_IsReusableOnlyByItsCreatorForTheSameProject()
    {
        var t = await NewTenantAsync2();
        var scopes = Scopes();
        var projectA = await NewProjectAsync(t.TenantId, t.Maker);
        var projectB = await NewProjectAsync(t.TenantId, t.Maker);
        var tenantLevel = NewName();
        var forA = NewName();

        // Rows from before revision 3 (no CreatedAsLoginAt, no login written): since SE-R07 a reserve through the service marks the pair created, so these are inserted directly.
        const string legacyRow = "INSERT INTO security.TenantCredentialScopes (TenantId, TargetType, ScopeName, CreatedBy, ProjectId) VALUES (@T, N'Browser', @S, @U, @P);";
        await ExecAsync(legacyRow, ("@T", t.TenantId), ("@S", tenantLevel), ("@U", t.Maker), ("@P", null));
        await ExecAsync(legacyRow, ("@T", t.TenantId), ("@S", forA), ("@U", t.Maker), ("@P", projectA));

        Assert.Equal(LoginScopeState.ReservedUnwritten, await scopes.GetStateAsync(t.TenantId, "Browser", tenantLevel, t.Maker, null, CancellationToken.None));
        Assert.Equal(LoginScopeState.Taken, await scopes.GetStateAsync(t.TenantId, "Browser", tenantLevel, t.Checker, null, CancellationToken.None)); // someone else's reservation
        Assert.Equal(LoginScopeState.Taken, await scopes.GetStateAsync(t.TenantId, "Browser", tenantLevel, t.Maker, projectA, CancellationToken.None)); // a tenant reservation is not a project's
        Assert.Equal(LoginScopeState.ReservedUnwritten, await scopes.GetStateAsync(t.TenantId, "Browser", forA, t.Maker, projectA, CancellationToken.None));
        Assert.Equal(LoginScopeState.Taken, await scopes.GetStateAsync(t.TenantId, "Browser", forA, t.Maker, projectB, CancellationToken.None));
        Assert.Equal(LoginScopeState.Taken, await scopes.GetStateAsync(t.TenantId, "Browser", forA, t.Maker, null, CancellationToken.None));
    }

    /// <summary>SE-P04: reserve records the project; FindRegistration reads it back; a tenant login has none; an unregistered pair and a platform-list pair are not "registered".</summary>
    [Fact]
    public async Task Registration_RecordsTheProject_AndHidesPlatformPairs()
    {
        var t = await NewTenantAsync2();
        var scopes = Scopes();
        var project = await NewProjectAsync(t.TenantId, t.Maker);
        var forProject = NewName();
        var tenantScope = NewName();
        await scopes.TryReserveAsync(t.TenantId, t.Maker, "Relational", forProject, project, CancellationToken.None);
        await scopes.TryReserveAsync(t.TenantId, t.Maker, "Relational", tenantScope, null, CancellationToken.None);

        Assert.Equal(new LoginScopeRegistration(true, project), await scopes.FindRegistrationAsync(t.TenantId, "Relational", forProject, CancellationToken.None));
        Assert.Equal(new LoginScopeRegistration(true, null), await scopes.FindRegistrationAsync(t.TenantId, "Relational", tenantScope, CancellationToken.None));
        Assert.Equal(new LoginScopeRegistration(false, null), await scopes.FindRegistrationAsync(t.TenantId, "Relational", NewName(), CancellationToken.None));
        Assert.Equal(new LoginScopeRegistration(false, null), await scopes.FindRegistrationAsync(await NewTenantAsync(), "Relational", forProject, CancellationToken.None)); // another tenant

        var platform = await NewScopeAsync("Relational");
        await ExecAsync("INSERT INTO security.TenantCredentialScopes (TenantId, TargetType, ScopeName, CreatedBy) VALUES (@T, N'Relational', @S, @U);", ("@T", t.TenantId), ("@S", platform), ("@U", t.Maker));
        Assert.False((await scopes.FindRegistrationAsync(t.TenantId, "Relational", platform, CancellationToken.None)).Registered);

        // The project column is written once: app_role may not update it (migration 0069).
        await WithRoleUserAsync(new[] { "app_role" }, async appUser =>
            await Assert.ThrowsAsync<Microsoft.Data.SqlClient.SqlException>(() =>
                AsUserAsync(appUser, "UPDATE security.TenantCredentialScopes SET ProjectId = NULL WHERE TenantId = @T AND ScopeName = @S;", ("@T", t.TenantId), ("@S", forProject))));
    }

    /// <summary>D7: the asset reader counts connections through live project links. Approved links count for the active count; Approved and Pending for the connection count; a connection reached twice counts once; a removed link counts for nothing; the kind and the project come back.</summary>
    [Fact]
    public async Task AssetReader_CountsConnectionsThroughLinks_AndReturnsTheKind()
    {
        var t = await NewTenantAsync2();
        var scope = NewName();
        var project = await NewProjectAsync(t.TenantId, t.Maker);
        var asset = await NewAssetAsync(t.TenantId, "Relational", scope, project, "UsernamePassword", "Finance login");
        var reader = new SqlCredentialLoginAssetReader(() => ConnectionString);

        var connectionA = await NewConnectionAsync(t); // one connection with only a PENDING link
        await NewDraftAsync(t, connectionA, 1, "https://a.example.test/", "Relational", NewName());
        await ActivateAsync(t, (await ScalarAsync("SELECT RevisionId FROM connectors.ConnectionRevisions WHERE ConnectionId = @C;", ("@C", connectionA)) as Guid?) ?? Guid.Empty);
        await NewLinkAsync(t, connectionA, project, asset, "Relational", scope, approved: false);
        var row = (await reader.FindAsync(t.TenantId, asset, CancellationToken.None))!;
        Assert.Equal((1, 0, "UsernamePassword", project), (row.ConnectionCount, row.ActiveConnectionCount, row.Kind, row.ProjectId));

        var connectionB = await NewConnectionAsync(t); // an APPROVED link
        await NewDraftAsync(t, connectionB, 1, "https://b.example.test/", "Relational", NewName());
        await NewLinkAsync(t, connectionB, project, asset, "Relational", scope, approved: true);
        row = (await reader.FindAsync(t.TenantId, asset, CancellationToken.None))!;
        Assert.Equal((2, 1), (row.ConnectionCount, row.ActiveConnectionCount));

        var connectionC = await NewConnectionAsync(t); // the connection's own Active revision AND a link on the same connection: one connection
        var revisionC = await NewDraftAsync(t, connectionC, 1, "https://c.example.test/", "Relational", scope);
        await ActivateAsync(t, revisionC);
        await NewLinkAsync(t, connectionC, project, asset, "Relational", scope, approved: true);
        row = (await reader.FindAsync(t.TenantId, asset, CancellationToken.None))!;
        Assert.Equal((3, 2), (row.ConnectionCount, row.ActiveConnectionCount));

        var connectionD = await NewConnectionAsync(t); // a REMOVED approved link counts for nothing
        await NewDraftAsync(t, connectionD, 1, "https://d.example.test/", "Relational", NewName());
        await NewLinkAsync(t, connectionD, project, asset, "Relational", scope, approved: true, removed: true);
        row = (await reader.FindAsync(t.TenantId, asset, CancellationToken.None))!;
        Assert.Equal((3, 2), (row.ConnectionCount, row.ActiveConnectionCount));

        Assert.Equal(asset, await reader.FindAssetIdAsync(t.TenantId, project, "Finance login", CancellationToken.None));
        Assert.Null(await reader.FindAssetIdAsync(t.TenantId, null, "Finance login", CancellationToken.None)); // exact scope: not a tenant-level name
        Assert.Equal((await ScalarAsync("SELECT Name FROM projects.Projects WHERE ProjectId = @P;", ("@P", project)) as string), await reader.FindProjectNameAsync(t.TenantId, project, CancellationToken.None));
        Assert.Null(await reader.FindProjectNameAsync(await NewTenantAsync(), project, CancellationToken.None)); // another tenant's view of the project
    }

    /// <summary>A6: the usage reader lists connections and links BY PAIR with their statuses and via, the last-written marker, and nothing of another tenant.</summary>
    [Fact]
    public async Task UsageReader_ListsByPair_ForTheTenantOnly()
    {
        var t = await NewTenantAsync2();
        var other = await NewTenantAsync2();
        var scope = NewName();
        var project = await NewProjectAsync(t.TenantId, t.Maker, "Finance " + scope);
        await ExecAsync("INSERT INTO tenancy.TenantUsers (TenantId, UserId) VALUES (@T, @U);", ("@T", t.TenantId), ("@U", t.Maker));
        await ExecAsync("INSERT INTO security.TenantCredentialScopes (TenantId, TargetType, ScopeName, CreatedBy, LoginWrittenBy, LoginWrittenAt) VALUES (@T, N'Relational', @S, @U, @U, SYSUTCDATETIME());", ("@T", t.TenantId), ("@S", scope), ("@U", t.Maker));
        var asset = await NewAssetAsync(t.TenantId, "Relational", scope);

        var own = await NewConnectionAsync(t); // the connection's own Active revision
        await ActivateAsync(t, await NewDraftAsync(t, own, 1, "https://own.example.test/", "Relational", scope));
        var draft = await NewConnectionAsync(t); // a Draft revision: waiting
        await NewDraftAsync(t, draft, 1, "https://draft.example.test/", "Relational", scope);
        var approvedLink = await NewConnectionAsync(t);
        await NewDraftAsync(t, approvedLink, 1, "https://l1.example.test/", "Relational", NewName());
        await NewLinkAsync(t, approvedLink, project, asset, "Relational", scope, approved: true);
        var pendingLink = await NewConnectionAsync(t);
        await NewDraftAsync(t, pendingLink, 1, "https://l2.example.test/", "Relational", NewName());
        await NewLinkAsync(t, pendingLink, null, asset, "Relational", scope, approved: false); // outside a project
        var removed = await NewConnectionAsync(t);
        await NewDraftAsync(t, removed, 1, "https://l3.example.test/", "Relational", NewName());
        await NewLinkAsync(t, removed, project, asset, "Relational", scope, approved: true, removed: true);
        var foreignConnection = await NewConnectionAsync(other); // another tenant using the same pair text
        await NewDraftAsync(other, foreignConnection, 1, "https://x.example.test/", "Relational", scope);

        var usage = await new SqlCredentialLoginUsageReader(() => ConnectionString).ReadAsync(t.TenantId, "Relational", scope, CancellationToken.None);

        Assert.NotNull(usage.LastChangedAt);
        Assert.Equal("CredentialHosts Test User", usage.LastChangedByName);
        Assert.Equal(4, usage.Rows.Count);
        Assert.Contains(usage.Rows, r => r.ConnectionId == own && r is { Via: "connection", Status: "Approved", ProjectName: null });
        Assert.Contains(usage.Rows, r => r.ConnectionId == draft && r is { Via: "connection", Status: "WaitingForApproval" });
        Assert.Contains(usage.Rows, r => r.ConnectionId == approvedLink && r is { Via: "link", Status: "Approved" } && r.ProjectName == "Finance " + scope);
        Assert.Contains(usage.Rows, r => r.ConnectionId == pendingLink && r is { Via: "link", Status: "WaitingForApproval", ProjectName: null });
        Assert.DoesNotContain(usage.Rows, r => r.ConnectionId == removed || r.ConnectionId == foreignConnection);
        Assert.All(usage.Rows, r => Assert.Equal("rest-api", r.TypeKey));
    }

    /// <summary>SE-R3-03: MarkCreatedAsync sets CreatedAsLoginAt on a reserved-unwritten row of THIS creator only, once; afterwards the pair is Taken for everyone, even for its creator.</summary>
    [Fact]
    public async Task MarkCreated_MarksOnlyTheCreatorsUnmarkedRow_AndMakesThePairTaken()
    {
        var t = await NewTenantAsync2();
        var scopes = Scopes();
        var scope = NewName();
        await ExecAsync("INSERT INTO security.TenantCredentialScopes (TenantId, TargetType, ScopeName, CreatedBy) VALUES (@T, N'Relational', @S, @U);", ("@T", t.TenantId), ("@S", scope), ("@U", t.Maker));
        Assert.Equal(LoginScopeState.ReservedUnwritten, await scopes.GetStateAsync(t.TenantId, "Relational", scope, t.Maker, null, CancellationToken.None));

        await scopes.MarkCreatedAsync(t.TenantId, t.Checker, "Relational", scope, CancellationToken.None);
        Assert.IsType<DBNull>(await ScalarAsync("SELECT CreatedAsLoginAt FROM security.TenantCredentialScopes WHERE TenantId = @T AND ScopeName = @S;", ("@T", t.TenantId), ("@S", scope)));

        await scopes.MarkCreatedAsync(t.TenantId, t.Maker, "Relational", scope, CancellationToken.None);
        var first = (DateTime)(await ScalarAsync("SELECT CreatedAsLoginAt FROM security.TenantCredentialScopes WHERE TenantId = @T AND ScopeName = @S;", ("@T", t.TenantId), ("@S", scope)))!;
        await scopes.MarkCreatedAsync(t.TenantId, t.Maker, "Relational", scope, CancellationToken.None);
        var second = (DateTime)(await ScalarAsync("SELECT CreatedAsLoginAt FROM security.TenantCredentialScopes WHERE TenantId = @T AND ScopeName = @S;", ("@T", t.TenantId), ("@S", scope)))!;

        Assert.Equal(first, second);
        Assert.Equal(LoginScopeState.Taken, await scopes.GetStateAsync(t.TenantId, "Relational", scope, t.Maker, null, CancellationToken.None));
    }
}
