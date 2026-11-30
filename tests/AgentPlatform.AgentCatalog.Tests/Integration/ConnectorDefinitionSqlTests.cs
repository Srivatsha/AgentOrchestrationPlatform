// File: ConnectorDefinitionSqlTests.cs
// Proves at SQL level (plain UPDATE/INSERT/DELETE, no service) the definition rules of migration 0045:
//   C3  Published immutability, forward-only status, delete rules (ConnectorDefinitionImmutabilitySqlTests in the threat model)
//   C4  author != publisher, including edit-then-publish by the checker (ConnectorDefinitionMakerCheckerTests, SQL half)
//   D1  one Draft per definition, unique key per tenant, key format, composite tenant FKs, manifest checks.

using Microsoft.Data.SqlClient;
using Xunit;
using static AgentPlatform.AgentCatalog.Tests.Integration.CatalogTestSupport;
using static AgentPlatform.AgentCatalog.Tests.Integration.ConnectorFrameworkSupport;

namespace AgentPlatform.AgentCatalog.Tests.Integration;

/// <summary>Direct-SQL tests of ConnectorDefinitions and ConnectorDefinitionVersions; see the file header.</summary>
public sealed class ConnectorDefinitionSqlTests
{
    /// <summary>Each frozen column of a Published version refuses a change with the immutability error (C3).</summary>
    [Theory]
    [InlineData("ManifestJson = N'{\"operations\":[1]}'")]
    [InlineData("ManifestSha256 = REPLICATE('b', 64)")]
    [InlineData("ManifestSha256 = REPLICATE('0', 64)")]
    [InlineData("AuthoredBy = @Other")]
    [InlineData("AuthoredAt = DATEADD(DAY, 1, AuthoredAt)")]
    [InlineData("PublishedBy = @Other")]
    [InlineData("PublishedAt = DATEADD(DAY, 1, PublishedAt)")]
    [InlineData("VersionNumber = 9")]
    public async Task C3_PublishedVersion_RefusesChangeToEachFrozenColumn(string setClause)
    {
        var f = await NewFixtureAsync();
        var (_, v) = await PublishedDefinitionAsync(f);
        var error = await FailsAsync($"UPDATE connectors.ConnectorDefinitionVersions SET {setClause} WHERE DefinitionVersionId = @V;", ("@V", v), ("@Other", FixedUser(6)));
        Assert.Equal(50352, error.Number);
    }

    /// <summary>The manifest of a Deprecated and of an Archived version is frozen too.</summary>
    [Fact]
    public async Task C3_DeprecatedAndArchivedVersions_RefuseContentChange()
    {
        var f = await NewFixtureAsync();
        var (_, v) = await PublishedDefinitionAsync(f);
        await ExecAsync("UPDATE connectors.ConnectorDefinitionVersions SET Status = N'Deprecated', StatusChangedBy = @U, StatusChangedAt = SYSUTCDATETIME() WHERE DefinitionVersionId = @V;", ("@U", f.Checker), ("@V", v));
        Assert.Equal(50352, (await FailsAsync("UPDATE connectors.ConnectorDefinitionVersions SET ManifestJson = N'{}' WHERE DefinitionVersionId = @V;", ("@V", v))).Number);
        await ExecAsync("UPDATE connectors.ConnectorDefinitionVersions SET Status = N'Archived' WHERE DefinitionVersionId = @V;", ("@V", v));
        Assert.Equal(50352, (await FailsAsync("UPDATE connectors.ConnectorDefinitionVersions SET ManifestJson = N'{}' WHERE DefinitionVersionId = @V;", ("@V", v))).Number);
    }

    /// <summary>Status moves forward only: Published to Deprecated to Archived is fine, every backward move is refused (C3).</summary>
    [Fact]
    public async Task C3_Status_MovesForwardOnly()
    {
        var f = await NewFixtureAsync();
        var (_, v) = await PublishedDefinitionAsync(f);
        const string setStatus = "UPDATE connectors.ConnectorDefinitionVersions SET Status = @S WHERE DefinitionVersionId = @V;";

        await ExecAsync(setStatus, ("@S", "Deprecated"), ("@V", v));
        Assert.Equal(50353, (await FailsAsync(setStatus, ("@S", "Published"), ("@V", v))).Number);
        await ExecAsync(setStatus, ("@S", "Archived"), ("@V", v));
        Assert.Equal(50353, (await FailsAsync(setStatus, ("@S", "Deprecated"), ("@V", v))).Number);
        Assert.Equal(50353, (await FailsAsync(setStatus, ("@S", "Published"), ("@V", v))).Number);
        Assert.Equal("Archived", await StatusAsync(v));
    }

