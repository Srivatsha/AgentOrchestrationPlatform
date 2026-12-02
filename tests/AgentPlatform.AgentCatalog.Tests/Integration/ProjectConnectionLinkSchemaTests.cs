// File: ProjectConnectionLinkSchemaTests.cs
// build-project-connections A1: proves migration 0069 in SQL Server itself. Maker-checker in the database (SE-P06 with the SE-P17 wording: no SESSION_CONTEXT exception), immutable
// revisions, one open change per link, one live link per key (including the NULL-project key), one Approved revision per link, the approved pointer, Selected-only operation rows,
// the asset checks, the CredentialKind and TenantCredentialScopes.ProjectId columns, and the grants per principal. Principals are database users WITHOUT LOGIN made members of
// app_role (and runner_restrictions for the Runner and the Credential Broker) and impersonated with EXECUTE AS USER; the test connection is the database owner and bypasses DENYs.

using Microsoft.Data.SqlClient;
using Xunit;
using static AgentPlatform.AgentCatalog.Tests.Integration.CatalogTestSupport;
using static AgentPlatform.AgentCatalog.Tests.Integration.ConnectorFrameworkSupport;
using static AgentPlatform.AgentCatalog.Tests.Integration.ProjectLinkTestSupport;

namespace AgentPlatform.AgentCatalog.Tests.Integration;

/// <summary>Integration tests for the tables, constraints, triggers, indexes and grants of migration 0069.</summary>
public sealed class ProjectConnectionLinkSchemaTests : SettingsTenantTests
{
    /// <summary>The foreign-world tests need a second tenant with durable rows of its own, so the class holds Test Isolation too.</summary>
    protected override bool WithOther => true;

    private const int PermissionDenied = 229;
    private const int ColumnPermissionDenied = 230;
    private const string RevTable = "connectors.ProjectConnectionLinkRevisions";

    /// <summary>Runs <paramref name="body"/> with a fresh user without login in the given roles, then drops it.</summary>
    /// <param name="roles">Roles to join.</param>
    /// <param name="body">Receives the user name.</param>
    /// <remarks>Steps: (1) create the user; (2) add to roles; (3) run the body; (4) always drop memberships and the user.</remarks>
    private static async Task WithUserAsync(string[] roles, Func<string, Task> body)
    {
        var user = FixedTestData.UniqueName("t_pcl");
        await ExecAsync($"CREATE USER [{user}] WITHOUT LOGIN;");
        try
        {
            foreach (var role in roles)
            {
                await ExecAsync($"ALTER ROLE [{role}] ADD MEMBER [{user}];");
            }

            await body(user);
        }
        finally
        {
            foreach (var role in roles)
            {
                await ExecAsync($"ALTER ROLE [{role}] DROP MEMBER [{user}];");
            }

            await ExecAsync($"DROP USER [{user}];");
        }
    }

    /// <summary>Executes a batch as the user inside a transaction that is always rolled back.</summary>
    private static Task AsUserAsync(string user, string sql, params (string Name, object? Value)[] parameters) =>
        ExecAsync(
            $"EXECUTE AS USER = '{user}'; BEGIN TRY BEGIN TRANSACTION; {sql} ROLLBACK; END TRY BEGIN CATCH IF @@TRANCOUNT > 0 ROLLBACK; REVERT; THROW; END CATCH; REVERT;",
            parameters);

    /// <summary>Asserts the statement is refused for the user with a permission error (229 or 230).</summary>
    private static async Task DeniedAsync(string user, string sql, params (string Name, object? Value)[] parameters)
    {
        var error = await Assert.ThrowsAsync<SqlException>(() => AsUserAsync(user, sql, parameters));
        Assert.True(error.Number is PermissionDenied or ColumnPermissionDenied, $"expected 229/230 but got {error.Number}: {error.Message} | {sql}");
    }

    /// <summary>Asserts the statement is refused as the user with the given SQL error number.</summary>
    private static async Task RefusedAsync(string user, int number, string sql, params (string Name, object? Value)[] parameters)
    {
        var error = await Assert.ThrowsAsync<SqlException>(() => AsUserAsync(user, sql, parameters));
        Assert.Equal(number, error.Number);
    }

    /// <summary>Creates a link with its own connection and a Pending revision with no login.</summary>
    private static async Task<(LinkWorld W, Guid Connection, Guid Link, Guid Revision)> PendingLinkAsync()
    {
        var w = await NewWorldAsync(HeldTenant);
        var c = await NewConnectionWithPairAsync(w, null, null);
        var l = await NewLinkAsync(w, c, w.ProjectA);
        var r = await NewPendingRevisionAsync(w, l);
        return (w, c, l, r);
    }

