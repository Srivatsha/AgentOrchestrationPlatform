// File: SqlAssetValueSourceSecretTests.cs
// build-asset-secrets: the real SqlAssetValueSource, against the real database, reports IsSecret for a
// secret Text asset and false for every other row, and still returns the value (the runner needs it).
// Rows are seeded with direct SQL in the fixed Test Main tenant under names unique to the test, and removed again (queue step 16).

namespace AgentPlatform.AgentRunner.Tests.Integration;

using AgentPlatform.AgentRunner.Application.Bindings;
using AgentPlatform.AgentRunner.Infrastructure.ExternalServices;
using AgentPlatform.AgentRunner.Tests.TestSupport;

using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging.Abstractions;

using Xunit;

/// <summary>Real-database tests for the IsSecret flag on <see cref="SqlAssetValueSource"/> results.</summary>
public sealed class SqlAssetValueSourceSecretTests : IAsyncLifetime
{
    private readonly SqlTestSupport.RowSet _rows = new();

    /// <summary>Nothing to prepare: the rows are made by each test and removed in <see cref="DisposeAsync"/> (xunit calls IAsyncLifetime, not IAsyncDisposable, on a test class).</summary>
    /// <returns>A completed task.</returns>
    public Task InitializeAsync() => Task.CompletedTask;

    /// <summary>Removes the assets this test seeded.</summary>
    /// <returns>A task that completes when removal was attempted.</returns>
    public async Task DisposeAsync() => await _rows.DisposeAsync();

    /// <summary>Inserts one asset row for the tenant.</summary>
    private async Task SeedAsync(SqlConnection connection, Guid tenantId, string name, byte typeId, string? text, long? integer, bool isSecret)
    {
        _rows.AddAssets(tenantId, name);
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
        var tenantId = await SqlTestSupport.SeedTenantAsync(connection, "Test Main");
        var tag = Guid.NewGuid().ToString("N")[..8];
        string tok = "Tok" + tag, plain = "Plain" + tag, limit = "Limit" + tag, nope = "Nope" + tag;
        await SeedAsync(connection, tenantId, tok, 1, "abc-123", null, isSecret: true);
        await SeedAsync(connection, tenantId, plain, 1, "visible", null, isSecret: false);
        await SeedAsync(connection, tenantId, limit, 2, null, 5, isSecret: false);

        var source = new SqlAssetValueSource(SqlTestSupport.ConnectionString, NullLogger<SqlAssetValueSource>.Instance);
        var result = await source.ResolveAsync(tenantId, null, new[] { tok, plain, limit, nope }, CancellationToken.None);

        Assert.True(result[tok].IsSecret);
        Assert.Equal("\"abc-123\"", result[tok].ValueJson);
        Assert.False(result[plain].IsSecret);
        Assert.False(result[limit].IsSecret);
        Assert.Equal(AssetBindingKind.Missing, result[nope].Kind);
        Assert.False(result[nope].IsSecret);
    }

    /// <summary>The database refuses a secret asset that is not Text.</summary>
    [Fact]
    public async Task Database_RejectsASecretNonTextAsset()
    {
        await using var connection = await SqlTestSupport.OpenConnectionAsync();
        var tenantId = await SqlTestSupport.SeedTenantAsync(connection, "Test Main");

        var ex = await Assert.ThrowsAsync<SqlException>(() => SeedAsync(connection, tenantId, "Limit" + Guid.NewGuid().ToString("N")[..8], 2, null, 5, isSecret: true));
        Assert.Contains("CK_Assets_IsSecretOnlyForText", ex.Message);
    }
}