    /// <summary>Published back to Draft is refused (by the content freeze, because the Draft shape would also clear the publisher).</summary>
    [Fact]
    public async Task C3_PublishedToDraft_IsRefused()
    {
        var f = await NewFixtureAsync();
        var (_, v) = await PublishedDefinitionAsync(f);
        var error = await FailsAsync("UPDATE connectors.ConnectorDefinitionVersions SET Status = N'Draft', PublishedBy = NULL, PublishedAt = NULL WHERE DefinitionVersionId = @V;", ("@V", v));
        Assert.Equal(50352, error.Number);
        Assert.Equal("Published", await StatusAsync(v));
    }

    /// <summary>A Draft can be archived directly (killed before it was ever published).</summary>
    [Fact]
    public async Task C3_DraftToArchived_IsAllowed()
    {
        var f = await NewFixtureAsync();
        var d = await NewDefinitionAsync(f.TenantId, f.Maker);
        var v = await NewVersionAsync(f.TenantId, d, f.Maker);
        await ExecAsync("UPDATE connectors.ConnectorDefinitionVersions SET Status = N'Archived', StatusChangedBy = @U, StatusChangedAt = SYSUTCDATETIME() WHERE DefinitionVersionId = @V;", ("@U", f.Checker), ("@V", v));
        Assert.Equal("Archived", await StatusAsync(v));
    }

    /// <summary>Publishing cannot change the manifest or the author in the same statement (C3, C4).</summary>
    [Theory]
    [InlineData("ManifestJson = N'{\"operations\":[\"swapped\"]}'")]
    [InlineData("AuthoredBy = @Checker")]
    public async Task C3_ContentCannotChangeWhilePublishing(string extraSet)
    {
        var f = await NewFixtureAsync();
        var d = await NewDefinitionAsync(f.TenantId, f.Maker);
        var v = await NewVersionAsync(f.TenantId, d, f.Maker);
        var error = await FailsAsync(
            $"UPDATE connectors.ConnectorDefinitionVersions SET Status = N'Published', PublishedBy = @Checker, PublishedAt = SYSUTCDATETIME(), ManifestSha256 = @H, {extraSet} WHERE DefinitionVersionId = @V;",
            ("@Checker", f.Checker), ("@H", Sha), ("@V", v));
        Assert.Equal(50358, error.Number);
        Assert.Equal("Draft", await StatusAsync(v));
    }

    /// <summary>A Published version cannot be deleted; a Draft can; a version cannot be inserted already Published.</summary>
    [Fact]
    public async Task C3_DeleteAndInsertRules()
    {
        var f = await NewFixtureAsync();
        var (d, v) = await PublishedDefinitionAsync(f);
        Assert.Equal(50356, (await FailsAsync("DELETE FROM connectors.ConnectorDefinitionVersions WHERE DefinitionVersionId = @V;", ("@V", v))).Number);

        var draft = await NewVersionAsync(f.TenantId, d, f.Maker, number: 2);
        await ExecAsync("DELETE FROM connectors.ConnectorDefinitionVersions WHERE DefinitionVersionId = @V;", ("@V", draft));
        Assert.Equal(0, await ScalarAsync("SELECT COUNT(*) FROM connectors.ConnectorDefinitionVersions WHERE DefinitionVersionId = @V;", ("@V", draft)));

        var born = await FailsAsync(
            @"INSERT INTO connectors.ConnectorDefinitionVersions (DefinitionId, TenantId, VersionNumber, Status, ManifestJson, ManifestSha256, AuthoredBy, PublishedBy, PublishedAt)
              VALUES (@D, @T, 7, N'Published', N'{}', @H, @A, @P, SYSUTCDATETIME());",
            ("@D", d), ("@T", f.TenantId), ("@H", Sha), ("@A", f.Maker), ("@P", f.Checker));
        Assert.Equal(50355, born.Number);
    }

