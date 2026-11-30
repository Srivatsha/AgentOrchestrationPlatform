// File: ProjectConnectionLinkCarryOverTests.cs
// build-project-connections A2: proves migration 0070 (the carry-over of current usage into project links) against the real database. A tenant is seeded with the usage the brief names,
// the 0070 script file is executed exactly as the migration tool does, and every expected link is checked once, with the right login and frozen pair, and a second run adds nothing.
// Workflow graphs are written through the registry's own GraphDocumentJsonMapper, so the test covers the real serialized shape (property names and casing) the script reads.
// The script is global (it carries over every tenant), so the assertions look only at this test's own tenant.

using Microsoft.Data.SqlClient;
using Xunit;
using static AgentPlatform.AgentCatalog.Tests.Integration.CatalogTestSupport;
using static AgentPlatform.AgentCatalog.Tests.Integration.ProjectLinkTestSupport;

namespace AgentPlatform.AgentCatalog.Tests.Integration;

/// <summary>Integration tests for migration 0070 (idempotent carry-over, SE-P09 declaration rules, CredentialKind backfill).</summary>
[Collection(SchemaMutatingCollection.Name)]
public sealed class ProjectConnectionLinkCarryOverTests : SettingsTenantTests
{
    /// <summary>One live link with its approved revision.</summary>
    private sealed record LinkRow(Guid LinkId, string Origin, Guid? AssetId, string? TargetType, string? ScopeName, string ChangeKind, string Status, string DataScope, Guid? RequestedBy, Guid? DecidedBy, Guid? Pointer, Guid RevisionId);

    /// <summary>Reads the live links of (tenant, connection, project).</summary>
    /// <param name="tenantId">Tenant.</param>
    /// <param name="connectionId">Connection.</param>
    /// <param name="projectId">Project, or null for "outside a project".</param>
    /// <returns>The live links with their approved revision.</returns>
    private static async Task<List<LinkRow>> LinksAsync(Guid tenantId, Guid connectionId, Guid? projectId)
    {
        await using var connection = new SqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText =
            @"SELECT l.LinkId, l.Origin, r.CredentialAssetId, r.CredentialTargetType, r.CredentialScopeName, r.ChangeKind, r.Status, r.DataScope, r.RequestedBy, r.DecidedBy, l.ApprovedRevisionId, r.RevisionId
              FROM connectors.ProjectConnectionLinks l
              INNER JOIN connectors.ProjectConnectionLinkRevisions r ON r.LinkId = l.LinkId
              WHERE l.TenantId = @T AND l.ConnectionId = @C AND l.RemovedAt IS NULL AND ((@P IS NULL AND l.ProjectId IS NULL) OR l.ProjectId = @P);";
        command.Parameters.AddWithValue("@T", tenantId);
        command.Parameters.AddWithValue("@C", connectionId);
        command.Parameters.AddWithValue("@P", (object?)projectId ?? DBNull.Value);
        var rows = new List<LinkRow>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            rows.Add(new LinkRow(
                reader.GetGuid(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetGuid(2), reader.IsDBNull(3) ? null : reader.GetString(3), reader.IsDBNull(4) ? null : reader.GetString(4),
                reader.GetString(5), reader.GetString(6), reader.GetString(7), reader.IsDBNull(8) ? null : reader.GetGuid(8), reader.IsDBNull(9) ? null : reader.GetGuid(9),
                reader.IsDBNull(10) ? null : reader.GetGuid(10), reader.GetGuid(11)));
        }

        return rows;
    }

    /// <summary>Asserts exactly one live carried-over link exists for the key, in the exact shape the brief names, and returns it.</summary>
    private static async Task<LinkRow> OneCarriedOverAsync(Guid tenantId, Guid connectionId, Guid? projectId)
    {
        var rows = await LinksAsync(tenantId, connectionId, projectId);
        var row = Assert.Single(rows);
        Assert.Equal("CarriedOver", row.Origin);
        Assert.Equal("CarriedOver", row.ChangeKind);
        Assert.Equal("Approved", row.Status);
        Assert.Equal("All", row.DataScope);
        Assert.Null(row.RequestedBy);
        Assert.Null(row.DecidedBy);
        Assert.Equal(row.RevisionId, row.Pointer);
        return row;
    }

