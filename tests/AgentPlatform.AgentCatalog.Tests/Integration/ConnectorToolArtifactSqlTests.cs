// File: ConnectorToolArtifactSqlTests.cs
// Proves at SQL level (plain statements, no service) the tool binding, artifact and permission rules of migration 0045:
//   C24 a definition pin is same-tenant and the connection belongs to the version's definition (triggers 50371, 50372)
//   C25 the three pin columns, the 'definition' operation, ReadOnly and an empty config travel together (CHECK), and the
//       publish immutability trigger freezes them
//   C26 a new or changed pin names a Published version; a Deprecated version stays usable for an existing pin (50373)
//   C34 the tool-level MaxRecordsPerCall CHECK 1..1000
//   C39 artifact rows: Pending -> Committed -> Deleted forward only, identity and committed content frozen, tenant match
//   C41/C50 size, record count and retention CHECKs
//   C48 the access log accepts rows and refuses UPDATE and DELETE for app_role
//   D10 permission seeds per role.

using Microsoft.Data.SqlClient;
using Xunit;
using static AgentPlatform.AgentCatalog.Tests.Integration.CatalogTestSupport;
using static AgentPlatform.AgentCatalog.Tests.Integration.ConnectorFrameworkSupport;

namespace AgentPlatform.AgentCatalog.Tests.Integration;

/// <summary>Direct-SQL tests of definition-backed tools, artifacts and the permission seeds; see the file header.</summary>
public sealed class ConnectorToolArtifactSqlTests
{
    /// <summary>A tenant with a Published definition version, a connection of that definition and a tool.</summary>
    private sealed record ToolArrange(ConnectorFixture F, Guid DefinitionId, Guid VersionId, Guid ConnectionId, Guid ToolId);

    /// <summary>Builds a <see cref="ToolArrange"/> after making sure the 'definition' operation exists.</summary>
    /// <param name="inTenant">The fixed tenant: null for Test Main, or the held Test Settings tenant for the second arrangement of a cross-tenant test.</param>
    /// <returns>The arranged ids.</returns>
    private static async Task<ToolArrange> ArrangeAsync(Guid? inTenant = null)
    {
        await EnsureDefinitionOperationAsync();
        var f = await NewFixtureAsync(inTenant);
        var (d, v) = await PublishedDefinitionAsync(f);
        var c = await NewConnectionAsync(f.TenantId, d, f.Maker);
        var t = await NewToolAsync(f.TenantId);
        return new ToolArrange(f, d, v, c, t);
    }

    /// <summary>Inserts a valid definition-backed tool version (Draft) for the arrangement.</summary>
    private static Task<Guid> PinnedAsync(ToolArrange a) =>
        InsertToolVersionAsync(a.ToolId, a.F.Maker, a.VersionId, a.ConnectionId, "list_items", "definition");

    /// <summary>Publishes a Draft tool version as the checker, as the service does (copying the tool identity).</summary>
    private static Task PublishToolVersionAsync(Guid toolVersionId, Guid publisher, string extraSet = "") =>
        ExecAsync(
            "UPDATE tv SET Status = 'Published', PublishedBy = @U, PublishedAt = SYSUTCDATETIME(), CapturedToolName = t.Name, CapturedToolDescription = t.Description" + extraSet +
            " FROM agents.ToolVersions tv INNER JOIN agents.Tools t ON t.ToolId = tv.ToolId WHERE tv.ToolVersionId = @V;",
            ("@U", publisher), ("@V", toolVersionId));

    // ---------------------------------------------------------------------------------------------------- C24 / C25 / C26

    /// <summary>A valid definition tool inserts; a legacy tool with no pin and the 'request' operation still does (C25 baseline).</summary>
    [Fact]
    public async Task C25_ValidDefinitionTool_AndLegacyTool_AreAccepted()
    {
        var a = await ArrangeAsync();
        await PinnedAsync(a);
        await InsertToolVersionAsync(await NewToolAsync(a.F.TenantId), a.F.Maker, null, null, null, "request", config: "{\"url\":\"https://example.test/api\"}");
        await InsertToolVersionAsync(await NewToolAsync(a.F.TenantId), a.F.Maker, null, null, null, null);
    }