    /// <summary>The definition's tenant, key, engine, provider and creator never change (engine and provider are frozen here, see the migration header).</summary>
    [Theory]
    [InlineData("[Key] = N'otherkey'")]
    [InlineData("EngineType = N'Browser'")]
    [InlineData("Provider = N'other'")]
    [InlineData("CreatedBy = @Other")]
    public async Task C3_DefinitionIdentity_IsImmutable(string setClause)
    {
        var f = await NewFixtureAsync();
        var d = await NewDefinitionAsync(f.TenantId, f.Maker);
        var error = await FailsAsync($"UPDATE connectors.ConnectorDefinitions SET {setClause} WHERE DefinitionId = @D;", ("@D", d), ("@Other", f.Checker));
        Assert.Equal(50351, error.Number);
    }

    /// <summary>Display fields and archive audit stay editable on a definition.</summary>
    [Fact]
    public async Task Definition_DisplayFieldsAndArchive_AreEditable()
    {
        var f = await NewFixtureAsync();
        var d = await NewDefinitionAsync(f.TenantId, f.Maker);
        await ExecAsync("UPDATE connectors.ConnectorDefinitions SET DisplayName = N'Renamed', Description = N'd', ArchivedAt = SYSUTCDATETIME(), ArchivedBy = @U WHERE DefinitionId = @D;", ("@D", d), ("@U", f.Checker));
        Assert.Equal(547, (await FailsAsync("UPDATE connectors.ConnectorDefinitions SET ArchivedBy = NULL WHERE DefinitionId = @D;", ("@D", d))).Number);
    }

    /// <summary>Publisher equal to author is refused by the trigger, even by raw SQL (C4 e).</summary>
    [Fact]
    public async Task C4_AuthorCannotPublish_ButSecondUserCan()
    {
        var f = await NewFixtureAsync();
        var d = await NewDefinitionAsync(f.TenantId, f.Maker);
        var v = await NewVersionAsync(f.TenantId, d, f.Maker);

        var self = await FailsAsync(
            "UPDATE connectors.ConnectorDefinitionVersions SET Status = N'Published', PublishedBy = AuthoredBy, PublishedAt = SYSUTCDATETIME(), ManifestSha256 = @H WHERE DefinitionVersionId = @V;",
            ("@H", Sha), ("@V", v));
        Assert.Equal(50354, self.Number);
        Assert.Equal("Draft", await StatusAsync(v));

        await PublishVersionAsync(v, f.Checker);
        Assert.Equal("Published", await StatusAsync(v));
    }

    /// <summary>A checker who edits the Draft becomes its author and then cannot publish it (C4 c); same for an importer.</summary>
    [Fact]
    public async Task C4_CheckerWhoEditsBecomesAuthor_AndCannotPublish()
    {
        var f = await NewFixtureAsync();
        var d = await NewDefinitionAsync(f.TenantId, f.Maker);
        var v = await NewVersionAsync(f.TenantId, d, f.Maker);
        await ExecAsync("UPDATE connectors.ConnectorDefinitionVersions SET ManifestJson = N'{\"edited\":true}', AuthoredBy = @C, AuthoredAt = SYSUTCDATETIME() WHERE DefinitionVersionId = @V;", ("@C", f.Checker), ("@V", v));

        var error = await FailsAsync(
            "UPDATE connectors.ConnectorDefinitionVersions SET Status = N'Published', PublishedBy = @C, PublishedAt = SYSUTCDATETIME(), ManifestSha256 = @H WHERE DefinitionVersionId = @V;",
            ("@C", f.Checker), ("@H", Sha), ("@V", v));
        Assert.Equal(50354, error.Number);

        // the original maker, no longer the author, can publish
        await PublishVersionAsync(v, f.Maker);
        Assert.Equal("Published", await StatusAsync(v));
    }

    /// <summary>The maker-checker rule also covers a jump from Draft straight to Deprecated.</summary>
    [Fact]
    public async Task C4_DraftToDeprecated_ByAuthor_IsRefused()
    {
        var f = await NewFixtureAsync();
        var d = await NewDefinitionAsync(f.TenantId, f.Maker);
        var v = await NewVersionAsync(f.TenantId, d, f.Maker);
        var error = await FailsAsync(
            "UPDATE connectors.ConnectorDefinitionVersions SET Status = N'Deprecated', PublishedBy = AuthoredBy, PublishedAt = SYSUTCDATETIME(), ManifestSha256 = @H WHERE DefinitionVersionId = @V;",
            ("@H", Sha), ("@V", v));
        Assert.Equal(50354, error.Number);
    }