    /// <summary>Counts the live links of the tenant.</summary>
    private static Task<long> LinkCountAsync(Guid tenantId) =>
        ScalarAsync("SELECT COUNT(*) FROM connectors.ProjectConnectionLinks WHERE TenantId = @T;", ("@T", tenantId));

    /// <summary>The whole carry-over: workflow pins through agents and tool.run, intakes, declarations (SE-P09), the login choice, the created login, CredentialKind, and idempotence.</summary>
    [Fact]
    public async Task Migration0070_CarriesOverEveryKindOfUsage_Once()
    {
        var w = await NewWorldAsync(HeldTenant);
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var sqlScope = "sql" + suffix;
        var httpScope = "http" + suffix;
        var mailScope = "mail" + suffix;
        var declScope = "decl" + suffix;
        var ambScope = "amb" + suffix;
        var graphScope = "grp" + suffix;

        // 1. A project workflow pinning an agent that has a SQL Server tool (the agent id written without dashes, the second with braces: any Guid.TryParse form is stored as sent).
        var cSql = await NewConnectionWithPairAsync(w, "Relational", sqlScope);
        var older = await NewCredentialAssetAsync(w.TenantId, null, "Relational", sqlScope, DateTime.UtcNow.AddDays(-30), "older-" + suffix);
        var newer = await NewCredentialAssetAsync(w.TenantId, null, "Relational", sqlScope, DateTime.UtcNow.AddDays(-1), "newer-" + suffix);
        await NewCredentialAssetAsync(w.TenantId, w.ProjectA, "Relational", sqlScope, DateTime.UtcNow.AddDays(-60), "projectlogin-" + suffix); // older still, but tenant-level wins
        var (_, sqlToolVersion) = await NewToolOnConnectionAsync(w, cSql);
        var (_, agentVersion) = await NewAgentWithToolsAsync(w, sqlToolVersion);
        await NewWorkflowAsync(w, w.ProjectA, PinGraph("agent.invoke", "AgentVersionId", agentVersion.ToString("N")));
        await NewWorkflowAsync(w, w.ProjectB, PinGraph("agent.invoke", "AgentVersionId", "{" + agentVersion.ToString("D").ToUpperInvariant() + "}"), "Promoted");

        // 2. An ungrouped workflow with a tool.run step on an HTTP tool; the connection has a login pair but no asset: one is created, and its name clashes with an existing one.
        var httpName = "erp-http-" + suffix;
        var cHttp = await NewConnectionWithPairAsync(w, "HttpApi", httpScope, name: httpName);
        await NewCredentialAssetAsync(w.TenantId, null, "Relational", "other" + suffix, name: httpName + " login");
        var (_, httpToolVersion) = await NewToolOnConnectionAsync(w, cHttp);
        await NewWorkflowAsync(w, null, PinGraph("tool.run", "ToolVersionId", httpToolVersion.ToString("D")));

        // 3. An email intake (project B) on a mailbox connection whose only login asset belongs to project B.
        var cMail = await NewConnectionWithPairAsync(w, "Mailbox", mailScope);
        var mailAsset = await NewCredentialAssetAsync(w.TenantId, w.ProjectB, "Mailbox", mailScope);
        await NewIntakeAsync(w, w.ProjectB, cMail);

        // 4. Declaration only (SE-P09): exactly one connection has the pair and the graph names none -> a link; two connections share a pair -> nothing written.
        var cDecl = await NewConnectionWithPairAsync(w, "Relational", declScope);
        var (_, declVersion) = await NewWorkflowAsync(w, w.ProjectA, null, "Promoted");
        await DeclareScopeAsync(declVersion, "Relational", declScope.ToUpperInvariant()); // the scope matches case-insensitively
        var cAmb1 = await NewConnectionWithPairAsync(w, "Relational", ambScope);
        var cAmb2 = await NewConnectionWithPairAsync(w, "Relational", ambScope);
        await DeclareScopeAsync(declVersion, "Relational", ambScope);

        // 5. A connection with no credential pair used through tool.run: a link with no login.
        var cNoPair = await NewConnectionWithPairAsync(w, null, null);
        var (_, noPairTool) = await NewToolOnConnectionAsync(w, cNoPair);
        await NewWorkflowAsync(w, w.ProjectA, PinGraph("tool.run", "ToolVersionId", noPairTool.ToString("D")));

        // 6. Deleted workflows: only a version a non-terminal run still references keeps its evidence.
        var cDeletedPlain = await NewConnectionWithPairAsync(w, null, null);
        var cDeletedRunning = await NewConnectionWithPairAsync(w, null, null);
        var cDeletedDone = await NewConnectionWithPairAsync(w, null, null);
        foreach (var (conn, run) in new[] { (cDeletedPlain, (string?)null), (cDeletedRunning, "Running"), (cDeletedDone, "Completed") })
        {
            var (_, tv) = await NewToolOnConnectionAsync(w, conn);
            var (_, version) = await NewWorkflowAsync(w, w.ProjectA, PinGraph("tool.run", "ToolVersionId", tv.ToString("D")), "Promoted", deleted: true);
            if (run is not null)
            {
                await NewRunOfAsync(w, version, run);
            }
        }

        // 7. A connection with no Active revision is not carried over.
        var cDraftOnly = await NewConnectionWithPairAsync(w, null, null, activate: false);
        var (_, draftTool) = await NewToolOnConnectionAsync(w, cDraftOnly);
        await NewWorkflowAsync(w, w.ProjectA, PinGraph("tool.run", "ToolVersionId", draftTool.ToString("D")));

        // 8. The graph names connection G1 for a pair that G2 also has, and the version declares it: the graph wins, nothing is written for G2.
        var cG1 = await NewConnectionWithPairAsync(w, "Relational", graphScope);
        var cG2 = await NewConnectionWithPairAsync(w, "Relational", graphScope);
        var (_, g1Tool) = await NewToolOnConnectionAsync(w, cG1);
        var (_, g1Version) = await NewWorkflowAsync(w, w.ProjectB, PinGraph("tool.run", "ToolVersionId", g1Tool.ToString("D")), "Promoted");
        await DeclareScopeAsync(g1Version, "Relational", graphScope);

        // 9. A login that is a tenant-registered scope gets the UsernamePassword kind; others stay NULL.
        await ExecAsync("INSERT INTO security.TenantCredentialScopes (TenantId, TargetType, ScopeName, CreatedBy) VALUES (@T, N'Relational', @S, @U);", ("@T", w.TenantId), ("@S", sqlScope), ("@U", w.Maker));

        await RunMigrationScriptAsync("0070_");

        // 1. project A and project B links on the SQL connection use the OLDEST tenant-level login with the connection's own pair
        foreach (var project in new[] { w.ProjectA, w.ProjectB })
        {
            var link = await OneCarriedOverAsync(w.TenantId, cSql, project);
            Assert.Equal(older, link.AssetId);
            Assert.NotEqual(newer, link.AssetId);
            Assert.Equal("Relational", link.TargetType);
            Assert.Equal(sqlScope, link.ScopeName);
        }

        Assert.Empty(await LinksAsync(w.TenantId, cSql, null)); // the SQL connection is not used outside a project

        // 2. the ungrouped link has no project, and its created login is tenant-level, named with the clash suffix, with exactly the connection's pair
        var httpLink = await OneCarriedOverAsync(w.TenantId, cHttp, null);
        Assert.Equal(httpScope, httpLink.ScopeName);
        Assert.Equal(1, await ScalarAsync("SELECT COUNT(*) FROM assets.Assets WHERE AssetId = @A AND TenantId = @T AND ProjectId IS NULL AND AssetTypeId = 5 AND Name = @N AND CredentialTargetType = N'HttpApi' AND CredentialScopeName = @S;",
            ("@A", httpLink.AssetId), ("@T", w.TenantId), ("@N", httpName + " login (2)"), ("@S", httpScope)));
        Assert.Empty(await LinksAsync(w.TenantId, cHttp, w.ProjectA));

        // 3. the intake's link uses the project's own asset and creates none
        var mailLink = await OneCarriedOverAsync(w.TenantId, cMail, w.ProjectB);
        Assert.Equal(mailAsset, mailLink.AssetId);
        Assert.Equal(0, await ScalarAsync("SELECT COUNT(*) FROM assets.Assets WHERE TenantId = @T AND CredentialScopeName = @S AND AssetId <> @A;", ("@T", w.TenantId), ("@S", mailScope), ("@A", mailAsset)));
        Assert.Empty(await LinksAsync(w.TenantId, cMail, w.ProjectA));

        // 4. declaration only
        var declLink = await OneCarriedOverAsync(w.TenantId, cDecl, w.ProjectA);
        Assert.Equal(declScope, declLink.ScopeName); // the revision's own pair, not the declaration's casing
        Assert.Empty(await LinksAsync(w.TenantId, cAmb1, w.ProjectA));
        Assert.Empty(await LinksAsync(w.TenantId, cAmb2, w.ProjectA));

        // 5. no pair: a link with no login and no pair
        var noPair = await OneCarriedOverAsync(w.TenantId, cNoPair, w.ProjectA);
        Assert.Null(noPair.AssetId);
        Assert.Null(noPair.TargetType);
        Assert.Null(noPair.ScopeName);

        // 6. deleted workflows
        Assert.Empty(await LinksAsync(w.TenantId, cDeletedPlain, w.ProjectA));
        await OneCarriedOverAsync(w.TenantId, cDeletedRunning, w.ProjectA);
        Assert.Empty(await LinksAsync(w.TenantId, cDeletedDone, w.ProjectA));

        // 7. no Active revision
        Assert.Empty(await LinksAsync(w.TenantId, cDraftOnly, w.ProjectA));

        // 8. graph wins over the declaration
        await OneCarriedOverAsync(w.TenantId, cG1, w.ProjectB);
        Assert.Empty(await LinksAsync(w.TenantId, cG2, w.ProjectB));

        // 9. CredentialKind: the registered scope's asset (the oldest tenant-level one) is UsernamePassword; the created HTTP login stays NULL
        Assert.Equal("UsernamePassword", await KindAsync(older));
        Assert.Null(await KindAsync(httpLink.AssetId!.Value));
        Assert.Null(await KindAsync(mailAsset));

        // idempotent: a second run adds nothing for this tenant, and creates no asset
        var links = await LinkCountAsync(w.TenantId);
        var assets = await ScalarAsync("SELECT COUNT(*) FROM assets.Assets WHERE TenantId = @T;", ("@T", w.TenantId));
        await RunMigrationScriptAsync("0070_");
        Assert.Equal(links, await LinkCountAsync(w.TenantId));
        Assert.Equal(assets, await ScalarAsync("SELECT COUNT(*) FROM assets.Assets WHERE TenantId = @T;", ("@T", w.TenantId)));

        // a link the owner removed is not resurrected by a re-run
        await ExecAsync("UPDATE connectors.ProjectConnectionLinks SET RemovedBy = @U, RemovedAt = SYSUTCDATETIME() WHERE LinkId = @L;", ("@U", w.Maker), ("@L", mailLink.LinkId));
        await RunMigrationScriptAsync("0070_");
        Assert.Empty(await LinksAsync(w.TenantId, cMail, w.ProjectB));
        Assert.Equal(links, await LinkCountAsync(w.TenantId));

        // the insert guard is enabled again after the script (SE-P06)
        Assert.Equal(0, await ScalarAsync("SELECT is_disabled FROM sys.triggers WHERE name = N'TR_ProjectConnectionLinkRevisions_InsertGuard';"));
    }