    /// <summary>Each invalid combination of the three pin columns, the operation key, side effect and config is refused by CHECK.</summary>
    [Fact]
    public async Task C25_InvalidCombinations_AreRefusedByCheck()
    {
        var a = await ArrangeAsync();
        var (v, c, t, m) = (a.VersionId, a.ConnectionId, a.ToolId, a.F.Maker);
        var cases = new (string Name, Guid? Ver, Guid? Con, string? Key, string? Op, string Side, string Cfg)[]
        {
            ("only version", v, null, null, "definition", "ReadOnly", "{}"),
            ("only connection", null, c, null, "definition", "ReadOnly", "{}"),
            ("only key", null, null, "list_items", "definition", "ReadOnly", "{}"),
            ("version and connection, no key", v, c, null, "definition", "ReadOnly", "{}"),
            ("definition operation without the columns", null, null, null, "definition", "ReadOnly", "{}"),
            ("definition operation, case variant, without the columns", null, null, null, "Definition", "ReadOnly", "{}"),
            ("pin with the legacy request operation", v, c, "list_items", "request", "ReadOnly", "{}"),
            ("pin with a NULL operation key", v, c, "list_items", null, "ReadOnly", "{}"),
            ("pin with a case-variant operation key", v, c, "list_items", "Definition", "ReadOnly", "{}"),
            ("pin with side effect Write", v, c, "list_items", "definition", "Write", "{}"),
            ("pin with a URL in the config", v, c, "list_items", "definition", "ReadOnly", "{\"url\":\"https://evil.example/\"}"),
            ("pin with a blank config", v, c, "list_items", "definition", "ReadOnly", "{ }"),
            ("bad operation key format", v, c, "List-Items", "definition", "ReadOnly", "{}"),
            ("operation key starting with a digit", v, c, "1list", "definition", "ReadOnly", "{}"),
            ("operation key longer than 64", v, c, "a" + new string('b', 64), "definition", "ReadOnly", "{}"),
        };
        foreach (var x in cases)
        {
            var error = await Assert.ThrowsAsync<SqlException>(() => InsertToolVersionAsync(t, m, x.Ver, x.Con, x.Key, x.Op, x.Side, x.Cfg));
            // a key over 64 characters does not fit NVARCHAR(64) at all (2628), so the column width is its bound
            var expected = x.Name.Contains("longer than 64") ? 2628 : 547;
            Assert.True(error.Number == expected, $"{x.Name}: expected {expected} but got {error.Number} ({error.Message})");
        }
    }

    /// <summary>A pin whose definition version or connection belongs to another tenant is refused by the trigger (C24).</summary>
    [Fact]
    public async Task C24_CrossTenantPin_IsRefused()
    {
        await using var secondTenant = await HoldSecondTenantAsync();
        var a = await ArrangeAsync();
        var b = await ArrangeAsync(FixedTestData.TestSettings);

        var foreignVersion = await Assert.ThrowsAsync<SqlException>(() => InsertToolVersionAsync(a.ToolId, a.F.Maker, b.VersionId, a.ConnectionId, "list_items", "definition"));
        Assert.Contains(foreignVersion.Number, new[] { 50371, 50372 });

        var foreignConnection = await Assert.ThrowsAsync<SqlException>(() => InsertToolVersionAsync(a.ToolId, a.F.Maker, a.VersionId, b.ConnectionId, "list_items", "definition"));
        Assert.Contains(foreignConnection.Number, new[] { 50371, 50372 });

        var bothForeign = await Assert.ThrowsAsync<SqlException>(() => InsertToolVersionAsync(a.ToolId, a.F.Maker, b.VersionId, b.ConnectionId, "list_items", "definition"));
        Assert.Equal(50371, bothForeign.Number);

        // updating a Draft tool version to a foreign pin is refused as well
        var own = await PinnedAsync(a);
        var update = await FailsAsync("UPDATE agents.ToolVersions SET ConnectorDefinitionVersionId = @V, ConnectionId = @C WHERE ToolVersionId = @I;", ("@V", b.VersionId), ("@C", b.ConnectionId), ("@I", own));
        Assert.Equal(50371, update.Number);
    }