    /// <summary>The insert guard: only a Pending request by a named requester gets in; Approved, Rejected and CarriedOver inserts are refused, as the owner and as app_role.</summary>
    [Fact]
    public async Task InsertGuard_RefusesAnythingButAPendingRequest()
    {
        var (w, _, l, _) = await PendingLinkAsync();
        var l2 = await NewLinkAsync(w, await NewConnectionWithPairAsync(w, null, null), w.ProjectA);
        const string insertApproved =
            "INSERT INTO connectors.ProjectConnectionLinkRevisions (LinkId, TenantId, RevisionNumber, ChangeKind, Status, DataScope, RequestedBy, DecidedBy, DecidedAt) VALUES (@L, @T, 1, N'Create', N'Approved', N'All', @U, @D, SYSUTCDATETIME());";
        const string insertCarriedOver =
            "INSERT INTO connectors.ProjectConnectionLinkRevisions (LinkId, TenantId, RevisionNumber, ChangeKind, Status, DataScope, DecidedAt) VALUES (@L, @T, 1, N'CarriedOver', N'Approved', N'All', SYSUTCDATETIME());";
        const string insertNoRequester =
            "INSERT INTO connectors.ProjectConnectionLinkRevisions (LinkId, TenantId, RevisionNumber, ChangeKind, Status, DataScope) VALUES (@L, @T, 1, N'Create', N'Pending', N'All');";
        var p = new (string, object?)[] { ("@L", l2), ("@T", w.TenantId), ("@U", w.Maker), ("@D", w.Checker) };

        Assert.Equal(50510, (await FailsAsync(insertApproved, p)).Number);
        Assert.Equal(50510, (await FailsAsync(insertCarriedOver, p)).Number);
        Assert.Equal(547, (await FailsAsync(insertNoRequester, p)).Number); // the CHECK stops a Pending row without a requester first

        await WithUserAsync(new[] { "app_role" }, async user =>
        {
            // SE-P17: calling sp_set_session_context first changes nothing, whatever key a future script might have trusted.
            const string flag = "EXEC sp_set_session_context N'ProjectLinkCarryOver', 1; EXEC sp_set_session_context N'CarriedOver', 1, @read_only = 0; ";
            await RefusedAsync(user, 50510, flag + insertApproved, p);
            await RefusedAsync(user, 50510, flag + insertCarriedOver, p);

            // a Pending request is what a host may insert
            await AsUserAsync(user, "INSERT INTO connectors.ProjectConnectionLinkRevisions (LinkId, TenantId, RevisionNumber, ChangeKind, Status, DataScope, RequestedBy) VALUES (@L, @T, 1, N'Create', N'Pending', N'All', @U);", p);
        });

        Assert.Equal(1, await ScalarAsync($"SELECT COUNT(*) FROM {RevTable} WHERE LinkId = @L;", ("@L", l)));
    }

    /// <summary>The hosts' principals cannot disable the insert trigger (it needs ALTER on the table), and the trigger is enabled after the migrations.</summary>
    [Fact]
    public async Task HostPrincipals_CannotDisableOrAlterTheTrigger()
    {
        Assert.Equal(0, await ScalarAsync("SELECT is_disabled FROM sys.triggers WHERE name = N'TR_ProjectConnectionLinkRevisions_InsertGuard';"));
        foreach (var roles in new[] { new[] { "app_role" }, new[] { "app_role", "runner_restrictions" }, new[] { "app_role", "platform_api_restrictions" } })
        {
            await WithUserAsync(roles, async user =>
            {
                foreach (var sql in new[]
                {
                    $"DISABLE TRIGGER connectors.TR_ProjectConnectionLinkRevisions_InsertGuard ON {RevTable};",
                    $"DISABLE TRIGGER ALL ON {RevTable};",
                    $"ALTER TABLE {RevTable} DISABLE TRIGGER TR_ProjectConnectionLinkRevisions_InsertGuard;",
                    $"DROP TRIGGER connectors.TR_ProjectConnectionLinkRevisions_InsertGuard;",
                    $"ALTER TABLE {RevTable} NOCHECK CONSTRAINT ALL;",
                })
                {
                    var error = await Assert.ThrowsAsync<SqlException>(() => AsUserAsync(user, sql));
                    Assert.True(error.Number is PermissionDenied or 1088 or 15151 or 4902 or 3701, $"unexpected error {error.Number}: {error.Message} | {sql}");
                }
            });
        }

        Assert.Equal(0, await ScalarAsync("SELECT is_disabled FROM sys.triggers WHERE name = N'TR_ProjectConnectionLinkRevisions_InsertGuard';"));
    }