    /// <summary>The graph read understands the shape the registry serializes: only agent.invoke and tool.run nodes count, property names are case-sensitive, and a bad graph is ignored.</summary>
    [Fact]
    public async Task Migration0070_ReadsTheRealGraphShape_AndIgnoresOtherNodesAndBadJson()
    {
        var w = await NewWorldAsync(HeldTenant);
        var c = await NewConnectionWithPairAsync(w, null, null);
        var (_, tv) = await NewToolOnConnectionAsync(w, c);
        var (_, av) = await NewAgentWithToolsAsync(w, tv);

        // The canonical stored form (read back from the table to prove its shape before the script reads it).
        var (_, canonical) = await NewWorkflowAsync(w, w.ProjectA, PinGraph("agent.invoke", "AgentVersionId", av.ToString("D")));
        var json = await StringOfAsync("SELECT GraphDocument FROM registry.WorkflowVersions WHERE WorkflowVersionId = @V;", ("@V", canonical));
        Assert.StartsWith("{\"StartNodeId\":\"n1\",\"Nodes\":[{\"NodeId\":\"n1\",\"NodeType\":\"agent.invoke\",\"DisplayName\":\"pin\",\"Properties\":{\"AgentVersionId\":\"" + av.ToString("D") + "\"}}", json);
        Assert.Contains("\"Edges\":[{\"EdgeId\":\"e1\",\"FromNodeId\":\"n1\",\"ToNodeId\":\"end\",\"ConditionType\":\"Always\"}]", json);

        // Other node types carrying the same property names do not count; a lower-case property name does not match (the registry compares ordinally).
        var cOther = await NewConnectionWithPairAsync(w, null, null);
        var (_, otherTool) = await NewToolOnConnectionAsync(w, cOther);
        await NewWorkflowAsync(w, w.ProjectB, PinGraph("toolkit.http", "ToolVersionId", otherTool.ToString("D")));
        await NewWorkflowAsync(w, w.ProjectB, PinGraph("tool.run", "toolVersionId", otherTool.ToString("D")));

        // A graph that is not JSON can never run and contributes nothing (the column accepts any text).
        var cBad = await NewConnectionWithPairAsync(w, null, null);
        var (_, badTool) = await NewToolOnConnectionAsync(w, cBad);
        var (_, badVersion) = await NewWorkflowAsync(w, w.ProjectB, null);
        await ExecAsync("UPDATE registry.WorkflowVersions SET GraphDocument = @G WHERE WorkflowVersionId = @V;", ("@G", "not json tool.run " + badTool.ToString("D")), ("@V", badVersion));

        await RunMigrationScriptAsync("0070_");

        await OneCarriedOverAsync(w.TenantId, c, w.ProjectA);
        Assert.Empty(await LinksAsync(w.TenantId, cOther, w.ProjectB));
        Assert.Empty(await LinksAsync(w.TenantId, cBad, w.ProjectB));
    }