    /// <summary>A connection of a different definition than the pinned version's is refused (C24).</summary>
    [Fact]
    public async Task C24_ConnectionOfDifferentDefinition_IsRefused()
    {
        var a = await ArrangeAsync();
        var (d2, _) = await PublishedDefinitionAsync(a.F);
        var otherConnection = await NewConnectionAsync(a.F.TenantId, d2, a.F.Maker);
        var error = await Assert.ThrowsAsync<SqlException>(() => InsertToolVersionAsync(a.ToolId, a.F.Maker, a.VersionId, otherConnection, "list_items", "definition"));
        Assert.Equal(50372, error.Number);
    }

    /// <summary>A new pin must name a Published version (C26); an existing pin survives its version being deprecated.</summary>
    [Fact]
    public async Task C26_NewPinNeedsPublishedVersion_ExistingPinSurvivesDeprecation()
    {
        var a = await ArrangeAsync();
        var d = await NewDefinitionAsync(a.F.TenantId, a.F.Maker);
        var draftVersion = await NewVersionAsync(a.F.TenantId, d, a.F.Maker);
        var draftConnection = await NewConnectionAsync(a.F.TenantId, d, a.F.Maker);
        var onDraft = await Assert.ThrowsAsync<SqlException>(() => InsertToolVersionAsync(a.ToolId, a.F.Maker, draftVersion, draftConnection, "list_items", "definition"));
        Assert.Equal(50373, onDraft.Number);

        var pinned = await PinnedAsync(a);
        await ExecAsync("UPDATE connectors.ConnectorDefinitionVersions SET Status = N'Deprecated', StatusChangedBy = @U, StatusChangedAt = SYSUTCDATETIME() WHERE DefinitionVersionId = @V;", ("@U", a.F.Checker), ("@V", a.VersionId));

        // unrelated edit of the Draft tool version keeps working; a fresh pin on the Deprecated version does not
        await ExecAsync("UPDATE agents.ToolVersions SET InputSchemaJson = N'{\"type\":\"object\"}' WHERE ToolVersionId = @I;", ("@I", pinned));
        var tool2 = await NewToolAsync(a.F.TenantId);
        var fresh = await Assert.ThrowsAsync<SqlException>(() => InsertToolVersionAsync(tool2, a.F.Maker, a.VersionId, a.ConnectionId, "list_items", "definition"));
        Assert.Equal(50373, fresh.Number);
    }