    /// <summary>Only one Draft per definition; after it is published a new Draft is allowed (D1).</summary>
    [Fact]
    public async Task D1_OneDraftPerDefinition()
    {
        var f = await NewFixtureAsync();
        var d = await NewDefinitionAsync(f.TenantId, f.Maker);
        var v1 = await NewVersionAsync(f.TenantId, d, f.Maker, number: 1);
        var second = await Assert.ThrowsAsync<SqlException>(() => NewVersionAsync(f.TenantId, d, f.Maker, number: 2));
        Assert.Contains(second.Number, new[] { 2601, 2627 });

        await PublishVersionAsync(v1, f.Checker);
        await NewVersionAsync(f.TenantId, d, f.Maker, number: 2);
    }

    /// <summary>Version numbers are unique per definition and the key is unique per tenant.</summary>
    [Fact]
    public async Task D1_UniqueVersionNumberAndTenantKey()
    {
        var f = await NewFixtureAsync();
        var d = await NewDefinitionAsync(f.TenantId, f.Maker);
        var v1 = await NewVersionAsync(f.TenantId, d, f.Maker, number: 1);
        await PublishVersionAsync(v1, f.Checker);
        var dup = await Assert.ThrowsAsync<SqlException>(() => NewVersionAsync(f.TenantId, d, f.Maker, number: 1));
        Assert.Equal(2627, dup.Number);

        var key = (string)(await ScalarStringAsync("SELECT [Key] FROM connectors.ConnectorDefinitions WHERE DefinitionId = @D;", ("@D", d)))!;
        var sameKey = await FailsAsync(
            "INSERT INTO connectors.ConnectorDefinitions (TenantId, [Key], EngineType, Provider, DisplayName, IconKey, CreatedBy) VALUES (@T, @K, N'HttpApi', N'generic', N'x', N'globe', @U);",
            ("@T", f.TenantId), ("@K", key), ("@U", f.Maker));
        Assert.Equal(2627, sameKey.Number);

        // the same key in another tenant is fine
        await using var secondTenant = await HoldSecondTenantAsync();
        var other = await NewFixtureAsync(FixedTestData.TestSettings);
        await ExecAsync(
            "INSERT INTO connectors.ConnectorDefinitions (TenantId, [Key], EngineType, Provider, DisplayName, IconKey, CreatedBy) VALUES (@T, @K, N'HttpApi', N'generic', N'x', N'globe', @U);",
            ("@T", other.TenantId), ("@K", key), ("@U", other.Maker));
    }

    /// <summary>The key format, icon format and manifest limits are enforced by CHECK constraints.</summary>
    [Theory]
    [InlineData("A", "globe")]
    [InlineData("1abc", "globe")]
    [InlineData("a", "globe")]
    [InlineData("ab cd", "globe")]
    [InlineData("ab/cd", "globe")]
    [InlineData("aB", "globe")]
    [InlineData("a:b", "globe")]
    [InlineData("a@b", "globe")]
    [InlineData("a\\b", "globe")]
    [InlineData("abc", "gl/obe")]
    [InlineData("abc", "gl:obe")]
    [InlineData("abc", "https://evil.example/x.svg")]
    [InlineData("abc", "Globe")]
    [InlineData("abc", "")]
    public async Task D1_KeyAndIconFormatChecks(string key, string icon)
    {
        // Holds Test Settings: the valid keys of D1_KeyLengthBoundaries (which "aB" would clash with) only ever live there, under the same lock.
        await using var held = await HoldSecondTenantAsync();
        var f = await NewFixtureAsync(FixedTestData.TestSettings);
        var error = await FailsAsync(
            "INSERT INTO connectors.ConnectorDefinitions (TenantId, [Key], EngineType, Provider, DisplayName, IconKey, CreatedBy) VALUES (@T, @K, N'HttpApi', N'generic', N'x', @I, @U);",
            ("@T", f.TenantId), ("@K", key), ("@I", icon), ("@U", f.Maker));
        Assert.Equal(547, error.Number);
    }

