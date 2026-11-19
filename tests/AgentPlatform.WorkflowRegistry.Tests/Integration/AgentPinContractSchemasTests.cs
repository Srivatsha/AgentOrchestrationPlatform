// File: AgentPinContractSchemasTests.cs
// Proves AgentPinResolver (the Registry's view of a pinned agent version) carries the version's contract
// schemas (ADR 0002) from the real agents.AgentVersions row: a Published version with schemas resolves with
// both, and a schema-less Published version resolves with null for both. Rows are written with raw SQL on
// the seeded dev tenant, because a Published agent version cannot be deleted and the catalog writer is not
// part of this test project.

using Microsoft.Data.SqlClient;
using Xunit;

namespace AgentPlatform.WorkflowRegistry.Tests.Integration;

/// <summary>Real-database tests of the contract-schema fields on <see cref="AgentPlatform.WorkflowRegistry.Application.Models.ResolvedAgentPin"/>.</summary>
public sealed class AgentPinContractSchemasTests
{
    private const string InputSchema = "{\"type\":\"object\",\"required\":[\"invoiceId\"]}";
    private const string OutputSchema = "{\"type\":\"object\",\"properties\":{\"total\":{\"type\":\"number\"}}}";

    /// <summary>Inserts an agent with one version and publishes it (insert as Draft, then update, as the catalog does).</summary>
    /// <param name="inputSchema">The input schema, or null.</param>
    /// <param name="outputSchema">The output schema, or null.</param>
    /// <returns>The published agent version id.</returns>
    private static async Task<Guid> SeedPublishedAsync(string? inputSchema, string? outputSchema)
    {
        var agentId = Guid.NewGuid();
        var versionId = Guid.NewGuid();
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = @"
            INSERT INTO agents.Agents (AgentId, TenantId, Name, OwnerUserId) VALUES (@A, @T, @N, @U);
            INSERT INTO agents.AgentVersions (AgentVersionId, AgentId, VersionNumber, Status, SystemInstructions, ModelAlias, MaxIterations, MaxContextTokens, AuthoredBy, InputSchemaJson, OutputSchemaJson)
            VALUES (@V, @A, 1, 'Draft', 'x', NULL, 5, 1000, @U, @I, @O);
            UPDATE agents.AgentVersions SET Status = 'Published', PublishedBy = @U, PublishedAt = SYSUTCDATETIME() WHERE AgentVersionId = @V;";
        command.Parameters.AddWithValue("@A", agentId);
        command.Parameters.AddWithValue("@V", versionId);
        command.Parameters.AddWithValue("@T", TestSupport.DevTenantId);
        command.Parameters.AddWithValue("@U", TestSupport.DevUserId);
        command.Parameters.AddWithValue("@N", "pin-contract-" + Guid.NewGuid().ToString("N")[..8]);
        command.Parameters.AddWithValue("@I", (object?)inputSchema ?? DBNull.Value);
        command.Parameters.AddWithValue("@O", (object?)outputSchema ?? DBNull.Value);
        await command.ExecuteNonQueryAsync();
        return versionId;
    }

    /// <summary>A pinned Published version with schemas resolves with both, unchanged.</summary>
    [Fact]
    public async Task Resolver_CarriesBothSchemas()
    {
        var versionId = await SeedPublishedAsync(InputSchema, OutputSchema);

        var pins = await TestSupport.PinResolver().ResolveAsync(TestSupport.DevTenantId, new[] { versionId }, default);

        var pin = pins[versionId];
        Assert.True(pin.IsPublished);
        Assert.Equal(InputSchema, pin.InputSchemaJson);
        Assert.Equal(OutputSchema, pin.OutputSchemaJson);
    }

    /// <summary>A schema-less pinned version resolves with null schemas and the rest of the pin unchanged.</summary>
    [Fact]
    public async Task Resolver_SchemaLessVersion_HasNullSchemas()
    {
        var versionId = await SeedPublishedAsync(null, null);

        var pins = await TestSupport.PinResolver().ResolveAsync(TestSupport.DevTenantId, new[] { versionId }, default);

        var pin = pins[versionId];
        Assert.True(pin.IsPublished);
        Assert.Null(pin.InputSchemaJson);
        Assert.Null(pin.OutputSchemaJson);
        Assert.Empty(pin.Tools);
    }
}