    /// <summary>The three pin columns and the tool cap are frozen at publish (C25): no change while publishing, no change afterwards.</summary>
    [Fact]
    public async Task C25_PinColumnsAreFrozenAtPublish()
    {
        var a = await ArrangeAsync();
        var other = await NewConnectionAsync(a.F.TenantId, a.DefinitionId, a.F.Maker);

        var v1 = await PinnedAsync(a);
        Assert.Equal(50332, (await FailsAsync(
            "UPDATE tv SET Status = 'Published', PublishedBy = @U, PublishedAt = SYSUTCDATETIME(), CapturedToolName = t.Name, CapturedToolDescription = t.Description, DefinitionOperationKey = N'other_op' FROM agents.ToolVersions tv INNER JOIN agents.Tools t ON t.ToolId = tv.ToolId WHERE tv.ToolVersionId = @V;",
            ("@U", a.F.Checker), ("@V", v1))).Number);
        Assert.Equal(50332, (await FailsAsync(
            "UPDATE tv SET Status = 'Published', PublishedBy = @U, PublishedAt = SYSUTCDATETIME(), CapturedToolName = t.Name, CapturedToolDescription = t.Description, ConnectionId = @C FROM agents.ToolVersions tv INNER JOIN agents.Tools t ON t.ToolId = tv.ToolId WHERE tv.ToolVersionId = @V;",
            ("@U", a.F.Checker), ("@V", v1), ("@C", other))).Number);
        Assert.Equal(50332, (await FailsAsync(
            "UPDATE tv SET Status = 'Published', PublishedBy = @U, PublishedAt = SYSUTCDATETIME(), CapturedToolName = t.Name, CapturedToolDescription = t.Description, MaxRecordsPerCall = 5 FROM agents.ToolVersions tv INNER JOIN agents.Tools t ON t.ToolId = tv.ToolId WHERE tv.ToolVersionId = @V;",
            ("@U", a.F.Checker), ("@V", v1))).Number);

        await PublishToolVersionAsync(v1, a.F.Checker);
        Assert.Equal(50331, (await FailsAsync("UPDATE agents.ToolVersions SET ConnectionId = @C WHERE ToolVersionId = @V;", ("@C", other), ("@V", v1))).Number);
        var v2 = await NewVersionAsync(a.F.TenantId, a.DefinitionId, a.F.Maker, number: 2);
        await PublishVersionAsync(v2, a.F.Checker);
        Assert.Equal(50331, (await FailsAsync("UPDATE agents.ToolVersions SET ConnectorDefinitionVersionId = @D WHERE ToolVersionId = @V;", ("@D", v2), ("@V", v1))).Number);
        Assert.Equal(50331, (await FailsAsync("UPDATE agents.ToolVersions SET DefinitionOperationKey = N'other_op' WHERE ToolVersionId = @V;", ("@V", v1))).Number);
        Assert.Equal(50331, (await FailsAsync("UPDATE agents.ToolVersions SET MaxRecordsPerCall = 3 WHERE ToolVersionId = @V;", ("@V", v1))).Number);
    }

    /// <summary>S5 / C30: FixedParametersJson must be a JSON object (ISJSON, at most 8,192 characters) on a definition-backed tool only; it is frozen at publish (a change in the publishing UPDATE is 50332) and a Published version refuses any change (50331).</summary>
    [Fact]
    public async Task S5_FixedParametersJson_IsValidatedAndFrozenAtPublish()
    {
        var a = await ArrangeAsync();
        var v1 = await PinnedAsync(a);

        Assert.Equal(547, (await FailsAsync("UPDATE agents.ToolVersions SET FixedParametersJson = N'not json' WHERE ToolVersionId = @V;", ("@V", v1))).Number);
        Assert.Equal(547, (await FailsAsync("UPDATE agents.ToolVersions SET FixedParametersJson = N'[1,2]' WHERE ToolVersionId = @V;", ("@V", v1))).Number);
        Assert.Equal(547, (await FailsAsync("UPDATE agents.ToolVersions SET FixedParametersJson = @J WHERE ToolVersionId = @V;", ("@J", "{\"a\":\"" + new string('x', 9000) + "\"}"), ("@V", v1))).Number);
        await ExecAsync("UPDATE agents.ToolVersions SET FixedParametersJson = N'{\"verbose\":true}' WHERE ToolVersionId = @V;", ("@V", v1)); // a Draft may change it

        // a legacy tool (no pin) cannot carry fixed parameters
        var legacy = await InsertToolVersionAsync(await NewToolAsync(a.F.TenantId), a.F.Maker, null, null, null, "request", config: "{\"url\":\"https://example.test/api\"}");
        Assert.Equal(547, (await FailsAsync("UPDATE agents.ToolVersions SET FixedParametersJson = N'{}' WHERE ToolVersionId = @V;", ("@V", legacy))).Number);

        // the publishing UPDATE may not change it, and after publish nothing may
        Assert.Equal(50332, (await FailsAsync(
            "UPDATE tv SET Status = 'Published', PublishedBy = @U, PublishedAt = SYSUTCDATETIME(), CapturedToolName = t.Name, CapturedToolDescription = t.Description, FixedParametersJson = N'{\"verbose\":false}' FROM agents.ToolVersions tv INNER JOIN agents.Tools t ON t.ToolId = tv.ToolId WHERE tv.ToolVersionId = @V;",
            ("@U", a.F.Checker), ("@V", v1))).Number);
        await PublishToolVersionAsync(v1, a.F.Checker);
        Assert.Equal(50331, (await FailsAsync("UPDATE agents.ToolVersions SET FixedParametersJson = N'{\"verbose\":false}' WHERE ToolVersionId = @V;", ("@V", v1))).Number);
        Assert.Equal(50331, (await FailsAsync("UPDATE agents.ToolVersions SET FixedParametersJson = NULL WHERE ToolVersionId = @V;", ("@V", v1))).Number);
        Assert.Equal(1, await ScalarAsync("SELECT COUNT(*) FROM agents.ToolVersions WHERE ToolVersionId = @V AND FixedParametersJson = N'{\"verbose\":true}';", ("@V", v1)));
    }

