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
    private sealed record Seed(Guid TenantId, Guid UserId, Guid OtherUserId, Guid AgentId);

    private static async Task<Seed> SeedAsync()
    {
        var tenantId = await CreateTenantAsync();
        var user = await CreateUserAsync();
        var other = await CreateUserAsync();
        var agentId = Guid.NewGuid();
        await ExecAsync(
            "INSERT INTO agents.Agents (AgentId, TenantId, Name, OwnerUserId) VALUES (@A, @T, 'sql-guard', @U);",
            ("@A", agentId), ("@T", tenantId), ("@U", user));
        return new Seed(tenantId, user, other, agentId);
    }

    private static async Task<Guid> InsertToolVersionAsync(Guid tenantId, Guid user, string status = "Published", string sideEffect = "ReadOnly", string? scope = null)
    {
        var toolId = Guid.NewGuid();
        var versionId = Guid.NewGuid();
        await ExecAsync("INSERT INTO agents.Tools (ToolId, TenantId, Name, Description) VALUES (@Id, @T, @N, 'd');", ("@Id", toolId), ("@T", tenantId), ("@N", UniqueToolName()));
        await ExecAsync(
            @"INSERT INTO agents.ToolVersions (ToolVersionId, ToolId, VersionNumber, Status, ConnectorType, OperationConfigJson, InputSchemaJson, SideEffect,
                                               CredentialTargetType, CredentialScopeName, AuthoredBy, PublishedBy, PublishedAt)
              VALUES (@V, @Id, 1, @S, @C, '{}', '{}', @E, @CT, @CS, @U, @PB, @PA);",
            ("@V", versionId), ("@Id", toolId), ("@S", status), ("@C", Connector), ("@E", sideEffect),
            ("@CT", scope is null ? null : "HttpApi"), ("@CS", scope), ("@U", user),
            ("@PB", status == "Published" ? user : null), ("@PA", status == "Published" ? DateTime.UtcNow : null));
        return versionId;
    }

    private static async Task<Guid> InsertAgentVersionAsync(Seed seed, string status = "Draft", int number = 1, Guid? authoredBy = null)
    {
        var id = Guid.NewGuid();
        await ExecAsync(
            @"INSERT INTO agents.AgentVersions (AgentVersionId, AgentId, VersionNumber, Status, SystemInstructions, ModelAlias, MaxIterations, MaxContextTokens, AuthoredBy, PublishedBy, PublishedAt)
              VALUES (@V, @A, @N, @S, 'hello', 'standard', 5, 1000, @U, @PB, @PA);",
            ("@V", id), ("@A", seed.AgentId), ("@N", number), ("@S", status), ("@U", authoredBy ?? seed.UserId),
            ("@PB", status == "Published" ? seed.UserId : null), ("@PA", status == "Published" ? DateTime.UtcNow : null));
        return id;
    }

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
        var tool = await InsertToolVersionAsync(seed.TenantId, seed.UserId, sideEffect: sideEffect, scope: scope);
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
            "UPDATE agents.ToolVersions SET Status = 'Published', PublishedBy = @U, PublishedAt = SYSUTCDATETIME(), OperationConfigJson = '{\"a\":1}' WHERE ToolVersionId = @V;",
            ("@U", seed.UserId), ("@V", tool));

        Assert.Equal(50332, ex.Number);
    }

    /// <summary>A tool version from another tenant cannot be linked to an agent version.</summary>
    [Fact]
    public async Task CrossTenantToolLink_IsRefused()
    {
        var seed = await SeedAsync();
        var otherTenant = await CreateTenantAsync();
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
}