    /// <summary>
    /// Maker-checker: the decider is never the requester while the tenant requires a second person (build-simple-approvals: the trigger 50526 now enforces it from the tenant setting; it was the CHECK before),
    /// and an Approved move needs a decider and a time (CHECK).
    /// </summary>
    [Fact]
    public async Task Decision_RequiresADifferentPersonAndTime()
    {
        var (w, _, _, r) = await PendingLinkAsync();
        Assert.Equal(50526, (await FailsAsync($"UPDATE {RevTable} SET Status = N'Approved', DecidedBy = RequestedBy, DecidedAt = SYSUTCDATETIME() WHERE RevisionId = @R;", ("@R", r))).Number);
        Assert.Equal(50526, (await FailsAsync($"UPDATE {RevTable} SET Status = N'Rejected', DecidedBy = RequestedBy, DecidedAt = SYSUTCDATETIME() WHERE RevisionId = @R;", ("@R", r))).Number);
        Assert.Equal(547, (await FailsAsync($"UPDATE {RevTable} SET Status = N'Approved' WHERE RevisionId = @R;", ("@R", r))).Number);
        Assert.Equal(547, (await FailsAsync($"UPDATE {RevTable} SET DecisionComment = N'early' WHERE RevisionId = @R;", ("@R", r))).Number);

        await ApproveAsync(w, r);
        Assert.Equal("Approved", await StringAsync($"SELECT Status FROM {RevTable} WHERE RevisionId = @R;", ("@R", r)));
    }

    /// <summary>Revisions are immutable: content never changes, only legal status moves, and a decision is written once.</summary>
    [Fact]
    public async Task Revisions_AreImmutable_AndFollowTheStateMachine()
    {
        var w = await NewWorldAsync(HeldTenant);
        var c = await NewConnectionWithPairAsync(w, "Relational", FixedTestData.UniqueName("imm"));
        var asset = await NewCredentialAssetAsync(w.TenantId, null, "Relational", "imm-pair");
        var l = await NewLinkAsync(w, c, w.ProjectA);
        var r = await NewPendingRevisionAsync(w, l, 1, asset, "Relational", "imm-pair");

        Assert.Equal(50521, (await FailsAsync($"UPDATE {RevTable} SET CredentialScopeName = N'other' WHERE RevisionId = @R;", ("@R", r))).Number);
        Assert.Equal(50521, (await FailsAsync($"UPDATE {RevTable} SET DataScope = N'Selected' WHERE RevisionId = @R;", ("@R", r))).Number);
        Assert.Equal(50521, (await FailsAsync($"UPDATE {RevTable} SET RequestedBy = @D WHERE RevisionId = @R;", ("@R", r), ("@D", w.Checker))).Number);
        Assert.Equal(50521, (await FailsAsync($"UPDATE {RevTable} SET ChangeKind = N'ChangeData' WHERE RevisionId = @R;", ("@R", r))).Number);
        Assert.Equal(50521, (await FailsAsync($"UPDATE {RevTable} SET CredentialAssetId = NULL, CredentialTargetType = NULL, CredentialScopeName = NULL WHERE RevisionId = @R;", ("@R", r))).Number);
        Assert.Equal(50522, (await FailsAsync($"UPDATE {RevTable} SET Status = N'Superseded', DecidedBy = @D, DecidedAt = SYSUTCDATETIME() WHERE RevisionId = @R;", ("@R", r), ("@D", w.Checker))).Number);

        await ApproveAsync(w, r);
        Assert.Equal(50522, (await FailsAsync($"UPDATE {RevTable} SET Status = N'Rejected' WHERE RevisionId = @R;", ("@R", r))).Number);
        Assert.Equal(50522, (await FailsAsync($"UPDATE {RevTable} SET Status = N'Pending', DecidedBy = NULL, DecidedAt = NULL WHERE RevisionId = @R;", ("@R", r))).Number);
        Assert.Equal(50523, (await FailsAsync($"UPDATE {RevTable} SET DecidedBy = @M WHERE RevisionId = @R;", ("@R", r), ("@M", HeldUser(6)))).Number);
        Assert.Equal(50523, (await FailsAsync($"UPDATE {RevTable} SET DecisionComment = N'changed my mind' WHERE RevisionId = @R;", ("@R", r))).Number);

        await ExecAsync($"UPDATE {RevTable} SET Status = N'Superseded' WHERE RevisionId = @R;", ("@R", r));
        Assert.Equal(50522, (await FailsAsync($"UPDATE {RevTable} SET Status = N'Approved' WHERE RevisionId = @R;", ("@R", r))).Number);
    }

    /// <summary>One open change per link, one Approved revision per link, and a revision number unique per link.</summary>
    [Fact]
    public async Task OnePendingAndOneApprovedRevisionPerLink()
    {
        var (w, _, l, r1) = await PendingLinkAsync();
        Assert.Equal(2601, (await FailsAsync(InsertPendingSql, PendingParameters(w, Guid.NewGuid(), l, 2))).Number); // second Pending
        await ApproveAsync(w, r1);

        var r2 = await NewPendingRevisionAsync(w, l, 2, null, null, null, "All", "ChangeData");
        Assert.True((await FailsAsync(InsertPendingSql, PendingParameters(w, Guid.NewGuid(), l, 2))).Number is 2627 or 2601); // number reuse (and a second Pending)
        // approving the second while the first is still Approved violates the one-Approved index until the first is superseded
        Assert.Equal(2601, (await FailsAsync($"UPDATE {RevTable} SET Status = N'Approved', DecidedBy = @D, DecidedAt = SYSUTCDATETIME() WHERE RevisionId = @R;", ("@R", r2), ("@D", w.Checker))).Number);
        await ExecAsync($"UPDATE {RevTable} SET Status = N'Superseded' WHERE RevisionId = @R;", ("@R", r1));
        await ApproveAsync(w, r2);
        Assert.Equal(1, await ScalarAsync($"SELECT COUNT(*) FROM {RevTable} WHERE LinkId = @L AND Status = N'Approved';", ("@L", l)));
    }