    /// <summary>A Draft tool version can be re-pointed to another connection of the same definition (the maker edits before publishing).</summary>
    [Fact]
    public async Task C25_DraftToolVersion_CanChangeConnection()
    {
        var a = await ArrangeAsync();
        var other = await NewConnectionAsync(a.F.TenantId, a.DefinitionId, a.F.Maker);
        var v = await PinnedAsync(a);
        await ExecAsync("UPDATE agents.ToolVersions SET ConnectionId = @C WHERE ToolVersionId = @V;", ("@C", other), ("@V", v));
    }

    /// <summary>C34: the tool-level cap is NULL or 1..1000 and only allowed on a definition tool.</summary>
    [Fact]
    public async Task C34_ToolMaxRecordsPerCall_Between1And1000_OnlyOnDefinitionTools()
    {
        var a = await ArrangeAsync();
        foreach (var bad in new[] { 0, -5, 1001 })
        {
            var tool = await NewToolAsync(a.F.TenantId);
            var error = await Assert.ThrowsAsync<SqlException>(() => InsertToolVersionAsync(tool, a.F.Maker, a.VersionId, a.ConnectionId, "list_items", "definition", cap: bad));
            Assert.Equal(547, error.Number);
        }

        foreach (var good in new[] { 1, 5, 1000 })
        {
            await InsertToolVersionAsync(await NewToolAsync(a.F.TenantId), a.F.Maker, a.VersionId, a.ConnectionId, "list_items", "definition", cap: good);
        }

        var legacyTool = await NewToolAsync(a.F.TenantId);
        var legacy = await Assert.ThrowsAsync<SqlException>(() => InsertToolVersionAsync(legacyTool, a.F.Maker, null, null, null, "request", config: "{\"url\":\"https://example.test/api\"}", cap: 5));
        Assert.Equal(547, legacy.Number);
    }

    // ---------------------------------------------------------------------------------------------------- artifacts

    /// <summary>Takes the fixed Test Main tenant and creates a project, a run and a Pending artifact (removed by id when the test process ends).</summary>
    private static async Task<(ConnectorFixture F, Guid ProjectId, Guid RunId, Guid ArtifactId)> ArtifactArrangeAsync()
    {
        var f = await NewFixtureAsync();
        var project = await CreateProjectAsync(f.TenantId, f.Maker);
        var run = await NewRunAsync(f.TenantId, f.Maker);
        var artifact = await NewPendingArtifactAsync(f.TenantId, project, run);
        return (f, project, run, artifact);
    }

