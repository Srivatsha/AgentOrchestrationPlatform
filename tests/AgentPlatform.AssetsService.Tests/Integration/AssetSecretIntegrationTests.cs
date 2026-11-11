// File: AssetSecretIntegrationTests.cs
// build-asset-secrets: real-database proofs (real EfAssetStore, EfAssetManagementReader and
// AssetWriterService over the migrated assets.Assets table, never a fake) that:
//  - migration 0036 added IsSecret with default 0, the Text-only check constraint rejects a secret
//    non-Text row, and the script is safe to run a second time;
//  - a secret Text asset's value is withheld by the list read (with and without the project filter),
//    flagged IsSecret + ValueWithheld, and is nevertheless stored (the runner needs it);
//  - an update may replace the value (write-only), or omit it and keep the stored one;
//  - turning the flag off needs a new value in the same write (the old value can never be revealed);
//    turning it on is allowed with or without a value;
//  - a secret asset cannot be created without a value, and re-typing a secret row drops the flag;
//  - another tenant's list never contains the row.

namespace AgentPlatform.AssetsService.Tests.Integration;

using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging.Abstractions;

using AgentPlatform.AssetsService.Application.Services;
using AgentPlatform.AssetsService.Domain.Exceptions;
using AgentPlatform.AssetsService.Infrastructure.Persistence;
using AgentPlatform.AssetsService.Tests.Fakes;

using Xunit;

/// <summary>Secret Text assets against the real database.</summary>
public sealed class AssetSecretIntegrationTests
{
    private const string SecretValue = "super-secret-VALUE-1f9c";

    private static AssetWriterService BuildWriter(Guid tenantId)
    {
        var db = TestSupport.BuildTenantScopedContext(tenantId);
        return new AssetWriterService(
            new EfAssetStore(db),
            new FakePermissionChecker { GrantAll = true },
            new FakeProjectValidator { Exists = true },
            new FixedTenantContextAccessor(tenantId),
            new FixedCallerContextAccessor(Guid.NewGuid()),
            TimeProvider.System,
            NullLogger<AssetWriterService>.Instance);
    }

    private static EfAssetManagementReader BuildReader(Guid tenantId) => new(TestSupport.BuildTenantScopedContext(tenantId));

    private static async Task<(SqlConnection Connection, Guid TenantId, Guid ProjectId)> SeedAsync(string label)
    {
        var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        var tenantId = await TestSupport.SeedTenantAsync(connection, $"AssetsService IT secret {label} {Guid.NewGuid():N}");
        var userId = await TestSupport.SeedUserAsync(connection, tenantId, "Tenant User");
        var projectId = await TestSupport.SeedProjectAsync(connection, tenantId, userId, $"Project {Guid.NewGuid():N}");
        return (connection, tenantId, projectId);
    }

    /// <summary>Reads the stored row straight from SQL: (text, isSecret), or null when absent.</summary>
    private static async Task<(string? Text, bool IsSecret)?> ReadRowAsync(SqlConnection connection, Guid tenantId, Guid? projectId, string name)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT TextValue, IsSecret FROM assets.Assets WHERE TenantId = @T AND Name = @N AND ((ProjectId IS NULL AND @P IS NULL) OR ProjectId = @P);";
        command.Parameters.AddWithValue("@T", tenantId);
        command.Parameters.AddWithValue("@N", name);
        command.Parameters.AddWithValue("@P", (object?)projectId ?? DBNull.Value);
        await using var reader = await command.ExecuteReaderAsync();
        if (!await reader.ReadAsync())
        {
            return null;
        }