    /// <summary>The approved pointer must name an Approved revision of the same link (and tenant): a Pending revision, another link's revision and a Superseded one are refused.</summary>
    [Fact]
    public async Task ApprovedPointer_MustNameAnApprovedRevisionOfTheSameLink()
    {
        var (w, c, l, pending) = await PendingLinkAsync();
        var otherLink = await NewLinkAsync(w, await NewConnectionWithPairAsync(w, null, null), w.ProjectB);
        var otherRev = await NewPendingRevisionAsync(w, otherLink);
        await ApproveAsync(w, otherRev);

        Assert.Equal(50504, (await FailsAsync("UPDATE connectors.ProjectConnectionLinks SET ApprovedRevisionId = @R WHERE LinkId = @L;", ("@R", pending), ("@L", l))).Number);
        Assert.Equal(547, (await FailsAsync("UPDATE connectors.ProjectConnectionLinks SET ApprovedRevisionId = @R WHERE LinkId = @L;", ("@R", otherRev), ("@L", l))).Number); // composite FK

        await ApproveAsync(w, pending);
        await ExecAsync("UPDATE connectors.ProjectConnectionLinks SET ApprovedRevisionId = @R WHERE LinkId = @L;", ("@R", pending), ("@L", l));
        Assert.Equal(1, await ScalarAsync("SELECT COUNT(*) FROM connectors.ProjectConnectionLinks WHERE LinkId = @L AND ApprovedRevisionId = @R;", ("@L", l), ("@R", pending)));

        // a superseded revision cannot be pointed at
        var next = await NewPendingRevisionAsync(w, l, 2, null, null, null, "All", "ChangeData");
        await ExecAsync($"UPDATE {RevTable} SET Status = N'Superseded' WHERE RevisionId = @R;", ("@R", pending));
        await ApproveAsync(w, next);
        var other = await NewLinkAsync(w, c, null);
        Assert.NotEqual(Guid.Empty, other);
        await ExecAsync("UPDATE connectors.ProjectConnectionLinks SET ApprovedRevisionId = @R WHERE LinkId = @L;", ("@R", next), ("@L", l));
        Assert.Equal(50504, (await FailsAsync("UPDATE connectors.ProjectConnectionLinks SET ApprovedRevisionId = @R WHERE LinkId = @L;", ("@R", pending), ("@L", l))).Number);
    }

    /// <summary>One live link per (tenant, connection, project) and one per (tenant, connection) for the NULL project; a removed link frees its key; removal is set once.</summary>
    [Fact]
    public async Task OneLiveLinkPerKey_IncludingTheNullProjectKey_AndRemovalIsSetOnce()
    {
        var w = await NewWorldAsync(HeldTenant);
        var c = await NewConnectionWithPairAsync(w, null, null);
        var a = await NewLinkAsync(w, c, w.ProjectA);
        var none = await NewLinkAsync(w, c, null);
        await NewLinkAsync(w, c, w.ProjectB); // a different project is a different key

        const string insert = "INSERT INTO connectors.ProjectConnectionLinks (TenantId, ConnectionId, ProjectId, Origin, CreatedBy) VALUES (@T, @C, @P, N'Requested', @U);";
        Assert.Equal(2601, (await FailsAsync(insert, ("@T", w.TenantId), ("@C", c), ("@P", w.ProjectA), ("@U", w.Maker))).Number);
        Assert.Equal(2601, (await FailsAsync(insert, ("@T", w.TenantId), ("@C", c), ("@P", null), ("@U", w.Maker))).Number);

        await ExecAsync("UPDATE connectors.ProjectConnectionLinks SET RemovedBy = @U, RemovedAt = SYSUTCDATETIME() WHERE LinkId = @L;", ("@U", w.Maker), ("@L", a));
        await ExecAsync("UPDATE connectors.ProjectConnectionLinks SET RemovedBy = @U, RemovedAt = SYSUTCDATETIME() WHERE LinkId = @L;", ("@U", w.Maker), ("@L", none));
        await ExecAsync(insert, ("@T", w.TenantId), ("@C", c), ("@P", w.ProjectA), ("@U", w.Maker)); // the key is free again
        await ExecAsync(insert, ("@T", w.TenantId), ("@C", c), ("@P", null), ("@U", w.Maker));

        // a removal is never cleared or moved: use a removed link whose key was not taken again (clearing it would also break the unique index first)
        var removed = await NewLinkAsync(w, await NewConnectionWithPairAsync(w, null, null), w.ProjectA);
        await ExecAsync("UPDATE connectors.ProjectConnectionLinks SET RemovedBy = @U, RemovedAt = SYSUTCDATETIME() WHERE LinkId = @L;", ("@U", w.Maker), ("@L", removed));
        Assert.Equal(50503, (await FailsAsync("UPDATE connectors.ProjectConnectionLinks SET RemovedBy = NULL, RemovedAt = NULL WHERE LinkId = @L;", ("@L", removed))).Number);
        Assert.Equal(547, (await FailsAsync("UPDATE connectors.ProjectConnectionLinks SET RemovedAt = NULL WHERE LinkId = @L;", ("@L", removed))).Number); // both-or-neither
        Assert.Equal(50503, (await FailsAsync("UPDATE connectors.ProjectConnectionLinks SET RemovedAt = DATEADD(DAY, 1, RemovedAt) WHERE LinkId = @L;", ("@L", removed))).Number);
        Assert.Equal(50502, (await FailsAsync("UPDATE connectors.ProjectConnectionLinks SET ProjectId = @P WHERE LinkId = @L;", ("@P", w.ProjectB), ("@L", removed))).Number);
    }

