// File: SqlAssetValueSourceSecretTests.cs
// build-asset-secrets: the real SqlAssetValueSource, against the real database, reports IsSecret for a
// secret Text asset and false for every other row, and still returns the value (the runner needs it).
// Rows are seeded with direct SQL under a fresh tenant, so nothing else in the suite is affected.

namespace AgentPlatform.AgentRunner.Tests.Integration;

using AgentPlatform.AgentRunner.Application.Bindings;
using AgentPlatform.AgentRunner.Infrastructure.ExternalServices;
using AgentPlatform.AgentRunner.Tests.TestSupport;

using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging.Abstractions;

using Xunit;

/// <summary>Real-database tests for the IsSecret flag on <see cref="SqlAssetValueSource"/> results.</summary>
public sealed class SqlAssetValueSourceSecretTests
{
    /// <summary>Inserts one asset row for the tenant.</summary>
    private static async Task SeedAsync(SqlConnection connection, Guid tenantId, string name, byte typeId, string? text, long? integer, bool isSecret)
    {
        await using var command = connection.CreateCommand();
        command.CommandText =
            "INSERT INTO assets.Assets (TenantId, ProjectId, Name, AssetTypeId, TextValue, IntegerValue, IsSecret) VALUES (@T, NULL, @N, @Type, @Text, @Int, @S);";
        command.Parameters.AddWithValue("@T", tenantId);
        command.Parameters.AddWithValue("@N", name);
        command.Parameters.AddWithValue("@Type", typeId);
        command.Parameters.AddWithValue("@Text", (object?)text ?? DBNull.Value);
        command.Parameters.AddWithValue("@Int", (object?)integer ?? DBNull.Value);
        command.Parameters.AddWithValue("@S", isSecret);
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>A secret Text asset resolves with its value and IsSecret true; other assets resolve with IsSecret false.</summary>
    [Fact]
    public async Task ResolveAsync_ReportsIsSecret_OnlyForSecretTextAssets()
    {
        await using var connection = await SqlTestSupport.OpenConnectionAsync();
        var tenantId = await SqlTestSupport.SeedTenantAsync(connection, $"secret-src-{Guid.NewGuid():N}");
        await SeedAsync(connection, tenantId, "Tok", 1, "abc-123", null, isSecret: true);
        await SeedAsync(connection, tenantId, "Plain", 1, "visible", null, isSecret: false);
        await SeedAsync(connection, tenantId, "Limit", 2, null, 5, isSecret: false);

        var source = new SqlAssetValueSource(SqlTestSupport.ConnectionString, NullLogger<SqlAssetValueSource>.Instance);
        var result = await source.ResolveAsync(tenantId, null, new[] { "Tok", "Plain", "Limit", "Nope" }, CancellationToken.None);

        Assert.True(result["Tok"].IsSecret);
        Assert.Equal("\"abc-123\"", result["Tok"].ValueJson);
        Assert.False(result["Plain"].IsSecret);
        Assert.False(result["Limit"].IsSecret);
        Assert.Equal(AssetBindingKind.Missing, result["Nope"].Kind);
        Assert.False(result["Nope"].IsSecret);
    }

    /// <summary>The database refuses a secret asset that is not Text.</summary>
    [Fact]
    public async Task Database_RejectsASecretNonTextAsset()
    {
        await using var connection = await SqlTestSupport.OpenConnectionAsync();
        var tenantId = await SqlTestSupport.SeedTenantAsync(connection, $"secret-ck-{Guid.NewGuid():N}");

        var ex = await Assert.ThrowsAsync<SqlException>(() => SeedAsync(connection, tenantId, "Limit", 2, null, 5, isSecret: true));
        Assert.Contains("CK_Assets_IsSecretOnlyForText", ex.Message);
    }
}
