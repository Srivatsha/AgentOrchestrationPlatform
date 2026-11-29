// File: AgentContractSchemasSqlTests.cs
// Proves migration 0048 (agent contract schemas, ADR 0002) end to end against the real SQL Server:
// the two columns exist and are nullable, the ISJSON and length CHECKs refuse bad text, a Draft's schemas
// can change, a Published version's cannot (and a publish cannot alter them), and the catalog service
// round-trips the schemas through draft save, re-save, publish and read while schema-less agents keep
// working with null schemas.

using AgentPlatform.AgentCatalog.Application.Models;
using Microsoft.Data.SqlClient;
using Xunit;
using static AgentPlatform.AgentCatalog.Tests.Integration.CatalogTestSupport;

namespace AgentPlatform.AgentCatalog.Tests.Integration;

/// <summary>Direct-SQL and service-level tests of the 0048 columns, constraints and trigger; see the file header.</summary>
public sealed class AgentContractSchemasSqlTests
{
    private const string InputSchema = "{\"type\":\"object\",\"properties\":{\"invoiceId\":{\"type\":\"string\"}},\"required\":[\"invoiceId\"]}";
    private const string MinimalInput = "{\"type\":\"object\"}";
    private const string OutputSchema = "{\"type\":\"object\",\"properties\":{\"total\":{\"type\":\"number\"}}}";

    /// <summary>Takes the fixed Test Main tenant and a fixed user, and creates an agent (removed by id when the test process ends) and one Draft version that omits the schema columns.</summary>
    /// <returns>Tenant, user and version ids.</returns>
    private static async Task<(Guid TenantId, Guid UserId, Guid VersionId)> SeedDraftAsync()
    {
        var tenantId = await MainTenantAsync();
        var user = FixedUser(0);
        var agentId = Guid.NewGuid();
        var versionId = Guid.NewGuid();
        await ExecAsync("INSERT INTO agents.Agents (AgentId, TenantId, Name, OwnerUserId) VALUES (@A, @T, @N, @U);", ("@A", agentId), ("@T", tenantId), ("@N", FixedTestData.UniqueName("contracts")), ("@U", user));
        TrackAgent(agentId);
        await ExecAsync(
            @"INSERT INTO agents.AgentVersions (AgentVersionId, AgentId, VersionNumber, Status, SystemInstructions, ModelAlias, MaxIterations, MaxContextTokens, AuthoredBy)
              VALUES (@V, @A, 1, 'Draft', 'hello', 'standard', 5, 1000, @U);",
            ("@V", versionId), ("@A", agentId), ("@U", user));
        return (tenantId, user, versionId);
    }

    /// <summary>Runs a statement that must be refused and returns the error.</summary>
    /// <param name="sql">The parameterized statement.</param>
    /// <param name="parameters">Name and value pairs.</param>
    /// <returns>The SqlException.</returns>
    private static async Task<SqlException> FailsAsync(string sql, params (string Name, object? Value)[] parameters) =>
        await Assert.ThrowsAsync<SqlException>(() => ExecAsync(sql, parameters));