    /// <summary>A link's project must belong to the link's tenant, and its connection to the same tenant (composite FK).</summary>
    [Fact]
    public async Task Link_RejectsAForeignProjectOrConnection()
    {
        var w = await NewWorldAsync(HeldTenant);
        var other = await NewWorldAsync(HeldOtherTenant);
        var c = await NewConnectionWithPairAsync(w, null, null);
        var foreignConnection = await NewConnectionWithPairAsync(other, null, null);
        const string insert = "INSERT INTO connectors.ProjectConnectionLinks (TenantId, ConnectionId, ProjectId, Origin, CreatedBy) VALUES (@T, @C, @P, N'Requested', @U);";

        Assert.Equal(50501, (await FailsAsync(insert, ("@T", w.TenantId), ("@C", c), ("@P", other.ProjectA), ("@U", w.Maker))).Number);
        Assert.Equal(547, (await FailsAsync(insert, ("@T", w.TenantId), ("@C", foreignConnection), ("@P", w.ProjectA), ("@U", w.Maker))).Number);
        Assert.Equal(547, (await FailsAsync("INSERT INTO connectors.ProjectConnectionLinks (TenantId, ConnectionId, Origin, CreatedBy) VALUES (@T, @C, N'Requested', NULL);", ("@T", w.TenantId), ("@C", c))).Number);
        Assert.Equal(547, (await FailsAsync("INSERT INTO connectors.ProjectConnectionLinks (TenantId, ConnectionId, Origin, CreatedBy) VALUES (@T, @C, N'CarriedOver', @U);", ("@T", w.TenantId), ("@C", c), ("@U", w.Maker))).Number);
    }

    /// <summary>Operation rows exist only for a Selected, Pending revision, are never updated, and a Selected revision needs one before it can be approved.</summary>
    [Fact]
    public async Task Operations_AreSelectedOnly_PendingOnly_AndNeededForApproval()
    {
        var (w, _, l, all) = await PendingLinkAsync();
        const string insertOp = "INSERT INTO connectors.ProjectConnectionLinkOperations (RevisionId, TenantId, OperationKey) VALUES (@R, @T, @K);";
        Assert.Equal(50531, (await FailsAsync(insertOp, ("@R", all), ("@T", w.TenantId), ("@K", "orders"))).Number); // an All revision takes none

        var l2 = await NewLinkAsync(w, await NewConnectionWithPairAsync(w, null, null), w.ProjectB);
        var selected = await NewPendingRevisionAsync(w, l2, 1, null, null, null, "Selected");
        Assert.Equal(50524, (await FailsAsync($"UPDATE {RevTable} SET Status = N'Approved', DecidedBy = @D, DecidedAt = SYSUTCDATETIME() WHERE RevisionId = @R;", ("@R", selected), ("@D", w.Checker))).Number);

        await ExecAsync(insertOp, ("@R", selected), ("@T", w.TenantId), ("@K", "orders"));
        await ExecAsync(insertOp, ("@R", selected), ("@T", w.TenantId), ("@K", "customers"));
        Assert.Equal(2627, (await FailsAsync(insertOp, ("@R", selected), ("@T", w.TenantId), ("@K", "orders"))).Number);
        Assert.Equal(547, (await FailsAsync(insertOp, ("@R", selected), ("@T", w.TenantId), ("@K", ""))).Number);
        Assert.Equal(547, (await FailsAsync(insertOp, ("@R", selected), ("@T", Guid.NewGuid()), ("@K", "x"))).Number); // composite tenant FK
        Assert.Equal(50530, (await FailsAsync("UPDATE connectors.ProjectConnectionLinkOperations SET OperationKey = N'renamed' WHERE RevisionId = @R AND OperationKey = N'orders';", ("@R", selected))).Number);

        await ApproveAsync(w, selected);
        Assert.Equal(50531, (await FailsAsync(insertOp, ("@R", selected), ("@T", w.TenantId), ("@K", "late"))).Number); // an approved revision takes no more
        Assert.NotEqual(Guid.Empty, l);
    }

