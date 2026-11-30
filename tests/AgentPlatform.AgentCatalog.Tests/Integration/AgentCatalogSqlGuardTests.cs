// File: AgentCatalogSqlGuardTests.cs
// Proves the integrity rules hold in SQL Server ITSELF, by writing with raw SQL that bypasses every
// service: a Published version cannot be updated, deleted or have its tool links changed; a Draft
// cannot be published with changed content, with an unpublished tool, or by its author when a tool
// writes or needs a credential scope; a link cannot cross tenants; a tool cannot name an unregistered
// connector; the credential target type and scope are both set or both null; there is one draft per
// agent; and JSON columns must be JSON. (Condition C4: a trigger, because one app_role cannot be
// granted UPDATE per row.)

using Microsoft.Data.SqlClient;
using Xunit;
using static AgentPlatform.AgentCatalog.Tests.Integration.CatalogTestSupport;

namespace AgentPlatform.AgentCatalog.Tests.Integration;

/// <summary>Direct-SQL tests of the catalog's triggers and constraints; see the file header.</summary>
public sealed class AgentCatalogSqlGuardTests
{
    /// <summary>Publishes a tool version the way the store does: status fields plus the captured name and description.</summary>
    private const string PublishToolSql =
        "UPDATE tv SET Status = 'Published', PublishedBy = @U, PublishedAt = SYSUTCDATETIME(), CapturedToolName = t.Name, CapturedToolDescription = t.Description FROM agents.ToolVersions tv INNER JOIN agents.Tools t ON t.ToolId = tv.ToolId WHERE tv.ToolVersionId = @V;";

    /// <summary>The rows a guard test needs: a tenant, two users and an agent in that tenant.</summary>
    private sealed record Seed(Guid TenantId, Guid UserId, Guid OtherUserId, Guid AgentId);

    /// <summary>Takes the fixed Test Main tenant (or Acme Corp), two fixed users and creates one agent owned by the first user (removed by id when the test process ends).</summary>
    /// <param name="foreign">True to seed in Acme Corp, so a published row the test needs can live in Test Main (whose "tst-" rows the cleanup script removes) while Acme keeps only drafts.</param>
    /// <returns>The ids of what was created.</returns>
    private static async Task<Seed> SeedAsync(bool foreign = false)
    {
        var tenantId = foreign ? await OtherTenantAsync() : await MainTenantAsync();
        var user = FixedUser(0);
        var other = FixedUser(1);
        var agentId = Guid.NewGuid();
        await ExecAsync(
            "INSERT INTO agents.Agents (AgentId, TenantId, Name, OwnerUserId) VALUES (@A, @T, @N, @U);",
            ("@A", agentId), ("@T", tenantId), ("@N", FixedTestData.UniqueName("sql-guard")), ("@U", user));
        TrackAgent(agentId);
        return new Seed(tenantId, user, other, agentId);
    }

    /// <summary>Inserts a tool and one version of it, as a Draft and then (for "Published") promoted by an UPDATE, because SQL refuses an insert that is already Published.</summary>
    /// <param name="tenantId">Tenant that owns the tool.</param>
    /// <param name="user">Author, and publisher when promoted.</param>
    /// <param name="status">"Draft" or "Published".</param>
    /// <param name="sideEffect">"ReadOnly" or "Write".</param>
    /// <param name="scope">Credential scope name, or null for none (a target type is set when a scope is).</param>
    /// <param name="publishedBy">Who publishes when promoted; defaults to <paramref name="user"/>.</param>
    /// <returns>The new tool version id.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Insert the tool row with a unique name.
    /// 2. Insert the version as a Draft with no published fields.
    /// 3. When Published was asked for, flip it with the content untouched, copying the tool's name and description onto it as the service does.
    /// </remarks>
    private static async Task<Guid> InsertToolVersionAsync(Guid tenantId, Guid user, string status = "Published", string sideEffect = "ReadOnly", string? scope = null, Guid? publishedBy = null)
    {
        var toolId = Guid.NewGuid();
        var versionId = Guid.NewGuid();
        await ExecAsync("INSERT INTO agents.Tools (ToolId, TenantId, Name, Description) VALUES (@Id, @T, @N, 'd');", ("@Id", toolId), ("@T", tenantId), ("@N", UniqueToolName()));
        TrackTool(toolId);
        await ExecAsync(
            @"INSERT INTO agents.ToolVersions (ToolVersionId, ToolId, VersionNumber, Status, ConnectorType, OperationConfigJson, InputSchemaJson, SideEffect,
                                               CredentialTargetType, CredentialScopeName, AuthoredBy)
              VALUES (@V, @Id, 1, 'Draft', @C, '{}', '{}', @E, @CT, @CS, @U);",
            ("@V", versionId), ("@Id", toolId), ("@C", Connector), ("@E", sideEffect),
            ("@CT", scope is null ? null : "HttpApi"), ("@CS", scope), ("@U", user));
        if (status == "Published")
        {
            await ExecAsync(PublishToolSql, ("@U", publishedBy ?? user), ("@V", versionId));
        }