    /// <summary>The state machine moves forward only; Committed needs the crypto columns (C39).</summary>
    [Fact]
    public async Task C39_ArtifactState_ForwardOnlyAndCommittedNeedsCrypto()
    {
        var (_, _, _, id) = await ArtifactArrangeAsync();

        Assert.Equal(547, (await FailsAsync("UPDATE artifacts.Artifacts SET State = N'Committed' WHERE ArtifactId = @A;", ("@A", id))).Number);
        await CommitArtifactAsync(id);
        Assert.Equal(50383, (await FailsAsync("UPDATE artifacts.Artifacts SET State = N'Pending' WHERE ArtifactId = @A;", ("@A", id))).Number);

        await ExecAsync("UPDATE artifacts.Artifacts SET State = N'Deleted', DeletedAt = SYSUTCDATETIME() WHERE ArtifactId = @A;", ("@A", id));
        Assert.Equal(50383, (await FailsAsync("UPDATE artifacts.Artifacts SET State = N'Committed', DeletedAt = NULL WHERE ArtifactId = @A;", ("@A", id))).Number);
        Assert.Equal(50383, (await FailsAsync("UPDATE artifacts.Artifacts SET State = N'Pending', DeletedAt = NULL WHERE ArtifactId = @A;", ("@A", id))).Number);
    }

    /// <summary>A Pending artifact can be deleted directly (crash before commit), and DeletedAt must match the state.</summary>
    [Fact]
    public async Task C39_PendingToDeleted_IsAllowed_DeletedAtMustMatch()
    {
        var (_, _, _, id) = await ArtifactArrangeAsync();
        Assert.Equal(547, (await FailsAsync("UPDATE artifacts.Artifacts SET State = N'Deleted' WHERE ArtifactId = @A;", ("@A", id))).Number);
        Assert.Equal(547, (await FailsAsync("UPDATE artifacts.Artifacts SET DeletedAt = SYSUTCDATETIME() WHERE ArtifactId = @A;", ("@A", id))).Number);
        await ExecAsync("UPDATE artifacts.Artifacts SET State = N'Deleted', DeletedAt = SYSUTCDATETIME() WHERE ArtifactId = @A;", ("@A", id));
    }

    /// <summary>Identity columns never change; the ciphertext hash and content nonce freeze at commit; the rewrap columns stay editable.</summary>
    [Fact]
    public async Task C39_ArtifactIdentityAndCommittedContent_AreFrozen()
    {
        var (_, _, _, id) = await ArtifactArrangeAsync();
        foreach (var set in new[] { "SizeBytes = 1", "RecordCount = 1", "NodeKey = NEWID()", "CreatedAt = DATEADD(DAY, 1, CreatedAt)", "ProjectId = NULL", "ToolVersionId = NULL, RunId = NEWID()" })
        {
            var error = await Assert.ThrowsAnyAsync<SqlException>(() => ExecAsync($"UPDATE artifacts.Artifacts SET {set} WHERE ArtifactId = @A;", ("@A", id)));
            Assert.Contains(error.Number, new[] { 50382, 547 });
        }

        await CommitArtifactAsync(id);
        Assert.Equal(50382, (await FailsAsync("UPDATE artifacts.Artifacts SET CiphertextSha256 = REPLICATE('b', 64) WHERE ArtifactId = @A;", ("@A", id))).Number);
        Assert.Equal(50382, (await FailsAsync("UPDATE artifacts.Artifacts SET ContentNonce = 0x010101010101010101010101 WHERE ArtifactId = @A;", ("@A", id))).Number);
        Assert.Equal(50382, (await FailsAsync("UPDATE artifacts.Artifacts SET SizeBytes = 5 WHERE ArtifactId = @A;", ("@A", id))).Number);
        await ExecAsync("UPDATE artifacts.Artifacts SET KekId = N'k2', WrappedDek = 0x0102, DekNonce = 0x0A0A0A0A0A0A0A0A0A0A0A0A WHERE ArtifactId = @A;", ("@A", id));
    }