    /// <summary>The asset must be a Credential asset of the same tenant, tenant-level or of the link's project, with exactly the frozen pair; the pair columns are both-or-neither.</summary>
    [Fact]
    public async Task Revision_ChecksTheAssetAndThePairShape()
    {
        var w = await NewWorldAsync(HeldTenant);
        var other = await NewWorldAsync(HeldOtherTenant);
        var c = await NewConnectionWithPairAsync(w, null, null);
        var l = await NewLinkAsync(w, c, w.ProjectA);
        var shared = await NewCredentialAssetAsync(w.TenantId, null, "Relational", "Pair-One");
        var inA = await NewCredentialAssetAsync(w.TenantId, w.ProjectA, "Relational", "pair-a");
        var inB = await NewCredentialAssetAsync(w.TenantId, w.ProjectB, "Relational", "pair-b");
        var foreign = await NewCredentialAssetAsync(other.TenantId, null, "Relational", "pair-one");
        var text = Guid.NewGuid();
        await ExecAsync("INSERT INTO assets.Assets (AssetId, TenantId, Name, AssetTypeId, TextValue) VALUES (@I, @T, @N, 1, N'v');", ("@I", text), ("@T", w.TenantId), ("@N", "text-" + text.ToString("N")));

        Assert.Equal(50512, (await FailsAsync(InsertPendingSql, PendingParameters(w, Guid.NewGuid(), l, 1, foreign, "Relational", "pair-one"))).Number);
        Assert.Equal(50512, (await FailsAsync(InsertPendingSql, PendingParameters(w, Guid.NewGuid(), l, 1, inB, "Relational", "pair-b"))).Number);
        Assert.Equal(50512, (await FailsAsync(InsertPendingSql, PendingParameters(w, Guid.NewGuid(), l, 1, text, "Relational", "x"))).Number);
        Assert.Equal(50512, (await FailsAsync(InsertPendingSql, PendingParameters(w, Guid.NewGuid(), l, 1, shared, "Relational", "another"))).Number); // pair differs from the asset
        Assert.Equal(547, (await FailsAsync(InsertPendingSql, PendingParameters(w, Guid.NewGuid(), l, 1, shared, "Relational", null))).Number); // half a pair
        Assert.Equal(547, (await FailsAsync(InsertPendingSql, PendingParameters(w, Guid.NewGuid(), l, 1, null, "Relational", "pair-one"))).Number); // a pair without an asset
        Assert.Equal(547, (await FailsAsync(InsertPendingSql, PendingParameters(w, Guid.NewGuid(), l, 1, Guid.NewGuid(), "Relational", "pair-one"))).Number); // unknown asset (FK)

        // the shared asset (pair compared case-insensitively) and the project's own asset are accepted
        var ok = await NewPendingRevisionAsync(w, l, 1, shared, "Relational", "pair-one");
        await ApproveAsync(w, ok);
        await ExecAsync($"UPDATE {RevTable} SET Status = N'Superseded' WHERE RevisionId = @R;", ("@R", ok));
        await NewPendingRevisionAsync(w, l, 2, inA, "Relational", "pair-a", "All", "ChangeLogin");

        // a removed link takes no new revision
        var gone = await NewLinkAsync(w, await NewConnectionWithPairAsync(w, null, null), w.ProjectA);
        await ExecAsync("UPDATE connectors.ProjectConnectionLinks SET RemovedBy = @U, RemovedAt = SYSUTCDATETIME() WHERE LinkId = @L;", ("@U", w.Maker), ("@L", gone));
        Assert.Equal(50511, (await FailsAsync(InsertPendingSql, PendingParameters(w, Guid.NewGuid(), gone))).Number);
    }

    /// <summary>The asset delete is stopped by the revision's foreign key as a backstop.</summary>
    [Fact]
    public async Task AnAssetNamedByARevision_CannotBeDeleted()
    {
        var w = await NewWorldAsync(HeldTenant);
        var l = await NewLinkAsync(w, await NewConnectionWithPairAsync(w, null, null), w.ProjectA);
        var asset = await NewCredentialAssetAsync(w.TenantId, null, "Browser", "del-pair");
        await NewPendingRevisionAsync(w, l, 1, asset, "Browser", "del-pair");
        Assert.Equal(547, (await FailsAsync("DELETE FROM assets.Assets WHERE AssetId = @A;", ("@A", asset))).Number);
    }