    /// <summary>Both columns exist as nullable NVARCHAR(MAX), and a version inserted without them has NULL schemas.</summary>
    [Fact]
    public async Task Columns_ExistAreNullableAndDefaultToNull()
    {
        Assert.Equal(2, await ScalarAsync(
            @"SELECT COUNT(*) FROM sys.columns WHERE object_id = OBJECT_ID('agents.AgentVersions')
              AND name IN ('InputSchemaJson', 'OutputSchemaJson') AND is_nullable = 1 AND max_length = -1;"));
        var (_, _, v) = await SeedDraftAsync();
        Assert.Equal(0, await ScalarAsync(
            "SELECT COUNT(*) FROM agents.AgentVersions WHERE AgentVersionId = @V AND (InputSchemaJson IS NOT NULL OR OutputSchemaJson IS NOT NULL);", ("@V", v)));
    }

    /// <summary>ISJSON refuses text that is not JSON; valid JSON and NULL are accepted.</summary>
    [Theory]
    [InlineData("InputSchemaJson")]
    [InlineData("OutputSchemaJson")]
    public async Task Check_RefusesInvalidJson_AcceptsValidAndNull(string column)
    {
        var (_, _, v) = await SeedDraftAsync();
        Assert.Equal(547, (await FailsAsync($"UPDATE agents.AgentVersions SET {column} = @S WHERE AgentVersionId = @V;", ("@S", "{not json"), ("@V", v))).Number);
        await ExecAsync($"UPDATE agents.AgentVersions SET {column} = @S WHERE AgentVersionId = @V;", ("@S", InputSchema), ("@V", v));
        await ExecAsync($"UPDATE agents.AgentVersions SET {column} = NULL WHERE AgentVersionId = @V;", ("@V", v));
    }

    /// <summary>The length cap is 200000 characters: a schema just over it is refused, one at the cap is accepted.</summary>
    [Fact]
    public async Task Check_RefusesSchemaOverTwoHundredThousandCharacters()
    {
        var (_, _, v) = await SeedDraftAsync();
        string Padded(int length) => "{\"description\":\"" + new string('x', length - 18) + "\"}";
        Assert.Equal(547, (await FailsAsync("UPDATE agents.AgentVersions SET InputSchemaJson = @S WHERE AgentVersionId = @V;", ("@S", Padded(200001)), ("@V", v))).Number);
        await ExecAsync("UPDATE agents.AgentVersions SET InputSchemaJson = @S WHERE AgentVersionId = @V;", ("@S", Padded(200000)), ("@V", v));
    }

    /// <summary>A Draft's schemas can change, a publish cannot alter them (50322), and once Published any change is refused (50321).</summary>
    [Fact]
    public async Task Schemas_AreEditableOnDraft_FrozenOnPublished_AndNotChangeableWhilePublishing()
    {
        var (_, user, v) = await SeedDraftAsync();
        await ExecAsync("UPDATE agents.AgentVersions SET InputSchemaJson = @I, OutputSchemaJson = @O WHERE AgentVersionId = @V;", ("@I", InputSchema), ("@O", OutputSchema), ("@V", v));

        var changeInput = await FailsAsync(
            "UPDATE agents.AgentVersions SET Status = 'Published', PublishedBy = @U, PublishedAt = SYSUTCDATETIME(), InputSchemaJson = '{}' WHERE AgentVersionId = @V;",
            ("@U", user), ("@V", v));
        Assert.Equal(50322, changeInput.Number);
        var dropOutput = await FailsAsync(
            "UPDATE agents.AgentVersions SET Status = 'Published', PublishedBy = @U, PublishedAt = SYSUTCDATETIME(), OutputSchemaJson = NULL WHERE AgentVersionId = @V;",
            ("@U", user), ("@V", v));
        Assert.Equal(50322, dropOutput.Number);

        await ExecAsync("UPDATE agents.AgentVersions SET Status = 'Published', PublishedBy = @U, PublishedAt = SYSUTCDATETIME() WHERE AgentVersionId = @V;", ("@U", user), ("@V", v));
        Assert.Equal(50321, (await FailsAsync("UPDATE agents.AgentVersions SET InputSchemaJson = '{}' WHERE AgentVersionId = @V;", ("@V", v))).Number);
        Assert.Equal(50321, (await FailsAsync("UPDATE agents.AgentVersions SET OutputSchemaJson = NULL WHERE AgentVersionId = @V;", ("@V", v))).Number);
        Assert.Equal(1, await ScalarAsync(
            "SELECT COUNT(*) FROM agents.AgentVersions WHERE AgentVersionId = @V AND InputSchemaJson = @I AND OutputSchemaJson = @O;", ("@V", v), ("@I", InputSchema), ("@O", OutputSchema)));
    }

    /// <summary>A publish that leaves a NULL schema NULL is allowed (the null-aware comparison does not misfire).</summary>
    [Fact]
    public async Task Publish_WithNullSchemas_IsAllowed()
    {
        var (_, user, v) = await SeedDraftAsync();
        await ExecAsync("UPDATE agents.AgentVersions SET Status = 'Published', PublishedBy = @U, PublishedAt = SYSUTCDATETIME() WHERE AgentVersionId = @V;", ("@U", user), ("@V", v));
        Assert.Equal(1, await ScalarAsync("SELECT COUNT(*) FROM agents.AgentVersions WHERE AgentVersionId = @V AND Status = 'Published';", ("@V", v)));
    }

    /// <summary>The catalog service saves, re-saves, publishes and reads the schemas back byte for byte.</summary>
    [Fact]
    public async Task Service_RoundTripsSchemas_ThroughDraftSaveResaveAndPublish()
    {
        var tenantId = await MainTenantAsync();
        var author = ActAs(tenantId, UserFor(tenantId, 6), AuthorCodes);
        var approver = ActAs(tenantId, UserFor(tenantId, 7), ApproverCodes);
        var agentId = await author.Agents.CreateAgentAsync(new CreateAgentRequest(null, FixedTestData.UniqueName("typed"), null), default);

        var versionId = await author.Agents.SaveDraftVersionAsync(agentId, AgentDraft() with { InputSchemaJson = InputSchema, OutputSchemaJson = OutputSchema }, default);
        var draft = await author.AgentReader.GetVersionAsync(tenantId, versionId, default);
        Assert.Equal(InputSchema, draft!.InputSchemaJson);
        Assert.Equal(OutputSchema, draft.OutputSchemaJson);

        var resaved = await author.Agents.SaveDraftVersionAsync(agentId, AgentDraft() with { InputSchemaJson = MinimalInput, OutputSchemaJson = null }, default);
        Assert.Equal(versionId, resaved);
        var again = await author.AgentReader.GetVersionAsync(tenantId, versionId, default);
        Assert.Equal(MinimalInput, again!.InputSchemaJson);
        Assert.Null(again.OutputSchemaJson);

        await author.Agents.SaveDraftVersionAsync(agentId, AgentDraft() with { InputSchemaJson = InputSchema, OutputSchemaJson = OutputSchema }, default);
        await PublishAgentAsync(approver, versionId);
        var published = await author.AgentReader.GetVersionAsync(tenantId, versionId, default);
        Assert.Equal(DefinitionStatusPublished, published!.Status);
        Assert.Equal(InputSchema, published.InputSchemaJson);
        Assert.Equal(OutputSchema, published.OutputSchemaJson);

        var detail = await author.AgentReader.GetAgentAsync(tenantId, agentId, default);
        Assert.Equal(OutputSchema, detail!.Versions.Single().OutputSchemaJson);
    }

    /// <summary>An agent saved without schemas reads back with null schemas and still publishes.</summary>
    [Fact]
    public async Task SchemaLessAgent_SavesPublishesAndReadsWithNullSchemas()
    {
        var tenantId = await MainTenantAsync();
        var author = ActAs(tenantId, UserFor(tenantId, 6), AuthorCodes);
        var approver = ActAs(tenantId, UserFor(tenantId, 7), ApproverCodes);
        var agentId = await author.Agents.CreateAgentAsync(new CreateAgentRequest(null, FixedTestData.UniqueName("plain"), null), default);
        var versionId = await author.Agents.SaveDraftVersionAsync(agentId, AgentDraft(), default);
        await PublishAgentAsync(approver, versionId);
        var version = await author.AgentReader.GetVersionAsync(tenantId, versionId, default);
        Assert.Null(version!.InputSchemaJson);
        Assert.Null(version.OutputSchemaJson);
    }

    private const AgentPlatform.AgentCatalog.Domain.Enums.DefinitionStatus DefinitionStatusPublished = AgentPlatform.AgentCatalog.Domain.Enums.DefinitionStatus.Published;
}
