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
//  - another tenant's list never contains the row;
//  - revision 1: a secret value shorter than 8 characters is refused on create, replace and turn-on (with a new
//    value, or with the stored value too short), with the fixed message and nothing changed; a missing isSecret
//    keeps the stored flag (a new asset is not secret), and only an explicit false turns it off.

namespace AgentPlatform.AssetsService.Tests.Integration;

using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging.Abstractions;

using AgentPlatform.AssetsService.Application.Services;
using AgentPlatform.AssetsService.Domain.Exceptions;
using AgentPlatform.AssetsService.Infrastructure.Persistence;
using AgentPlatform.AssetsService.Tests.Fakes;

using Xunit;

/// <summary>Secret Text assets against the real database.</summary>
public sealed class AssetSecretIntegrationTests : IAsyncLifetime
{
    private TestTenantHold _hold = null!;

    /// <summary>Takes the exclusive hold on the Test Settings tenant and the Test Isolation tenant (the other tenant) for this test (strips persona grants, purges leftovers).</summary>
    /// <returns>A task that completes when the locks are held.</returns>
    public async Task InitializeAsync() => _hold = await TestTenantHold.AcquireAsync(withOther: true);

    /// <summary>Releases the hold: purges the workflow, run, approval and asset rows this test made and lets the lock reset restore the fixed state.</summary>
    /// <returns>A task that completes when the locks are released.</returns>
    public async Task DisposeAsync() => await _hold.DisposeAsync();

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
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "src", "DataModel", "AgentPlatform.DataModel.Migrations", "Scripts", "Schema", "0036_Assets_IsSecret.sql")))
        {
            directory = directory.Parent;
        }

        Assert.NotNull(directory);
        var script = await File.ReadAllTextAsync(Path.Combine(directory!.FullName, "src", "DataModel", "AgentPlatform.DataModel.Migrations", "Scripts", "Schema", "0036_Assets_IsSecret.sql"));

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
        var otherTenantId = await TestSupport.SeedOtherTenantAsync(connection);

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
        await writer.CreateTextAsync("A", projectId, "keep-me-1234", isSecret: false);
        await writer.CreateTextAsync("B", projectId, "replace-me", isSecret: false);

        await BuildWriter(tenantId).UpsertTextAsync("A", projectId, null, isSecret: true);
        await BuildWriter(tenantId).UpsertTextAsync("B", projectId, "replaced", isSecret: true);

        Assert.Equal(("keep-me-1234", true), await ReadRowAsync(connection, tenantId, projectId, "A"));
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

    // ------------------------------------------------------------------ revision 1: minimum length and null flag

    /// <summary>The fixed message the Console mirrors.</summary>
    private const string TooShort = "A secret value must be at least 8 characters.";

    /// <summary>Create refuses a 7 character secret with the fixed message and stores nothing; 8 characters is accepted.</summary>
    [Fact]
    public async Task ShortSecret_OnCreate_IsRefused_AndEightCharactersIsAccepted()
    {
        var (connection, tenantId, projectId) = await SeedAsync("ShortCreate");
        await using var conn = connection;

        var refused = await Assert.ThrowsAsync<AssetInvalidInputException>(() => BuildWriter(tenantId).CreateTextAsync("Token", projectId, "1234567", isSecret: true));
        Assert.Equal(TooShort, refused.Message);
        Assert.Null(await ReadRowAsync(connection, tenantId, projectId, "Token"));

        await BuildWriter(tenantId).CreateTextAsync("Token", projectId, "12345678", isSecret: true);
        Assert.Equal(("12345678", true), await ReadRowAsync(connection, tenantId, projectId, "Token"));
    }

    /// <summary>Replacing a secret's value with a short one is refused (explicit flag, and with the flag omitted) and the old value stays.</summary>
    [Fact]
    public async Task ShortSecret_OnReplace_IsRefused_AndTheOldValueStays()
    {
        var (connection, tenantId, projectId) = await SeedAsync("ShortReplace");
        await using var conn = connection;
        await BuildWriter(tenantId).CreateTextAsync("Token", projectId, SecretValue, isSecret: true);

        var explicitFlag = await Assert.ThrowsAsync<AssetInvalidInputException>(() => BuildWriter(tenantId).UpsertTextAsync("Token", projectId, "short", isSecret: true));
        var omittedFlag = await Assert.ThrowsAsync<AssetInvalidInputException>(() => BuildWriter(tenantId).UpsertTextAsync("Token", projectId, "short", isSecret: null));

        Assert.Equal(TooShort, explicitFlag.Message);
        Assert.Equal(TooShort, omittedFlag.Message);
        Assert.Equal((SecretValue, true), await ReadRowAsync(connection, tenantId, projectId, "Token"));
    }

    /// <summary>Turning the flag on with a short new value is refused and the row stays plain.</summary>
    [Fact]
    public async Task ShortSecret_WhenTurningTheFlagOn_WithANewShortValue_IsRefused()
    {
        var (connection, tenantId, projectId) = await SeedAsync("ShortTurnOn");
        await using var conn = connection;
        await BuildWriter(tenantId).CreateTextAsync("Greeting", projectId, "a long enough greeting", isSecret: false);

        var refused = await Assert.ThrowsAsync<AssetInvalidInputException>(() => BuildWriter(tenantId).UpsertTextAsync("Greeting", projectId, "tiny", isSecret: true));

        Assert.Equal(TooShort, refused.Message);
        Assert.Equal(("a long enough greeting", false), await ReadRowAsync(connection, tenantId, projectId, "Greeting"));
    }

    /// <summary>Turning the flag on WITHOUT a value is refused when the stored value is shorter than 8 (checked on the server, value not returned), and works at exactly 8.</summary>
    [Fact]
    public async Task ShortStoredValue_WhenTurningTheFlagOnWithoutAValue_IsRefused()
    {
        var (connection, tenantId, projectId) = await SeedAsync("ShortStored");
        await using var conn = connection;
        var writer = BuildWriter(tenantId);
        await writer.CreateTextAsync("Short", projectId, "seven77", isSecret: false);
        await writer.CreateTextAsync("Empty", projectId, string.Empty, isSecret: false);
        await writer.CreateTextAsync("Exact", projectId, "eight888", isSecret: false);

        var short1 = await Assert.ThrowsAsync<AssetInvalidInputException>(() => BuildWriter(tenantId).UpsertTextAsync("Short", projectId, null, isSecret: true));
        await Assert.ThrowsAsync<AssetInvalidInputException>(() => BuildWriter(tenantId).UpsertTextAsync("Empty", projectId, null, isSecret: true));
        await BuildWriter(tenantId).UpsertTextAsync("Exact", projectId, null, isSecret: true);

        Assert.Equal(TooShort, short1.Message);
        Assert.Equal(("seven77", false), await ReadRowAsync(connection, tenantId, projectId, "Short"));
        Assert.Equal((string.Empty, false), await ReadRowAsync(connection, tenantId, projectId, "Empty"));
        Assert.Equal(("eight888", true), await ReadRowAsync(connection, tenantId, projectId, "Exact"));
    }

    /// <summary>A missing isSecret keeps the stored flag, with or without a new value; only an explicit false turns it off; a new asset with no flag is not secret.</summary>
    [Fact]
    public async Task MissingIsSecret_KeepsTheStoredFlag_AndOnlyAnExplicitFalseTurnsItOff()
    {
        var (connection, tenantId, projectId) = await SeedAsync("NullFlag");
        await using var conn = connection;
        await BuildWriter(tenantId).CreateTextAsync("Token", projectId, SecretValue, isSecret: true);
        await BuildWriter(tenantId).CreateTextAsync("Plain", projectId, "plain value", isSecret: null);

        // New asset with no flag: not secret.
        Assert.Equal(("plain value", false), await ReadRowAsync(connection, tenantId, projectId, "Plain"));

        // Edit with a value and no flag: secret stays secret (and the value is replaced).
        await BuildWriter(tenantId).UpsertTextAsync("Token", projectId, "replaced-secret-1", isSecret: null);
        Assert.Equal(("replaced-secret-1", true), await ReadRowAsync(connection, tenantId, projectId, "Token"));

        // Edit with no value and no flag: secret stays secret, value kept.
        await BuildWriter(tenantId).UpsertTextAsync("Token", projectId, null, isSecret: null);
        Assert.Equal(("replaced-secret-1", true), await ReadRowAsync(connection, tenantId, projectId, "Token"));

        // A plain asset edited with no flag stays plain.
        await BuildWriter(tenantId).UpsertTextAsync("Plain", projectId, "still plain", isSecret: null);
        Assert.Equal(("still plain", false), await ReadRowAsync(connection, tenantId, projectId, "Plain"));

        // Only an explicit false turns it off, and then still needs a new value.
        await Assert.ThrowsAsync<AssetInvalidInputException>(() => BuildWriter(tenantId).UpsertTextAsync("Token", projectId, null, isSecret: false));
        await BuildWriter(tenantId).UpsertTextAsync("Token", projectId, "now public", isSecret: false);
        Assert.Equal(("now public", false), await ReadRowAsync(connection, tenantId, projectId, "Token"));
    }
}