    /// <summary>CredentialKind is NULL or one of the three kinds, and only on Credential assets; TenantCredentialScopes.ProjectId is a real project.</summary>
    [Fact]
    public async Task NewColumns_CarryTheirChecks()
    {
        var w = await NewWorldAsync(HeldTenant);
        var asset = await NewCredentialAssetAsync(w.TenantId, null, "Mailbox", "kind-pair");
        foreach (var kind in new[] { "UsernamePassword", "Microsoft365App", "ApiCredential" })
        {
            await ExecAsync("UPDATE assets.Assets SET CredentialKind = @K WHERE AssetId = @A;", ("@K", kind), ("@A", asset));
        }

        Assert.Equal(547, (await FailsAsync("UPDATE assets.Assets SET CredentialKind = N'Other' WHERE AssetId = @A;", ("@A", asset))).Number);
        var text = Guid.NewGuid();
        await ExecAsync("INSERT INTO assets.Assets (AssetId, TenantId, Name, AssetTypeId, TextValue) VALUES (@I, @T, @N, 1, N'v');", ("@I", text), ("@T", w.TenantId), ("@N", "text-" + text.ToString("N")));
        Assert.Equal(547, (await FailsAsync("UPDATE assets.Assets SET CredentialKind = N'UsernamePassword' WHERE AssetId = @A;", ("@A", text))).Number);

        var scope = FixedTestData.UniqueName("kp");
        await ExecAsync("INSERT INTO security.TenantCredentialScopes (TenantId, TargetType, ScopeName, CreatedBy, ProjectId) VALUES (@T, N'Mailbox', @S, @U, @P);", ("@T", w.TenantId), ("@S", scope), ("@U", w.Maker), ("@P", w.ProjectA));
        Assert.Equal(547, (await FailsAsync("INSERT INTO security.TenantCredentialScopes (TenantId, TargetType, ScopeName, CreatedBy, ProjectId) VALUES (@T, N'Mailbox', @S, @U, NEWID());", ("@T", w.TenantId), ("@S", scope + "x"), ("@U", w.Maker))).Number);
    }

    /// <summary>Grants of the shared app role: read and insert, update only of the decision, removal and pointer columns, no delete.</summary>
    [Fact]
    public async Task AppRole_Grants_AreReadInsertAndTheDecisionColumnsOnly()
    {
        var (w, _, l, r) = await PendingLinkAsync();
        var selected = await NewPendingRevisionAsync(w, await NewLinkAsync(w, await NewConnectionWithPairAsync(w, null, null), w.ProjectB), 1, null, null, null, "Selected");

        await WithUserAsync(new[] { "app_role" }, async user =>
        {
            await AsUserAsync(user, $"SELECT COUNT(*) FROM connectors.ProjectConnectionLinks; SELECT COUNT(*) FROM {RevTable}; SELECT COUNT(*) FROM connectors.ProjectConnectionLinkOperations;");
            await AsUserAsync(user, "INSERT INTO connectors.ProjectConnectionLinkOperations (RevisionId, TenantId, OperationKey) VALUES (@R, @T, N'orders');", ("@R", selected), ("@T", w.TenantId));
            await AsUserAsync(user, "INSERT INTO connectors.ProjectConnectionLinks (TenantId, ConnectionId, ProjectId, Origin, CreatedBy) SELECT TenantId, ConnectionId, NULL, N'Requested', @U FROM connectors.ProjectConnectionLinks WHERE LinkId = @L;", ("@U", w.Maker), ("@L", l));

            // the columns the service writes
            await AsUserAsync(user, $"UPDATE {RevTable} SET Status = N'Approved', DecidedBy = @D, DecidedAt = SYSUTCDATETIME(), DecisionComment = N'ok' WHERE RevisionId = @R;", ("@D", w.Checker), ("@R", r));
            await AsUserAsync(user, "UPDATE connectors.ProjectConnectionLinks SET RemovedBy = @U, RemovedAt = SYSUTCDATETIME() WHERE LinkId = @L;", ("@U", w.Maker), ("@L", l));

            // and the ones it must not write
            await DeniedAsync(user, $"UPDATE {RevTable} SET CredentialScopeName = N'x' WHERE RevisionId = @R;", ("@R", r));
            await DeniedAsync(user, $"UPDATE {RevTable} SET CredentialAssetId = NULL WHERE RevisionId = @R;", ("@R", r));
            await DeniedAsync(user, $"UPDATE {RevTable} SET DataScope = N'All' WHERE RevisionId = @R;", ("@R", r));
            await DeniedAsync(user, $"UPDATE {RevTable} SET RequestedBy = @D WHERE RevisionId = @R;", ("@R", r), ("@D", w.Checker));
            await DeniedAsync(user, "UPDATE connectors.ProjectConnectionLinks SET ProjectId = NULL WHERE LinkId = @L;", ("@L", l));
            await DeniedAsync(user, "UPDATE connectors.ProjectConnectionLinks SET Origin = N'CarriedOver', CreatedBy = NULL WHERE LinkId = @L;", ("@L", l));
            await DeniedAsync(user, "UPDATE connectors.ProjectConnectionLinkOperations SET OperationKey = N'x' WHERE RevisionId = @R;", ("@R", selected));
            await DeniedAsync(user, "DELETE FROM connectors.ProjectConnectionLinks WHERE LinkId = @L;", ("@L", l));
            await DeniedAsync(user, $"DELETE FROM {RevTable} WHERE RevisionId = @R;", ("@R", r));
            await DeniedAsync(user, "DELETE FROM connectors.ProjectConnectionLinkOperations WHERE RevisionId = @R;", ("@R", selected));

            // TenantCredentialScopes.ProjectId and CredentialKind
            await AsUserAsync(user, "INSERT INTO security.TenantCredentialScopes (TenantId, TargetType, ScopeName, CreatedBy, ProjectId) VALUES (@T, N'Browser', @S, @U, @P);", ("@T", w.TenantId), ("@S", FixedTestData.UniqueName("g")), ("@U", w.Maker), ("@P", w.ProjectA));
            await DeniedAsync(user, "UPDATE security.TenantCredentialScopes SET ProjectId = NULL WHERE TenantId = @T;", ("@T", w.TenantId));
            await AsUserAsync(user, "UPDATE assets.Assets SET CredentialKind = N'UsernamePassword' WHERE AssetId = @A AND AssetTypeId = 5;", ("@A", Guid.NewGuid()));
        });
    }