    /// <summary>The run, project and tool version of an artifact must belong to the artifact's tenant (50381).</summary>
    [Fact]
    public async Task C39_ArtifactMustMatchTenantOfRunProjectAndTool()
    {
        var a = await NewFixtureAsync();
        await using var secondTenant = await HoldSecondTenantAsync();
        var b = await NewFixtureAsync(FixedTestData.TestSettings);
        var runA = await NewRunAsync(a.TenantId, a.Maker);
        var runB = await NewRunAsync(b.TenantId, b.Maker);
        var projectA = await CreateProjectAsync(a.TenantId, a.Maker);

        Assert.Equal(50381, (await Assert.ThrowsAsync<SqlException>(() => NewPendingArtifactAsync(b.TenantId, null, runA))).Number);
        Assert.Equal(50381, (await Assert.ThrowsAsync<SqlException>(() => NewPendingArtifactAsync(b.TenantId, projectA, runB))).Number);

        await EnsureDefinitionOperationAsync();
        var toolA = await NewToolAsync(a.TenantId);
        var toolVersionA = await InsertToolVersionAsync(toolA, a.Maker, null, null, null, null);
        var crossTool = await FailsAsync(
            "INSERT INTO artifacts.Artifacts (TenantId, RunId, NodeKey, ToolVersionId, SizeBytes, RecordCount, ExpiresAt) VALUES (@T, @R, NEWID(), @V, 1, 1, DATEADD(DAY, 1, SYSUTCDATETIME()));",
            ("@T", b.TenantId), ("@R", runB), ("@V", toolVersionA));
        Assert.Equal(50381, crossTool.Number);

        await ExecAsync(
            "INSERT INTO artifacts.Artifacts (TenantId, ProjectId, RunId, NodeKey, ToolVersionId, SizeBytes, RecordCount, ExpiresAt) VALUES (@T, @P, @R, NEWID(), @V, 1, 1, DATEADD(DAY, 1, SYSUTCDATETIME()));",
            ("@T", a.TenantId), ("@P", projectA), ("@R", runA), ("@V", toolVersionA));
    }

    /// <summary>Size, record count, content type, state and expiry CHECKs (C34, C41).</summary>
    [Theory]
    [InlineData("SizeBytes = 16777217")]
    [InlineData("SizeBytes = -1")]
    [InlineData("RecordCount = 1001")]
    [InlineData("RecordCount = -1")]
    [InlineData("ContentType = N'text/csv'")]
    [InlineData("State = N'Bogus'")]
    [InlineData("ExpiresAt = DATEADD(DAY, -1, CreatedAt)")]
    [InlineData("CiphertextSha256 = REPLICATE('Z', 64)")]
    [InlineData("DekNonce = 0x0102")]
    public async Task C41_ArtifactChecks(string setClause)
    {
        var (_, _, _, id) = await ArtifactArrangeAsync();
        var error = await Assert.ThrowsAnyAsync<SqlException>(() => ExecAsync($"UPDATE artifacts.Artifacts SET {setClause} WHERE ArtifactId = @A;", ("@A", id)));
        Assert.Equal(547, error.Number);
    }

    /// <summary>Boundary values of the size and record count are accepted.</summary>
    [Fact]
    public async Task C41_ArtifactBoundaryValues_AreAccepted()
    {
        var f = await NewFixtureAsync();
        var run = await NewRunAsync(f.TenantId, f.Maker);
        await ExecAsync(
            "INSERT INTO artifacts.Artifacts (TenantId, RunId, NodeKey, SizeBytes, RecordCount, ExpiresAt) VALUES (@T, @R, NEWID(), 16777216, 1000, DATEADD(DAY, 1, SYSUTCDATETIME())), (@T, @R, NEWID(), 0, 0, DATEADD(DAY, 1, SYSUTCDATETIME()));",
            ("@T", f.TenantId), ("@R", run));
    }