        return (reader.IsDBNull(0) ? null : reader.GetString(0), reader.GetBoolean(1));
    }

    private static async Task ExecAsync(SqlConnection connection, string sql, params (string Name, object? Value)[] parameters)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        await command.ExecuteNonQueryAsync();
    }

    // ------------------------------------------------------------------ migration

    /// <summary>The column exists, defaults to 0, and the constraint accepts secret Text only.</summary>
    [Fact]
    public async Task Migration_AddsIsSecret_DefaultFalse_AndTextOnlyConstraint()
    {
        var (connection, tenantId, _) = await SeedAsync("Migration");
        await using var conn = connection;

        await using (var column = connection.CreateCommand())
        {
            column.CommandText = "SELECT c.is_nullable, dc.definition FROM sys.columns c LEFT JOIN sys.default_constraints dc ON dc.object_id = c.default_object_id WHERE c.object_id = OBJECT_ID('assets.Assets') AND c.name = 'IsSecret';";
            await using var reader = await column.ExecuteReaderAsync();
            Assert.True(await reader.ReadAsync(), "assets.Assets.IsSecret does not exist.");
            Assert.False(reader.GetBoolean(0));
            Assert.Contains("0", reader.GetString(1));
        }

        // A row inserted without the column takes the default.
        await ExecAsync(connection, "INSERT INTO assets.Assets (AssetId, TenantId, ProjectId, Name, AssetTypeId, TextValue, CreatedAt, UpdatedAt) VALUES (NEWID(), @T, NULL, 'plain', 1, 'x', SYSUTCDATETIME(), SYSUTCDATETIME());", ("@T", tenantId));
        Assert.Equal(false, (await ReadRowAsync(connection, tenantId, null, "plain"))!.Value.IsSecret);

        // Secret Text is accepted; secret of every other type is rejected by the check constraint.
        await ExecAsync(connection, "INSERT INTO assets.Assets (AssetId, TenantId, ProjectId, Name, AssetTypeId, TextValue, IsSecret, CreatedAt, UpdatedAt) VALUES (NEWID(), @T, NULL, 'sec', 1, 'x', 1, SYSUTCDATETIME(), SYSUTCDATETIME());", ("@T", tenantId));
        foreach (var (typeId, column) in new[] { (2, "IntegerValue"), (3, "BoolValue"), (4, "JsonValue") })
        {
            var value = typeId == 4 ? (object)"{}" : 1;
            var ex = await Assert.ThrowsAsync<SqlException>(() => ExecAsync(
                connection,
                $"INSERT INTO assets.Assets (AssetId, TenantId, ProjectId, Name, AssetTypeId, {column}, IsSecret, CreatedAt, UpdatedAt) VALUES (NEWID(), @T, NULL, @N, @Type, @V, 1, SYSUTCDATETIME(), SYSUTCDATETIME());",
                ("@T", tenantId), ("@N", $"bad{typeId}"), ("@Type", typeId), ("@V", value)));
            Assert.Contains("CK_Assets_IsSecretOnlyForText", ex.Message);
        }

        var credential = await Assert.ThrowsAsync<SqlException>(() => ExecAsync(
            connection,
            "INSERT INTO assets.Assets (AssetId, TenantId, ProjectId, Name, AssetTypeId, CredentialTargetType, CredentialScopeName, IsSecret, CreatedAt, UpdatedAt) VALUES (NEWID(), @T, NULL, 'badcred', 5, 'HttpApi', 'scope', 1, SYSUTCDATETIME(), SYSUTCDATETIME());",
            ("@T", tenantId)));
        Assert.Contains("CK_Assets_IsSecretOnlyForText", credential.Message);
    }

    /// <summary>Running the migration script again changes nothing and does not fail.</summary>
    [Fact]
    public async Task Migration_Script_IsSafeToRunAgain()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "src", "AgentPlatform.DataModel.Migrations", "Scripts", "Schema", "0036_Assets_IsSecret.sql")))
        {
            directory = directory.Parent;
        }

        Assert.NotNull(directory);
        var script = await File.ReadAllTextAsync(Path.Combine(directory!.FullName, "src", "AgentPlatform.DataModel.Migrations", "Scripts", "Schema", "0036_Assets_IsSecret.sql"));

        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        foreach (var batch in System.Text.RegularExpressions.Regex.Split(script, @"^\s*GO\s*$", System.Text.RegularExpressions.RegexOptions.Multiline | System.Text.RegularExpressions.RegexOptions.IgnoreCase))
        {
            if (!string.IsNullOrWhiteSpace(batch))
            {
                await ExecAsync(connection, batch);
            }
        }
    }

    // ------------------------------------------------------------------ withheld reads

    /// <summary>A secret Text asset is listed with no value, flagged secret and withheld; other assets keep their values.</summary>
    [Fact]
    public async Task List_WithholdsASecretValue_AndFlagsIt_ButStoresIt()
    {
        var (connection, tenantId, projectId) = await SeedAsync("List");
        await using var conn = connection;
        var writer = BuildWriter(tenantId);

        await writer.CreateTextAsync("Token", projectId, SecretValue, isSecret: true);
        await writer.CreateTextAsync("Greeting", projectId, "hello", isSecret: false);
        await writer.UpsertIntegerAsync("Limit", projectId, 5);
        await writer.CreateTextAsync("TenantSecret", null, SecretValue + "-t", isSecret: true);

        var all = await BuildReader(tenantId).ListAssetsAsync();
        var scoped = await BuildReader(tenantId).ListAssetsAsync(projectId);

        foreach (var list in new[] { all, scoped })
        {
            var token = list.Single(a => a.Name == "Token");
            Assert.True(token.IsSecret);
            Assert.True(token.ValueWithheld);
            Assert.Null(token.ValuePreview);
            Assert.Equal("Text", token.AssetTypeName);
            var greeting = list.Single(a => a.Name == "Greeting");
            Assert.False(greeting.IsSecret);
            Assert.False(greeting.ValueWithheld);
            Assert.Equal("hello", greeting.ValuePreview);
            Assert.Equal("5", list.Single(a => a.Name == "Limit").ValuePreview);
        }

        var tenantLevel = all.Single(a => a.Name == "TenantSecret");
        Assert.True(tenantLevel.ValueWithheld);
        Assert.Null(tenantLevel.ValuePreview);
        Assert.DoesNotContain(scoped, a => a.Name == "TenantSecret");

        // The value is stored (the runner reads it), just never returned by a management read.
        Assert.Equal((SecretValue, true), await ReadRowAsync(connection, tenantId, projectId, "Token"));
        Assert.DoesNotContain(SecretValue, System.Text.Json.JsonSerializer.Serialize(all));
    }

    /// <summary>Another tenant's list never contains the row.</summary>
    [Fact]
    public async Task List_FromAnotherTenant_DoesNotSeeTheAsset()
    {
        var (connection, tenantId, projectId) = await SeedAsync("Tenant");
        await using var conn = connection;
        var otherTenantId = await TestSupport.SeedTenantAsync(connection, $"AssetsService IT secret other {Guid.NewGuid():N}");

        await BuildWriter(tenantId).CreateTextAsync("Token", projectId, SecretValue, isSecret: true);

        Assert.DoesNotContain(await BuildReader(otherTenantId).ListAssetsAsync(), a => a.Name == "Token");
    }

    /// <summary>The in-process typed getter (used by workflow nodes, never exposed over HTTP) still returns the value.</summary>
    [Fact]
    public async Task TypedGetter_StillServesTheValueToInProcessCallers()
    {
        var (connection, tenantId, projectId) = await SeedAsync("Getter");
        await using var conn = connection;
        await BuildWriter(tenantId).CreateTextAsync("Token", projectId, SecretValue, isSecret: true);

        var db = TestSupport.BuildTenantScopedContext(tenantId);
        var reader = new AssetReaderService(new EfAssetStore(db), new FakeCredentialBrokerClient(), new FixedTenantContextAccessor(tenantId), NullLogger<AssetReaderService>.Instance);

        Assert.Equal(SecretValue, await reader.GetTextAsync("Token", projectId));
    }

    // ------------------------------------------------------------------ write-only updates

    /// <summary>An update may replace the value; the row stays secret and the read still withholds.</summary>
    [Fact]
    public async Task Update_ReplacesTheValue_AndStaysWithheld()
    {
        var (connection, tenantId, projectId) = await SeedAsync("Replace");
        await using var conn = connection;
        var writer = BuildWriter(tenantId);
        await writer.CreateTextAsync("Token", projectId, SecretValue, isSecret: true);

        await BuildWriter(tenantId).UpsertTextAsync("Token", projectId, "new-secret", isSecret: true);

        Assert.Equal(("new-secret", true), await ReadRowAsync(connection, tenantId, projectId, "Token"));
        var listed = (await BuildReader(tenantId).ListAssetsAsync(projectId)).Single(a => a.Name == "Token");
        Assert.True(listed.ValueWithheld);
        Assert.Null(listed.ValuePreview);
    }

    /// <summary>An update that keeps the asset secret and omits the value keeps the stored value.</summary>
    [Fact]
    public async Task Update_KeepingSecret_WithoutAValue_KeepsTheStoredValue()
    {
        var (connection, tenantId, projectId) = await SeedAsync("Keep");
        await using var conn = connection;
        await BuildWriter(tenantId).CreateTextAsync("Token", projectId, SecretValue, isSecret: true);

        await BuildWriter(tenantId).UpsertTextAsync("Token", projectId, null, isSecret: true);

        Assert.Equal((SecretValue, true), await ReadRowAsync(connection, tenantId, projectId, "Token"));
    }

    /// <summary>Turning the flag off needs a new value; without one the write is refused and nothing changes.</summary>
    [Fact]
    public async Task TurningTheFlagOff_WithoutAValue_IsRefused_AndChangesNothing()
    {
        var (connection, tenantId, projectId) = await SeedAsync("FlagOff");
        await using var conn = connection;
        await BuildWriter(tenantId).CreateTextAsync("Token", projectId, SecretValue, isSecret: true);

        await Assert.ThrowsAsync<AssetInvalidInputException>(() => BuildWriter(tenantId).UpsertTextAsync("Token", projectId, null, isSecret: false));

        Assert.Equal((SecretValue, true), await ReadRowAsync(connection, tenantId, projectId, "Token"));
        Assert.True((await BuildReader(tenantId).ListAssetsAsync(projectId)).Single(a => a.Name == "Token").ValueWithheld);
    }

    /// <summary>Turning the flag off with a new value makes it a normal asset holding only the new value.</summary>
    [Fact]
    public async Task TurningTheFlagOff_WithANewValue_StoresItAndShowsIt()
    {
        var (connection, tenantId, projectId) = await SeedAsync("FlagOffValue");
        await using var conn = connection;
        await BuildWriter(tenantId).CreateTextAsync("Token", projectId, SecretValue, isSecret: true);

        await BuildWriter(tenantId).UpsertTextAsync("Token", projectId, "now-public", isSecret: false);

        Assert.Equal(("now-public", false), await ReadRowAsync(connection, tenantId, projectId, "Token"));
        var listed = (await BuildReader(tenantId).ListAssetsAsync(projectId)).Single(a => a.Name == "Token");
        Assert.False(listed.IsSecret);
        Assert.Equal("now-public", listed.ValuePreview);
    }

    /// <summary>Turning the flag on is allowed with a new value, and without one (the stored value is kept).</summary>
    [Fact]
    public async Task TurningTheFlagOn_WorksWithAndWithoutAValue()
    {
        var (connection, tenantId, projectId) = await SeedAsync("FlagOn");
        await using var conn = connection;
        var writer = BuildWriter(tenantId);
        await writer.CreateTextAsync("A", projectId, "keep-me", isSecret: false);
        await writer.CreateTextAsync("B", projectId, "replace-me", isSecret: false);

        await BuildWriter(tenantId).UpsertTextAsync("A", projectId, null, isSecret: true);
        await BuildWriter(tenantId).UpsertTextAsync("B", projectId, "replaced", isSecret: true);

        Assert.Equal(("keep-me", true), await ReadRowAsync(connection, tenantId, projectId, "A"));
        Assert.Equal(("replaced", true), await ReadRowAsync(connection, tenantId, projectId, "B"));
        var listed = await BuildReader(tenantId).ListAssetsAsync(projectId);
        Assert.All(listed, a => Assert.True(a.ValueWithheld));
    }

    /// <summary>A secret asset needs a value when it is created, and when its row does not exist yet.</summary>
    [Fact]
    public async Task SecretWithoutAValue_ForANewRow_IsRefused()
    {
        var (connection, tenantId, projectId) = await SeedAsync("NoValue");
        await using var conn = connection;

        await Assert.ThrowsAsync<AssetInvalidInputException>(() => BuildWriter(tenantId).CreateTextAsync("Token", projectId, null, isSecret: true));
        await Assert.ThrowsAsync<AssetInvalidInputException>(() => BuildWriter(tenantId).UpsertTextAsync("Token", projectId, null, isSecret: true));

        Assert.Null(await ReadRowAsync(connection, tenantId, projectId, "Token"));
    }

    /// <summary>Turning the flag on for a non-Text row with no value is refused (nothing to keep).</summary>
    [Fact]
    public async Task SecretWithoutAValue_OverANonTextRow_IsRefused()
    {
        var (connection, tenantId, projectId) = await SeedAsync("NonText");
        await using var conn = connection;
        await BuildWriter(tenantId).UpsertIntegerAsync("Limit", projectId, 5);

        await Assert.ThrowsAsync<AssetInvalidInputException>(() => BuildWriter(tenantId).UpsertTextAsync("Limit", projectId, null, isSecret: true));
    }

    /// <summary>Re-typing a secret row as another type clears the flag (the database would refuse otherwise) and the old value is gone.</summary>
    [Fact]
    public async Task RetypingASecretRow_ClearsTheFlag_AndTheOldValue()
    {
        var (connection, tenantId, projectId) = await SeedAsync("Retype");
        await using var conn = connection;
        await BuildWriter(tenantId).CreateTextAsync("Token", projectId, SecretValue, isSecret: true);

        await BuildWriter(tenantId).UpsertIntegerAsync("Token", projectId, 9);

        Assert.Equal((null, false), await ReadRowAsync(connection, tenantId, projectId, "Token"));
    }

    /// <summary>The existing non-secret three-argument writes still work and never set the flag.</summary>
    [Fact]
    public async Task OldThreeArgumentWrites_StayNonSecret()
    {
        var (connection, tenantId, projectId) = await SeedAsync("Old");
        await using var conn = connection;

        await BuildWriter(tenantId).CreateTextAsync("Greeting", projectId, "hi");
        await BuildWriter(tenantId).UpsertTextAsync("Greeting", projectId, "hi again");

        Assert.Equal(("hi again", false), await ReadRowAsync(connection, tenantId, projectId, "Greeting"));
    }
}