        return versionId;
    }

    /// <summary>Inserts an agent version as a Draft and then (for "Published") promotes it by an UPDATE, because SQL refuses an insert that is already Published.</summary>
    /// <param name="seed">The seeded tenant, users and agent.</param>
    /// <param name="status">"Draft" or "Published".</param>
    /// <param name="number">The version number.</param>
    /// <param name="authoredBy">Author; defaults to the seed user.</param>
    /// <returns>The new agent version id.</returns>
    private static async Task<Guid> InsertAgentVersionAsync(Seed seed, string status = "Draft", int number = 1, Guid? authoredBy = null)
    {
        var id = Guid.NewGuid();
        await ExecAsync(
            @"INSERT INTO agents.AgentVersions (AgentVersionId, AgentId, VersionNumber, Status, SystemInstructions, ModelAlias, MaxIterations, MaxContextTokens, AuthoredBy)
              VALUES (@V, @A, @N, 'Draft', 'hello', 'standard', 5, 1000, @U);",
            ("@V", id), ("@A", seed.AgentId), ("@N", number), ("@U", authoredBy ?? seed.UserId));
        if (status == "Published")
        {
            await ExecAsync("UPDATE agents.AgentVersions SET Status = 'Published', PublishedBy = @U, PublishedAt = SYSUTCDATETIME() WHERE AgentVersionId = @V;", ("@U", seed.UserId), ("@V", id));
        }

        return id;
    }

    /// <summary>Runs a statement that must be refused by SQL Server and returns the error.</summary>
    /// <param name="sql">The parameterized statement.</param>
    /// <param name="parameters">Name and value pairs; a null value is sent as DBNull.</param>
    /// <returns>The SqlException; the assertion fails when none is thrown.</returns>
    private static async Task<SqlException> FailsAsync(string sql, params (string Name, object? Value)[] parameters) =>
        await Assert.ThrowsAsync<SqlException>(() => ExecAsync(sql, parameters));

    /// <summary>Every column of a Published agent version is frozen, including through a status flip back to Draft.</summary>
    [Fact]
    public async Task PublishedAgentVersion_CannotBeUpdated()
    {
        var seed = await SeedAsync();
        var id = await InsertAgentVersionAsync(seed, "Published");

        Assert.Equal(50321, (await FailsAsync("UPDATE agents.AgentVersions SET SystemInstructions = 'changed' WHERE AgentVersionId = @V;", ("@V", id))).Number);
        Assert.Equal(50321, (await FailsAsync("UPDATE agents.AgentVersions SET MaxIterations = 6 WHERE AgentVersionId = @V;", ("@V", id))).Number);
        Assert.Equal(50321, (await FailsAsync("UPDATE agents.AgentVersions SET ModelAlias = NULL WHERE AgentVersionId = @V;", ("@V", id))).Number);
        Assert.Equal(50321, (await FailsAsync("UPDATE agents.AgentVersions SET AuthoredBy = @U WHERE AgentVersionId = @V;", ("@V", id), ("@U", seed.OtherUserId))).Number);
        var flip = await FailsAsync("UPDATE agents.AgentVersions SET Status = 'Draft', PublishedAt = NULL, PublishedBy = NULL WHERE AgentVersionId = @V;", ("@V", id));
        Assert.Equal(50321, flip.Number);
        Assert.Equal("hello", await ScalarTextAsync("SELECT SystemInstructions FROM agents.AgentVersions WHERE AgentVersionId = @V;", ("@V", id)));
    }

    /// <summary>Reads one text value back, to prove a refused statement left the row unchanged.</summary>
    /// <param name="sql">A single-value SELECT.</param>
    /// <param name="parameters">Name and value pairs.</param>
    /// <returns>The first column of the first row, as text.</returns>
    private static async Task<string> ScalarTextAsync(string sql, params (string Name, object? Value)[] parameters)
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

    /// <summary>A Published agent version cannot be deleted, and its tool links can be neither added nor removed.</summary>
    [Fact]
    public async Task PublishedAgentVersion_CannotBeDeleted_AndItsToolLinksAreFrozen()
    {
        var seed = await SeedAsync();
        var tool = await InsertToolVersionAsync(seed.TenantId, seed.UserId);
        var draft = await InsertAgentVersionAsync(seed);
        await ExecAsync("INSERT INTO agents.AgentVersionTools (AgentVersionId, ToolVersionId) VALUES (@V, @T);", ("@V", draft), ("@T", tool));
        await ExecAsync("UPDATE agents.AgentVersions SET Status = 'Published', PublishedBy = @U, PublishedAt = SYSUTCDATETIME() WHERE AgentVersionId = @V;", ("@U", seed.UserId), ("@V", draft));
        var secondTool = await InsertToolVersionAsync(seed.TenantId, seed.UserId);

        // With links present the foreign key refuses the delete first (547); a published version with no links reaches the trigger.
        Assert.Equal(547, (await FailsAsync("DELETE FROM agents.AgentVersions WHERE AgentVersionId = @V;", ("@V", draft))).Number);
        var linkless = await InsertAgentVersionAsync(seed, "Published", 2);
        Assert.Equal(50325, (await FailsAsync("DELETE FROM agents.AgentVersions WHERE AgentVersionId = @V;", ("@V", linkless))).Number);
        Assert.Equal(50342, (await FailsAsync("INSERT INTO agents.AgentVersionTools (AgentVersionId, ToolVersionId) VALUES (@V, @T);", ("@V", draft), ("@T", secondTool))).Number);
        Assert.Equal(50341, (await FailsAsync("DELETE FROM agents.AgentVersionTools WHERE AgentVersionId = @V;", ("@V", draft))).Number);
        Assert.Equal(1, await ScalarAsync("SELECT COUNT(*) FROM agents.AgentVersionTools WHERE AgentVersionId = @V;", ("@V", draft)));
    }

    /// <summary>A draft becomes Published only with its content untouched.</summary>
    [Fact]
    public async Task PublishingWithChangedContent_IsRefused()
    {
        var seed = await SeedAsync();
        var draft = await InsertAgentVersionAsync(seed);

        var ex = await FailsAsync(
            "UPDATE agents.AgentVersions SET Status = 'Published', PublishedBy = @U, PublishedAt = SYSUTCDATETIME(), SystemInstructions = 'sneaky' WHERE AgentVersionId = @V;",
            ("@U", seed.UserId), ("@V", draft));

        Assert.Equal(50322, ex.Number);
        Assert.Equal("Draft", await ScalarTextAsync("SELECT Status FROM agents.AgentVersions WHERE AgentVersionId = @V;", ("@V", draft)));
    }

    /// <summary>SQL refuses to publish a version that pins a tool version that is still a Draft.</summary>
    [Fact]
    public async Task PublishingWithADraftToolVersion_IsRefused()
    {
        var seed = await SeedAsync();
        var tool = await InsertToolVersionAsync(seed.TenantId, seed.UserId, status: "Draft");
        var draft = await InsertAgentVersionAsync(seed);
        await ExecAsync("INSERT INTO agents.AgentVersionTools (AgentVersionId, ToolVersionId) VALUES (@V, @T);", ("@V", draft), ("@T", tool));

        var ex = await FailsAsync("UPDATE agents.AgentVersions SET Status = 'Published', PublishedBy = @U, PublishedAt = SYSUTCDATETIME() WHERE AgentVersionId = @V;", ("@U", seed.UserId), ("@V", draft));

        Assert.Equal(50323, ex.Number);
    }

    /// <summary>SQL repeats maker-checker: the author cannot publish when a tool writes or needs a credential scope, another user can.</summary>
    [Theory]
    [InlineData("Write", null)]
    [InlineData("ReadOnly", "crm-read")]
    public async Task SelfPublishWithWriteOrCredentialTool_IsRefusedInSql(string sideEffect, string? scope)
    {
        var seed = await SeedAsync();
        var tool = await InsertToolVersionAsync(seed.TenantId, seed.UserId, sideEffect: sideEffect, scope: scope, publishedBy: seed.OtherUserId);
        var draft = await InsertAgentVersionAsync(seed);
        await ExecAsync("INSERT INTO agents.AgentVersionTools (AgentVersionId, ToolVersionId) VALUES (@V, @T);", ("@V", draft), ("@T", tool));
        const string publish = "UPDATE agents.AgentVersions SET Status = 'Published', PublishedBy = @P, PublishedAt = SYSUTCDATETIME() WHERE AgentVersionId = @V;";

        Assert.Equal(50324, (await FailsAsync(publish, ("@P", seed.UserId), ("@V", draft))).Number);

        await ExecAsync(publish, ("@P", seed.OtherUserId), ("@V", draft));
        Assert.Equal("Published", await ScalarTextAsync("SELECT Status FROM agents.AgentVersions WHERE AgentVersionId = @V;", ("@V", draft)));
    }

    /// <summary>A Published tool version is frozen and undeletable.</summary>
    [Fact]
    public async Task PublishedToolVersion_CannotBeUpdatedOrDeleted()
    {
        var seed = await SeedAsync();
        var tool = await InsertToolVersionAsync(seed.TenantId, seed.UserId);

        Assert.Equal(50331, (await FailsAsync("UPDATE agents.ToolVersions SET OperationConfigJson = '{\"x\":1}' WHERE ToolVersionId = @V;", ("@V", tool))).Number);
        Assert.Equal(50331, (await FailsAsync("UPDATE agents.ToolVersions SET SideEffect = 'Write' WHERE ToolVersionId = @V;", ("@V", tool))).Number);
        Assert.Equal(50331, (await FailsAsync("UPDATE agents.ToolVersions SET CredentialScopeName = 'x', CredentialTargetType = 'y' WHERE ToolVersionId = @V;", ("@V", tool))).Number);
        Assert.Equal(50333, (await FailsAsync("DELETE FROM agents.ToolVersions WHERE ToolVersionId = @V;", ("@V", tool))).Number);
        Assert.Equal("{}", await ScalarTextAsync("SELECT OperationConfigJson FROM agents.ToolVersions WHERE ToolVersionId = @V;", ("@V", tool)));
    }

    /// <summary>A tool draft becomes Published only with its content untouched.</summary>
    [Fact]
    public async Task ToolPublishingWithChangedContent_IsRefused()
    {
        var seed = await SeedAsync();
        var tool = await InsertToolVersionAsync(seed.TenantId, seed.UserId, status: "Draft");

        var ex = await FailsAsync(
            "UPDATE tv SET Status = 'Published', PublishedBy = @U, PublishedAt = SYSUTCDATETIME(), CapturedToolName = t.Name, CapturedToolDescription = t.Description, OperationConfigJson = '{\"a\":1}' FROM agents.ToolVersions tv INNER JOIN agents.Tools t ON t.ToolId = tv.ToolId WHERE tv.ToolVersionId = @V;",
            ("@U", seed.UserId), ("@V", tool));

        Assert.Equal(50332, ex.Number);
    }

    /// <summary>A tool version from another tenant cannot be linked to an agent version.</summary>
    [Fact]
    public async Task CrossTenantToolLink_IsRefused()
    {
        var seed = await SeedAsync(foreign: true);
        var otherTenant = await MainTenantAsync();
        var foreignTool = await InsertToolVersionAsync(otherTenant, seed.UserId);
        var draft = await InsertAgentVersionAsync(seed);

        var ex = await FailsAsync("INSERT INTO agents.AgentVersionTools (AgentVersionId, ToolVersionId) VALUES (@V, @T);", ("@V", draft), ("@T", foreignTool));

        Assert.Equal(50343, ex.Number);
    }

    /// <summary>The table constraints: registered connector, credential pair, JSON validity, one draft per agent, unique version numbers.</summary>
    [Fact]
    public async Task TableConstraints_RefuseBadRows()
    {
        var seed = await SeedAsync();
        var toolId = Guid.NewGuid();
        await ExecAsync("INSERT INTO agents.Tools (ToolId, TenantId, Name, Description) VALUES (@Id, @T, @N, 'd');", ("@Id", toolId), ("@T", seed.TenantId), ("@N", UniqueToolName()));
        TrackTool(toolId);
        const string insert = @"INSERT INTO agents.ToolVersions (ToolVersionId, ToolId, VersionNumber, Status, ConnectorType, OperationConfigJson, InputSchemaJson, SideEffect, CredentialTargetType, CredentialScopeName, AuthoredBy)
                                VALUES (NEWID(), @Id, @N, 'Draft', @C, @O, '{}', 'ReadOnly', @CT, @CS, @U);";

        var unknownConnector = await FailsAsync(insert, ("@Id", toolId), ("@N", 1), ("@C", "NoSuchConnector"), ("@O", "{}"), ("@CT", null), ("@CS", null), ("@U", seed.UserId));
        Assert.Equal(547, unknownConnector.Number);
        var halfPair = await FailsAsync(insert, ("@Id", toolId), ("@N", 1), ("@C", Connector), ("@O", "{}"), ("@CT", "HttpApi"), ("@CS", null), ("@U", seed.UserId));
        Assert.Equal(547, halfPair.Number);
        var notJson = await FailsAsync(insert, ("@Id", toolId), ("@N", 1), ("@C", Connector), ("@O", "not json"), ("@CT", null), ("@CS", null), ("@U", seed.UserId));
        Assert.Equal(547, notJson.Number);

        await InsertAgentVersionAsync(seed, "Draft", 1);
        var secondDraft = await Assert.ThrowsAsync<SqlException>(() => InsertAgentVersionAsync(seed, "Draft", 2));
        Assert.Contains(secondDraft.Number, new[] { 2601, 2627 });
        var duplicateNumber = await Assert.ThrowsAsync<SqlException>(() => InsertAgentVersionAsync(seed, "Published", 1));
        Assert.Contains(duplicateNumber.Number, new[] { 2601, 2627 });
    }

    /// <summary>A version cannot be inserted already Published, so every publish goes through the vetted UPDATE path.</summary>
    [Fact]
    public async Task InsertingAlreadyPublishedVersions_IsRefused()
    {
        var seed = await SeedAsync();
        var toolId = Guid.NewGuid();
        await ExecAsync("INSERT INTO agents.Tools (ToolId, TenantId, Name, Description) VALUES (@Id, @T, @N, 'd');", ("@Id", toolId), ("@T", seed.TenantId), ("@N", UniqueToolName()));
        TrackTool(toolId);

        var agent = await FailsAsync(
            @"INSERT INTO agents.AgentVersions (AgentVersionId, AgentId, VersionNumber, Status, SystemInstructions, MaxIterations, MaxContextTokens, AuthoredBy, PublishedBy, PublishedAt)
              VALUES (NEWID(), @A, 1, 'Published', 'hello', 5, 1000, @U, @U, SYSUTCDATETIME());", ("@A", seed.AgentId), ("@U", seed.UserId));
        var tool = await FailsAsync(
            @"INSERT INTO agents.ToolVersions (ToolVersionId, ToolId, VersionNumber, Status, ConnectorType, OperationConfigJson, InputSchemaJson, SideEffect, AuthoredBy, PublishedBy, PublishedAt, CapturedToolName, CapturedToolDescription)
              VALUES (NEWID(), @Id, 1, 'Published', @C, '{}', '{}', 'ReadOnly', @U, @U, SYSUTCDATETIME(), 'n', 'd');", ("@Id", toolId), ("@C", Connector), ("@U", seed.UserId));

        Assert.Equal(50326, agent.Number);
        Assert.Equal(50334, tool.Number);
        Assert.Equal(0, await ScalarAsync("SELECT COUNT(*) FROM agents.AgentVersions WHERE AgentId = @A;", ("@A", seed.AgentId)));
        Assert.Equal(0, await ScalarAsync("SELECT COUNT(*) FROM agents.ToolVersions WHERE ToolId = @Id;", ("@Id", toolId)));
    }

    /// <summary>Publishing an agent draft whose text differs only in case or trailing spaces is a content change and is refused.</summary>
    [Theory]
    [InlineData("SystemInstructions", "HELLO")]
    [InlineData("SystemInstructions", "hello ")]
    [InlineData("ModelAlias", "STANDARD")]
    [InlineData("ModelAlias", "standard  ")]
    public async Task AgentPublishing_WithCaseOrSpaceOnlyChange_IsRefused(string column, string value)
    {
        var seed = await SeedAsync();
        var draft = await InsertAgentVersionAsync(seed);

        var ex = await FailsAsync(
            $"UPDATE agents.AgentVersions SET Status = 'Published', PublishedBy = @U, PublishedAt = SYSUTCDATETIME(), {column} = @X WHERE AgentVersionId = @V;",
            ("@U", seed.UserId), ("@V", draft), ("@X", value));

        Assert.Equal(50322, ex.Number);
        Assert.Equal("Draft", await ScalarTextAsync("SELECT Status FROM agents.AgentVersions WHERE AgentVersionId = @V;", ("@V", draft)));
    }

    /// <summary>Publishing a tool draft whose text differs only in case or trailing spaces is a content change and is refused.</summary>
    [Theory]
    [InlineData("SideEffect", "readonly")]
    [InlineData("OperationConfigJson", "{}   ")]
    [InlineData("InputSchemaJson", "{}  ")]
    public async Task ToolPublishing_WithCaseOrSpaceOnlyChange_IsRefused(string column, string value)
    {
        var seed = await SeedAsync();
        var tool = await InsertToolVersionAsync(seed.TenantId, seed.UserId, status: "Draft");

        var ex = await FailsAsync(
            $"UPDATE tv SET Status = 'Published', PublishedBy = @U, PublishedAt = SYSUTCDATETIME(), CapturedToolName = t.Name, CapturedToolDescription = t.Description, {column} = @X FROM agents.ToolVersions tv INNER JOIN agents.Tools t ON t.ToolId = tv.ToolId WHERE tv.ToolVersionId = @V;",
            ("@U", seed.UserId), ("@V", tool), ("@X", value));

        Assert.Equal(50332, ex.Number);
        Assert.Equal("Draft", await ScalarTextAsync("SELECT Status FROM agents.ToolVersions WHERE ToolVersionId = @V;", ("@V", tool)));
    }

    /// <summary>The upper-bound CHECK constraints refuse values above the safe ceilings even when the application is bypassed.</summary>
    [Theory]
    [InlineData(1001, 1000)]
    [InlineData(5, 10000001)]
    public async Task AgentVersion_AboveSafeCeilings_IsRefused(int iterations, int contextTokens)
    {
        var seed = await SeedAsync();

        var ex = await FailsAsync(
            @"INSERT INTO agents.AgentVersions (AgentVersionId, AgentId, VersionNumber, Status, SystemInstructions, MaxIterations, MaxContextTokens, AuthoredBy)
              VALUES (NEWID(), @A, 1, 'Draft', 'hello', @I, @C, @U);", ("@A", seed.AgentId), ("@I", iterations), ("@C", contextTokens), ("@U", seed.UserId));

        Assert.Equal(547, ex.Number);
    }

    /// <summary>Instruction text above the safe ceiling is refused by the CHECK constraint.</summary>
    [Fact]
    public async Task AgentVersion_OversizeInstructions_IsRefused()
    {
        var seed = await SeedAsync();

        var ex = await FailsAsync(
            @"INSERT INTO agents.AgentVersions (AgentVersionId, AgentId, VersionNumber, Status, SystemInstructions, MaxIterations, MaxContextTokens, AuthoredBy)
              VALUES (NEWID(), @A, 1, 'Draft', REPLICATE(CAST('x' AS NVARCHAR(MAX)), 1000001), 5, 1000, @U);", ("@A", seed.AgentId), ("@U", seed.UserId));

        Assert.Equal(547, ex.Number);
    }
}