    /// <summary>A second carried-over login for one connection shares the asset the script created, and a link of a different project to the same connection is a different key.</summary>
    [Fact]
    public async Task Migration0070_CreatesOneLoginPerConnection_SharedByItsLinks()
    {
        var w = await NewWorldAsync(HeldTenant);
        var scope = FixedTestData.UniqueName("shared");
        var c = await NewConnectionWithPairAsync(w, "Browser", scope);
        var (_, tv) = await NewToolOnConnectionAsync(w, c);
        await NewWorkflowAsync(w, w.ProjectA, PinGraph("tool.run", "ToolVersionId", tv.ToString("D")));
        await NewWorkflowAsync(w, w.ProjectB, PinGraph("tool.run", "ToolVersionId", tv.ToString("D")));
        await NewWorkflowAsync(w, null, PinGraph("tool.run", "ToolVersionId", tv.ToString("D")));

        await RunMigrationScriptAsync("0070_");

        var a = await OneCarriedOverAsync(w.TenantId, c, w.ProjectA);
        var b = await OneCarriedOverAsync(w.TenantId, c, w.ProjectB);
        var none = await OneCarriedOverAsync(w.TenantId, c, null);
        Assert.NotNull(a.AssetId);
        Assert.Equal(a.AssetId, b.AssetId);
        Assert.Equal(a.AssetId, none.AssetId);
        Assert.Equal(1, await ScalarAsync("SELECT COUNT(*) FROM assets.Assets WHERE TenantId = @T AND CredentialScopeName = @S;", ("@T", w.TenantId), ("@S", scope)));
        Assert.Equal(3, await LinkCountAsync(w.TenantId));
    }

    /// <summary>Reads the CredentialKind of an asset.</summary>
    private static Task<string?> KindAsync(Guid assetId) =>
        StringOfAsync("SELECT CredentialKind FROM assets.Assets WHERE AssetId = @A;", ("@A", assetId))!;

    /// <summary>Runs a query returning one nullable string.</summary>
    private static async Task<string?> StringOfAsync(string sql, params (string Name, object? Value)[] parameters)
    {
        await using var connection = new SqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        var value1 = await command.ExecuteScalarAsync();
        return value1 is null or DBNull ? null : (string)value1;
    }
}