    /// <summary>Retention is 1..365 days and one row per tenant (C50).</summary>
    [Fact]
    public async Task C50_RetentionDaysCheckAndOneRowPerTenant()
    {
        // One settings row per tenant is whole-tenant state, so the test holds Test Settings and Test Isolation (the purge at release removes the rows it commits).
        await using var hold = await TestTenantHold.AcquireAsync(withOther: true);
        var f = await NewFixtureAsync(FixedTestData.TestSettings);
        const string insert = "INSERT INTO artifacts.TenantArtifactSettings (TenantId, RetentionDays) VALUES (@T, @D);";
        Assert.Equal(547, (await FailsAsync(insert, ("@T", f.TenantId), ("@D", 0))).Number);
        Assert.Equal(547, (await FailsAsync(insert, ("@T", f.TenantId), ("@D", 366))).Number);
        await ExecAsync(insert, ("@T", f.TenantId), ("@D", 1));
        Assert.Equal(2627, (await FailsAsync(insert, ("@T", f.TenantId), ("@D", 30))).Number);
        await ExecAsync("UPDATE artifacts.TenantArtifactSettings SET RetentionDays = 365 WHERE TenantId = @T;", ("@T", f.TenantId));

        var other = await NewFixtureAsync(FixedTestData.TestIsolation);
        await ExecAsync(insert, ("@T", other.TenantId), ("@D", 365));
    }

    /// <summary>The access log takes valid rows, refuses a bad outcome and a cross-tenant artifact reference (C48).</summary>
    [Fact]
    public async Task C48_AccessLog_AcceptsValidRows_RefusesBadOnes()
    {
        var (f, _, _, id) = await ArtifactArrangeAsync();
        const string insert = "INSERT INTO artifacts.ArtifactAccessLog (ArtifactId, TenantId, UserId, Outcome) VALUES (@A, @T, @U, @O);";
        foreach (var outcome in new[] { "Granted", "Denied", "IntegrityFailed" })
        {
            await ExecAsync(insert, ("@A", id), ("@T", f.TenantId), ("@U", f.Maker), ("@O", outcome));
        }

        Assert.Equal(547, (await FailsAsync(insert, ("@A", id), ("@T", f.TenantId), ("@U", f.Maker), ("@O", "Whatever"))).Number);
        var other = await NewFixtureAsync(FixedTestData.AcmeCorp);
        Assert.Equal(547, (await FailsAsync(insert, ("@A", id), ("@T", other.TenantId), ("@U", other.Maker), ("@O", "Granted"))).Number);
        Assert.Equal(3, await ScalarAsync("SELECT COUNT(*) FROM artifacts.ArtifactAccessLog WHERE ArtifactId = @A;", ("@A", id)));
    }

    // ---------------------------------------------------------------------------------------------------- permissions

    /// <summary>Each seeded permission is held by exactly the roles the threat model names, and by no other role (D10).</summary>
    [Fact]
    public async Task D10_PermissionSeeds_PerRole()
    {
        var expected = new Dictionary<string, string[]>
        {
            ["connectors.manage"] = new[] { "Admin" },
            ["connectors.publish"] = new[] { "Admin", "Approver" }, // Approver joined in migration 0062
            ["artifacts.download"] = new[] { "Admin", "Author", "Project Owner" },
        };

        foreach (var (code, roles) in expected)
        {
            Assert.Equal(1, await ScalarAsync("SELECT COUNT(*) FROM tenancy.Permissions WHERE Code = @C;", ("@C", code)));
            var holders = await HoldersAsync(code);
            Assert.Equal(roles.OrderBy(x => x), holders.OrderBy(x => x));
        }
    }

    /// <summary>Lists the role names holding a permission code.</summary>
    private static async Task<List<string>> HoldersAsync(string code)
    {
        var names = new List<string>();
        await using var connection = new SqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT r.Name FROM tenancy.RolePermissions rp INNER JOIN tenancy.Roles r ON r.RoleId = rp.RoleId INNER JOIN tenancy.Permissions p ON p.PermissionId = rp.PermissionId WHERE p.Code = @C;";
        command.Parameters.AddWithValue("@C", code);
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            names.Add(reader.GetString(0));
        }

        return names;
    }
}