    /// <summary>Keys of 2 and 64 allowed characters pass; 65 fails.</summary>
    [Fact]
    public async Task D1_KeyLengthBoundaries()
    {
        // The two valid keys have fixed text ("ab" and a 64-character key), unique per tenant, so the test holds Test Settings and deletes both rows again in finally.
        await using var held = await HoldSecondTenantAsync();
        var f = await NewFixtureAsync(FixedTestData.TestSettings);
        const string insert = "INSERT INTO connectors.ConnectorDefinitions (TenantId, [Key], EngineType, Provider, DisplayName, IconKey, CreatedBy) VALUES (@T, @K, N'HttpApi', N'generic', N'x', N'globe', @U);";
        var longKey = "a" + new string('b', 60) + "._-";
        try
        {
            await ExecAsync(insert, ("@T", f.TenantId), ("@K", "ab"), ("@U", f.Maker));
            await ExecAsync(insert, ("@T", f.TenantId), ("@K", longKey), ("@U", f.Maker));
            // 65 characters do not fit the NVARCHAR(64) column at all: SQL Server raises string-truncation 2628 (8152 on older compatibility levels) before the CHECK can run.
            var tooLong = await FailsAsync(insert, ("@T", f.TenantId), ("@K", "a" + new string('b', 64)), ("@U", f.Maker));
            Assert.Contains(tooLong.Number, new[] { 2628, 8152 });
            Assert.Equal(547, (await FailsAsync(insert, ("@T", f.TenantId), ("@K", "a"), ("@U", f.Maker))).Number); // a single character is under the 2-character minimum
        }
        finally
        {
            await ExecAsync("DELETE FROM connectors.ConnectorDefinitions WHERE TenantId IN (@T, @Main) AND [Key] IN (@A, @B);", ("@T", f.TenantId), ("@Main", FixedTestData.TestMain), ("@A", "ab"), ("@B", longKey)); // Test Main too: earlier versions of this test left the two keys there
        }
    }

    /// <summary>The manifest must be JSON and at most 1,048,576 bytes; a published version needs its hash.</summary>
    [Fact]
    public async Task D1_ManifestAndPublishFieldChecks()
    {
        var f = await NewFixtureAsync();
        var d = await NewDefinitionAsync(f.TenantId, f.Maker);
        const string insert = "INSERT INTO connectors.ConnectorDefinitionVersions (DefinitionId, TenantId, VersionNumber, Status, ManifestJson, AuthoredBy) VALUES (@D, @T, @N, N'Draft', @M, @A);";
        Assert.Equal(547, (await FailsAsync(insert, ("@D", d), ("@T", f.TenantId), ("@N", 1), ("@M", "not json"), ("@A", f.Maker))).Number);

        var huge = "{\"x\":\"" + new string('a', 524_300) + "\"}"; // over 512 K characters
        Assert.Equal(547, (await FailsAsync(insert, ("@D", d), ("@T", f.TenantId), ("@N", 1), ("@M", huge), ("@A", f.Maker))).Number);

        var v = await NewVersionAsync(f.TenantId, d, f.Maker);
        var noHash = await FailsAsync("UPDATE connectors.ConnectorDefinitionVersions SET Status = N'Published', PublishedBy = @P, PublishedAt = SYSUTCDATETIME() WHERE DefinitionVersionId = @V;", ("@P", f.Checker), ("@V", v));
        Assert.Equal(547, noHash.Number);
    }

    /// <summary>Composite tenant FKs: a version whose tenant differs from its definition's, and a connection of another tenant's definition, are refused.</summary>
    [Fact]
    public async Task D1_CompositeTenantForeignKeys()
    {
        var a = await NewFixtureAsync();
        var b = await NewFixtureAsync(FixedTestData.AcmeCorp);
        var defA = await NewDefinitionAsync(a.TenantId, a.Maker);

        var crossVersion = await Assert.ThrowsAsync<SqlException>(() => NewVersionAsync(b.TenantId, defA, b.Maker));
        Assert.Equal(547, crossVersion.Number);
        var crossConnection = await Assert.ThrowsAsync<SqlException>(() => NewConnectionAsync(b.TenantId, defA, b.Maker));
        Assert.Equal(547, crossConnection.Number);
    }

    /// <summary>Reads one string value.</summary>
    private static async Task<string?> ScalarStringAsync(string sql, params (string Name, object? Value)[] parameters)
    {
        await using var connection = new SqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        return (string?)await command.ExecuteScalarAsync();
    }

    /// <summary>Reads a version's status.</summary>
    private static async Task<string?> StatusAsync(Guid versionId) =>
        await ScalarStringAsync("SELECT Status FROM connectors.ConnectorDefinitionVersions WHERE DefinitionVersionId = @V;", ("@V", versionId));
}