    /// <summary>The Runner and Broker principals (app_role plus runner_restrictions) only read the link tables, and cannot write CredentialKind.</summary>
    [Fact]
    public async Task RunnerAndBrokerRole_CanOnlyReadTheLinkTables()
    {
        var (w, _, l, r) = await PendingLinkAsync();
        var asset = await NewCredentialAssetAsync(w.TenantId, null, "Browser", "rb-pair");
        await WithUserAsync(new[] { "app_role", "runner_restrictions" }, async user =>
        {
            await AsUserAsync(user, $"SELECT COUNT(*) FROM connectors.ProjectConnectionLinks; SELECT COUNT(*) FROM {RevTable}; SELECT COUNT(*) FROM connectors.ProjectConnectionLinkOperations; SELECT COUNT(*) FROM assets.Assets;");
            await DeniedAsync(user, "INSERT INTO connectors.ProjectConnectionLinks (TenantId, ConnectionId, ProjectId, Origin, CreatedBy) SELECT TenantId, ConnectionId, NULL, N'Requested', @U FROM connectors.ProjectConnectionLinks WHERE LinkId = @L;", ("@U", w.Maker), ("@L", l));
            await DeniedAsync(user, "UPDATE connectors.ProjectConnectionLinks SET RemovedBy = @U, RemovedAt = SYSUTCDATETIME() WHERE LinkId = @L;", ("@U", w.Maker), ("@L", l));
            await DeniedAsync(user, "DELETE FROM connectors.ProjectConnectionLinks WHERE LinkId = @L;", ("@L", l));
            await DeniedAsync(user, "INSERT INTO connectors.ProjectConnectionLinkRevisions (LinkId, TenantId, RevisionNumber, ChangeKind, Status, DataScope, RequestedBy) VALUES (@L, @T, 9, N'Create', N'Pending', N'All', @U);", ("@L", l), ("@T", w.TenantId), ("@U", w.Maker));
            await DeniedAsync(user, $"UPDATE {RevTable} SET Status = N'Approved', DecidedBy = @D, DecidedAt = SYSUTCDATETIME() WHERE RevisionId = @R;", ("@D", w.Checker), ("@R", r));
            await DeniedAsync(user, $"DELETE FROM {RevTable} WHERE RevisionId = @R;", ("@R", r));
            await DeniedAsync(user, "INSERT INTO connectors.ProjectConnectionLinkOperations (RevisionId, TenantId, OperationKey) VALUES (@R, @T, N'x');", ("@R", r), ("@T", w.TenantId));
            await DeniedAsync(user, "UPDATE assets.Assets SET CredentialKind = N'UsernamePassword' WHERE AssetId = @A;", ("@A", asset));
        });
    }

    /// <summary>The access-path indexes of the run-time and approval reads exist.</summary>
    [Fact]
    public async Task Indexes_ExistForTheAccessPaths()
    {
        foreach (var (table, index) in new[]
        {
            ("connectors.ProjectConnectionLinks", "UX_ProjectConnectionLinks_Live_Project"),
            ("connectors.ProjectConnectionLinks", "UX_ProjectConnectionLinks_Live_NoProject"),
            ("connectors.ProjectConnectionLinks", "IX_ProjectConnectionLinks_Project"),
            (RevTable, "UX_ProjectConnectionLinkRevisions_OnePending"),
            (RevTable, "UX_ProjectConnectionLinkRevisions_OneApproved"),
            (RevTable, "IX_ProjectConnectionLinkRevisions_PendingQueue"),
            (RevTable, "IX_ProjectConnectionLinkRevisions_Asset"),
            (RevTable, "IX_ProjectConnectionLinkRevisions_Pair"),
            ("security.TenantCredentialScopes", "IX_TenantCredentialScopes_Project"),
        })
        {
            Assert.Equal(1, await ScalarAsync("SELECT COUNT(*) FROM sys.indexes WHERE name = @I AND object_id = OBJECT_ID(@T);", ("@I", index), ("@T", table)));
        }
    }

    /// <summary>Runs a query that returns one string.</summary>
    private static async Task<string> StringAsync(string sql, params (string Name, object? Value)[] parameters)
    {
        await using var connection = new SqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        return (string)(await command.ExecuteScalarAsync())!;
    }
}
