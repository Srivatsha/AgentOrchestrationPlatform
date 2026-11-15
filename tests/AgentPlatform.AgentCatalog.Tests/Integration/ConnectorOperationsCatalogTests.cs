// File: ConnectorOperationsCatalogTests.cs
// Real-database tests for migration 0044_Connectors_OperationsCatalog.sql (build-connector-operations-catalog):
// the Planned-only operations seed (40 rows, Source 'Migration', no HttpApi rows: the Runner registers HttpApi itself),
// the new ConnectorRegistry columns (EngineType, Source, nullable TenantId), the new ConnectorOperations columns
// (SchemaVersion default 1, Source check), the shape of the table's constraints, the grants arrangement for the one
// shared app_role (INSERT/UPDATE allowed for the registrar, DELETE denied), agents.ToolVersions.ConnectorOperationKey
// (composite foreign key, NULL allowed, frozen once Published), and the migration plus the dev seed being safe to run again.
// The re-run test ALTERs a trigger on agents.ToolVersions, so its class runs alone (no parallel collections).

using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using Xunit;
using static AgentPlatform.AgentCatalog.Tests.Integration.CatalogTestSupport;

namespace AgentPlatform.AgentCatalog.Tests.Integration;

/// <summary>Collection that runs without any other collection in parallel, for tests that change shared schema objects.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class SchemaMutatingCollection
{
    /// <summary>Name used by [Collection].</summary>
    public const string Name = "SchemaMutating";
}

/// <summary>Asserts the shape, seed and guards of the connector operations catalog; see the file header.</summary>
[Collection(SchemaMutatingCollection.Name)]
public sealed class ConnectorOperationsCatalogTests
{
    private const string SeededOps = "FROM connectors.ConnectorOperations WHERE Source = 'Migration'";

    /// <summary>Reads rows as pipe-joined text so a test can compare whole result sets.</summary>
    /// <param name="sql">The query.</param>
    /// <returns>One string per row.</returns>
    private static async Task<List<string>> RowsAsync(string sql)
    {
        await using var connection = new SqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        var rows = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            rows.Add(string.Join("|", Enumerable.Range(0, reader.FieldCount).Select(i => reader.GetValue(i).ToString())));
        }

        return rows;
    }

    /// <summary>Runs a statement that SQL Server must refuse.</summary>
    /// <param name="sql">The statement.</param>
    /// <param name="parameters">Name and value pairs.</param>
    /// <returns>The error raised.</returns>
    private static async Task<SqlException> FailsAsync(string sql, params (string Name, object? Value)[] parameters) =>
        await Assert.ThrowsAsync<SqlException>(() => ExecAsync(sql, parameters));

    /// <summary>Runs a statement as app_user (a member of app_role, the shared runtime role) and reverts.</summary>
    /// <param name="sql">The statement.</param>
    private static Task AsAppUserAsync(string sql) => ExecAsync($"EXECUTE AS USER = 'app_user'; {sql}; REVERT;");

    /// <summary>The seeded counts per connector and status are exactly the documented Planned ones; the migration seeds no HttpApi row.</summary>
    [Fact]
    public async Task Seed_HasPlannedConnectorsOnly()
    {
        var rows = await RowsAsync($"SELECT ConnectorType, Status, COUNT(*) {SeededOps} GROUP BY ConnectorType, Status ORDER BY 1, 2;");
        Assert.Equal(new[] { "BrowserAutomation|Planned|34", "Mainframe3270|Planned|4", "Slack|Planned|2" }, rows);
        Assert.Equal(40, await ScalarAsync($"SELECT COUNT(*) {SeededOps};"));
        Assert.Empty(await RowsAsync("SELECT 1 FROM connectors.ConnectorOperations WHERE ConnectorType = 'HttpApi' AND Source = 'Migration';"));
    }

    /// <summary>The browser set is grouped into the five documented categories with the documented sizes.</summary>
    [Fact]
    public async Task Seed_BrowserOperations_AreGroupedByCategory()
    {
        var rows = await RowsAsync("SELECT Category, COUNT(*) FROM connectors.ConnectorOperations WHERE ConnectorType = 'BrowserAutomation' GROUP BY Category ORDER BY 1;");
        Assert.Equal(new[] { "Browser session|11", "Element interaction|10", "High risk|3", "Reading and extraction|7", "Synchronization|3" }, rows);
    }

    /// <summary>Nothing the migration seeds is Available: the honesty flag is only ever raised by a runtime registering itself.</summary>
    [Fact]
    public async Task MigrationSeed_HasNoAvailableOperation()
    {
        Assert.Empty(await RowsAsync($"SELECT ConnectorType + '.' + OperationKey {SeededOps} AND Status <> 'Planned';"));
    }

    /// <summary>Risk is High for exactly the three flagged browser operations, all in the High risk category and all Planned.</summary>
    [Fact]
    public async Task HighRisk_IsExactlyTheThreeBrowserOperations()
    {
        var rows = await RowsAsync("SELECT OperationKey + '|' + Category + '|' + Status FROM connectors.ConnectorOperations WHERE Risk = 'High' ORDER BY OperationKey;");
        Assert.Equal(new[] { "block_user_input|High risk|Planned", "inject_javascript|High risk|Planned", "set_browser_data|High risk|Planned" }, rows);
        Assert.Empty(await RowsAsync("SELECT 1 FROM connectors.ConnectorOperations WHERE Category = 'High risk' AND Risk <> 'High';"));
    }

    /// <summary>Both schema columns are valid JSON Schema objects on every seeded row; every row has an output schema.</summary>
    [Fact]
    public async Task Seed_SchemasAreValidJsonObjects()
    {
        var rows = await RowsAsync($"SELECT ConnectorType + '.' + OperationKey + '|' + InputSchema + '|' + OutputSchema {SeededOps};");
        Assert.Equal(40, rows.Count);
        foreach (var row in rows)
        {
            var parts = row.Split('|', 3);
            foreach (var json in new[] { parts[1], parts[2] })
            {
                using var doc = JsonDocument.Parse(json);
                Assert.Equal(JsonValueKind.Object, doc.RootElement.ValueKind);
                Assert.Equal("object", doc.RootElement.GetProperty("type").GetString());
            }
        }
    }

    /// <summary>Seeded operations start at SchemaVersion 1 with Source 'Migration'; a row inserted without SchemaVersion also gets 1.</summary>
    [Fact]
    public async Task SchemaVersion_DefaultsToOne_AndSourceIsMigrationForTheSeed()
    {
        Assert.Equal(new[] { "1|Migration|40" }, await RowsAsync($"SELECT SchemaVersion, Source, COUNT(*) {SeededOps} GROUP BY SchemaVersion, Source;"));
        var key = "ver_" + Guid.NewGuid().ToString("N")[..8];
        try
        {
            await ExecAsync($"INSERT INTO connectors.ConnectorOperations (ConnectorType, OperationKey, DisplayName, Category, Description, InputSchema, OutputSchema, SideEffect, Source) VALUES ('Slack', '{key}', 'x', 'x', 'x', '{{}}', '{{}}', 'Read', 'Definition');");
            Assert.Equal(1, await ScalarAsync($"SELECT SchemaVersion FROM connectors.ConnectorOperations WHERE OperationKey = '{key}';"));
            Assert.Equal(547, (await FailsAsync($"UPDATE connectors.ConnectorOperations SET SchemaVersion = 0 WHERE OperationKey = '{key}';")).Number);
        }
        finally
        {
            await ExecAsync($"DELETE FROM connectors.ConnectorOperations WHERE OperationKey = '{key}';");
        }
    }

    /// <summary>Source has no default (every writer must say where the row came from) and only the three documented values pass.</summary>
    [Fact]
    public async Task OperationSource_IsRequiredAndChecked()
    {
        var noSource = await FailsAsync("INSERT INTO connectors.ConnectorOperations (ConnectorType, OperationKey, DisplayName, Category, Description, InputSchema, OutputSchema, SideEffect) VALUES ('Slack', 'no_source', 'x', 'x', 'x', '{}', '{}', 'Read');");
        Assert.Equal(515, noSource.Number);
        var bogus = await FailsAsync("INSERT INTO connectors.ConnectorOperations (ConnectorType, OperationKey, DisplayName, Category, Description, InputSchema, OutputSchema, SideEffect, Source) VALUES ('Slack', 'bad_source', 'x', 'x', 'x', '{}', '{}', 'Read', 'Elsewhere');");
        Assert.Equal(547, bogus.Number);
    }

    /// <summary>type_into offers literal text OR a credential scope reference, never both, and carries a scope hint.</summary>
    [Fact]
    public async Task TypeInto_OffersSecureReference_AndHasScopeHint()
    {
        var rows = await RowsAsync("SELECT InputSchema + '|' + ISNULL(CredentialScopeHint, '') + '|' + SideEffect FROM connectors.ConnectorOperations WHERE ConnectorType = 'BrowserAutomation' AND OperationKey = 'type_into';");
        var parts = Assert.Single(rows).Split('|', 3);
        using var doc = JsonDocument.Parse(parts[0]);
        var props = doc.RootElement.GetProperty("properties");
        Assert.True(props.TryGetProperty("text", out _));
        var secure = props.GetProperty("secureTextRef");
        Assert.Equal("object", secure.GetProperty("type").GetString());
        Assert.True(secure.GetProperty("properties").TryGetProperty("credentialScope", out _));
        Assert.Equal(2, doc.RootElement.GetProperty("oneOf").GetArrayLength());
        Assert.DoesNotContain(doc.RootElement.GetProperty("required").EnumerateArray().Select(r => r.GetString()), r => r is "text" or "secureTextRef");
        Assert.False(parts[1].Length == 0);
        Assert.Equal("Write", parts[2]);
    }

    /// <summary>Every element operation carries target, timeoutMs and waitForPageLoad, and the target model offers the four forms.</summary>
    [Fact]
    public async Task ElementOperations_CarryTheCommonTargetModel()
    {
        string[] elementOps = { "click", "type_into", "set_text", "hover", "set_checked", "select_item", "send_hotkey", "drag_and_drop", "scroll", "set_focus", "get_text", "get_attribute", "extract_table", "find_elements", "for_each_element", "take_screenshot", "ocr_text", "wait_for_element", "element_exists" };
        foreach (var key in elementOps)
        {
            var rows = await RowsAsync($"SELECT InputSchema FROM connectors.ConnectorOperations WHERE ConnectorType = 'BrowserAutomation' AND OperationKey = '{key}';");
            using var doc = JsonDocument.Parse(Assert.Single(rows));
            var props = doc.RootElement.GetProperty("properties");
            Assert.True(props.TryGetProperty("timeoutMs", out _), key);
            var wait = props.GetProperty("waitForPageLoad").GetProperty("enum").EnumerateArray().Select(e => e.GetString()).ToArray();
            Assert.Equal(new[] { "none", "interactive", "complete" }, wait);
            var forms = doc.RootElement.GetProperty("$defs").GetProperty("target").GetProperty("oneOf").EnumerateArray()
                .Select(o => o.GetProperty("required")[0].GetString()).ToArray();
            Assert.Equal(new[] { "strictSelector", "fuzzySelector", "anchor", "image" }, forms);
        }
    }

    /// <summary>Every Write/Read flag is one of the two values, mutating operations are Write and pure reads are Read.</summary>
    [Fact]
    public async Task SideEffects_AreSensible()
    {
        var reads = await RowsAsync("SELECT OperationKey FROM connectors.ConnectorOperations WHERE ConnectorType = 'BrowserAutomation' AND SideEffect = 'Read' ORDER BY 1;");
        Assert.Contains("get_text", reads);
        Assert.Contains("extract_table", reads);
        Assert.DoesNotContain("click", reads);
        Assert.Equal("Write", (await RowsAsync("SELECT SideEffect FROM connectors.ConnectorOperations WHERE ConnectorType = 'Slack' AND OperationKey = 'post_message';")).Single());
        Assert.Equal("Read", (await RowsAsync("SELECT SideEffect FROM connectors.ConnectorOperations WHERE ConnectorType = 'Mainframe3270' AND OperationKey = 'read_field';")).Single());
    }

    /// <summary>The Planned connectors' registry rows carry their engine, Source 'Migration' and no tenant; the same capability flags come from the schema migration.</summary>
    [Fact]
    public async Task PlannedConnectors_HaveEngineSourceAndCapabilities_FromTheMigration()
    {
        var registry = await RowsAsync("SELECT ConnectorType, EngineType, Source, ISNULL(CONVERT(NVARCHAR(40), TenantId), 'null') FROM connectors.ConnectorRegistry WHERE ConnectorType IN ('BrowserAutomation','Mainframe3270','Slack') ORDER BY 1;");
        Assert.Equal(new[] { "BrowserAutomation|Browser|Migration|null", "Mainframe3270|Mainframe3270|Migration|null", "Slack|Slack|Migration|null" }, registry);
        var caps = await RowsAsync("SELECT r.ConnectorType, c.Capability FROM connectors.ConnectorCapabilities c JOIN connectors.ConnectorRegistry r ON r.ConnectorId = c.ConnectorId WHERE r.ConnectorType IN ('BrowserAutomation','Mainframe3270','Slack') ORDER BY 1, 2;");
        Assert.Equal(new[] { "BrowserAutomation|FileUpload", "BrowserAutomation|ScreenRecording", "BrowserAutomation|Screenshot", "Mainframe3270|ScreenRecording", "Slack|FileUpload" }, caps);
    }

    /// <summary>The dev-seed HttpApi row names the HttpApi engine; EngineType and Source are NOT NULL and TenantId is nullable.</summary>
    [Fact]
    public async Task RegistryColumns_HaveTheDocumentedShape()
    {
        await CreateTenantAsync(); // ensures the HttpApi row exists even on a database seeded without the dev seed
        Assert.Equal("HttpApi", (await RowsAsync("SELECT EngineType FROM connectors.ConnectorRegistry WHERE ConnectorType = 'HttpApi';")).Single());
        var shape = await RowsAsync("SELECT name + '|' + CASE is_nullable WHEN 1 THEN 'null' ELSE 'notnull' END FROM sys.columns WHERE object_id = OBJECT_ID('connectors.ConnectorRegistry') AND name IN ('EngineType','Source','TenantId') ORDER BY name;");
        Assert.Equal(new[] { "EngineType|notnull", "Source|notnull", "TenantId|null" }, shape);
        Assert.Empty(await RowsAsync("SELECT 1 FROM connectors.ConnectorRegistry WHERE EngineType = '' OR TenantId IS NOT NULL;"));
    }

    /// <summary>A registry row needs an engine and a valid Source; TenantId must name a real tenant; ConnectorType stays globally unique.</summary>
    [Fact]
    public async Task RegistryConstraints_AreEnforced()
    {
        Assert.Equal(515, (await FailsAsync("INSERT INTO connectors.ConnectorRegistry (ConnectorType, DisplayName, Version, Source) VALUES ('NoEngine', 'x', '1', 'Builtin');")).Number);
        Assert.Equal(515, (await FailsAsync("INSERT INTO connectors.ConnectorRegistry (ConnectorType, DisplayName, Version, EngineType) VALUES ('NoSource', 'x', '1', 'X');")).Number);
        Assert.Equal(547, (await FailsAsync("INSERT INTO connectors.ConnectorRegistry (ConnectorType, DisplayName, Version, EngineType, Source) VALUES ('BadSource', 'x', '1', 'X', 'Elsewhere');")).Number);
        Assert.Equal(547, (await FailsAsync("INSERT INTO connectors.ConnectorRegistry (ConnectorType, DisplayName, Version, EngineType, Source, TenantId) VALUES ('BadTenant', 'x', '1', 'X', 'Definition', NEWID());")).Number);

        var tenant = await CreateTenantAsync();
        var type = "TenantCustom" + Guid.NewGuid().ToString("N")[..8];
        try
        {
            await ExecAsync("INSERT INTO connectors.ConnectorRegistry (ConnectorType, DisplayName, Version, EngineType, Source, TenantId) VALUES (@C, 'x', '1', 'HttpApi', 'Definition', @T);", ("@C", type), ("@T", tenant));
            var duplicate = await FailsAsync("INSERT INTO connectors.ConnectorRegistry (ConnectorType, DisplayName, Version, EngineType, Source, TenantId) VALUES (@C, 'x', '1', 'HttpApi', 'Definition', NULL);", ("@C", type));
            Assert.Equal(2627, duplicate.Number);
        }
        finally
        {
            await ExecAsync("DELETE FROM connectors.ConnectorRegistry WHERE ConnectorType = @C;", ("@C", type));
            await ExecAsync("DELETE FROM tenancy.Tenants WHERE TenantId = @T;", ("@T", tenant));
        }
    }

    /// <summary>A second row with the same connector and key is refused (unique constraint).</summary>
    [Fact]
    public async Task DuplicateKey_IsRefused()
    {
        var error = await FailsAsync(InsertSql("Slack", "post_message", "Read", "Normal", "Planned"));
        Assert.Equal(2627, error.Number);
    }

    /// <summary>Bad SideEffect, Risk, Status, key format and an unknown connector are each refused, and refused rows leave nothing behind.</summary>
    [Theory]
    [InlineData("Slack", "bad_side", "Delete", "Normal", "Planned", 547)]
    [InlineData("Slack", "bad_risk", "Read", "Critical", "Planned", 547)]
    [InlineData("Slack", "bad_status", "Read", "Normal", "Live", 547)]
    [InlineData("Slack", "Bad-Key", "Read", "Normal", "Planned", 547)]
    [InlineData("Slack", "", "Read", "Normal", "Planned", 547)]
    [InlineData("NoSuchConnector", "x", "Read", "Normal", "Planned", 547)]
    public async Task InvalidValues_AreRefused(string connector, string key, string side, string risk, string status, int expectedError)
    {
        var before = await ScalarAsync("SELECT COUNT(*) FROM connectors.ConnectorOperations;");
        var error = await FailsAsync(InsertSql(connector, key, side, risk, status));
        Assert.Equal(expectedError, error.Number);
        Assert.Equal(before, await ScalarAsync("SELECT COUNT(*) FROM connectors.ConnectorOperations;"));
    }

    /// <summary>A schema column that is not JSON is refused.</summary>
    [Fact]
    public async Task NonJsonSchema_IsRefused()
    {
        var error = await FailsAsync(
            "INSERT INTO connectors.ConnectorOperations (ConnectorType, OperationKey, DisplayName, Category, Description, InputSchema, OutputSchema, SideEffect, Source) VALUES ('Slack', 'not_json', 'x', 'x', 'x', 'not json', '{}', 'Read', 'Definition');");
        Assert.Equal(547, error.Number);
        error = await FailsAsync(
            "INSERT INTO connectors.ConnectorOperations (ConnectorType, OperationKey, DisplayName, Category, Description, InputSchema, OutputSchema, SideEffect, Source) VALUES ('Slack', 'not_json', 'x', 'x', 'x', '{}', '[', 'Read', 'Definition');");
        Assert.Equal(547, error.Number);
    }

    /// <summary>On the three catalog tables app_role holds only a DENY on DELETE; INSERT and UPDATE stay with the schema-wide grant for the registrar.</summary>
    [Fact]
    public async Task AppRole_DeleteIsDenied_OnAllThreeCatalogTables()
    {
        foreach (var table in new[] { "ConnectorRegistry", "ConnectorCapabilities", "ConnectorOperations" })
        {
            var rows = await RowsAsync(
                $@"SELECT p.permission_name + '|' + p.state_desc FROM sys.database_permissions p
                   WHERE p.class = 1 AND p.grantee_principal_id = DATABASE_PRINCIPAL_ID('app_role')
                     AND p.major_id = OBJECT_ID('connectors.{table}') ORDER BY 1;");
            Assert.Equal(new[] { "DELETE|DENY" }, rows);
        }
    }

    /// <summary>
    /// Behaviour of the shared runtime principal (app_user, a member of app_role): it can register (INSERT, UPDATE) in
    /// the three catalog tables and read them, but cannot DELETE. The Platform API shares this principal today, so it
    /// is not read-only; that isolation gap is documented in the migration header.
    /// </summary>
    [Fact]
    public async Task AppUser_CanRegisterButNotDelete_InTheCatalog()
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var type = "RegTest" + suffix;
        var key = "reg_" + suffix;
        try
        {
            await AsAppUserAsync($"INSERT INTO connectors.ConnectorRegistry (ConnectorType, DisplayName, Version, EngineType, Source) VALUES ('{type}', 'x', '1', 'HttpApi', 'Builtin')");
            await AsAppUserAsync($"UPDATE connectors.ConnectorRegistry SET Version = '2' WHERE ConnectorType = '{type}'");
            await AsAppUserAsync($"INSERT INTO connectors.ConnectorCapabilities (ConnectorId, Capability) SELECT ConnectorId, 'TestCap' FROM connectors.ConnectorRegistry WHERE ConnectorType = '{type}'");
            await AsAppUserAsync($"INSERT INTO connectors.ConnectorOperations (ConnectorType, OperationKey, DisplayName, Category, Description, InputSchema, OutputSchema, SideEffect, Source) VALUES ('{type}', '{key}', 'x', 'x', 'x', '{{}}', '{{}}', 'Read', 'Builtin')");
            await AsAppUserAsync($"UPDATE connectors.ConnectorOperations SET SchemaVersion = 2 WHERE OperationKey = '{key}'");
            Assert.Equal(2, await ScalarAsync($"SELECT SchemaVersion FROM connectors.ConnectorOperations WHERE OperationKey = '{key}';"));

            Assert.Equal(229, (await FailsAsync($"EXECUTE AS USER = 'app_user'; DELETE FROM connectors.ConnectorOperations WHERE OperationKey = '{key}'; REVERT;")).Number);
            Assert.Equal(229, (await FailsAsync($"EXECUTE AS USER = 'app_user'; DELETE FROM connectors.ConnectorCapabilities WHERE Capability = 'TestCap'; REVERT;")).Number);
            Assert.Equal(229, (await FailsAsync($"EXECUTE AS USER = 'app_user'; DELETE FROM connectors.ConnectorRegistry WHERE ConnectorType = '{type}'; REVERT;")).Number);
            Assert.Equal(1, await ScalarAsync($"SELECT COUNT(*) FROM connectors.ConnectorOperations WHERE OperationKey = '{key}';"));
            await AsAppUserAsync("SELECT COUNT(*) FROM connectors.ConnectorOperations");
        }
        finally
        {
            await ExecAsync($"DELETE FROM connectors.ConnectorOperations WHERE OperationKey = '{key}'; DELETE FROM connectors.ConnectorCapabilities WHERE Capability = 'TestCap'; DELETE FROM connectors.ConnectorRegistry WHERE ConnectorType = '{type}';");
        }
    }

    /// <summary>A tool version may have no operation key (existing rows), or one that exists for its connector; an unknown or cross-connector key is refused.</summary>
    [Fact]
    public async Task ToolVersion_OperationKey_ForeignKey()
    {
        var (tenant, user) = (await CreateTenantAsync(), await CreateUserAsync());
        var withNull = await InsertDraftAsync(tenant, user, null);
        Assert.Equal(0, await ScalarAsync("SELECT COUNT(*) FROM agents.ToolVersions WHERE ToolVersionId = @V AND ConnectorOperationKey IS NOT NULL;", ("@V", withNull)));
        var withKey = await InsertDraftAsync(tenant, user, "request");
        Assert.Equal(1, await ScalarAsync("SELECT COUNT(*) FROM agents.ToolVersions WHERE ToolVersionId = @V AND ConnectorOperationKey = 'request';", ("@V", withKey)));

        var unknown = await Assert.ThrowsAsync<SqlException>(() => InsertDraftAsync(tenant, user, "no_such_operation"));
        Assert.Equal(547, unknown.Number);
        var crossConnector = await Assert.ThrowsAsync<SqlException>(() => InsertDraftAsync(tenant, user, "click"));
        Assert.Equal(547, crossConnector.Number);
    }

    /// <summary>A Draft's key can change; once Published it is frozen, and nothing about it can be updated.</summary>
    [Fact]
    public async Task ToolVersion_OperationKey_IsFrozenOncePublished()
    {
        var (tenant, user) = (await CreateTenantAsync(), await CreateUserAsync());
        var id = await InsertDraftAsync(tenant, user, null);
        await ExecAsync("UPDATE agents.ToolVersions SET ConnectorOperationKey = 'request' WHERE ToolVersionId = @V;", ("@V", id));
        await ExecAsync(
            "UPDATE tv SET Status = 'Published', PublishedBy = @U, PublishedAt = SYSUTCDATETIME(), CapturedToolName = t.Name, CapturedToolDescription = t.Description FROM agents.ToolVersions tv INNER JOIN agents.Tools t ON t.ToolId = tv.ToolId WHERE tv.ToolVersionId = @V;",
            ("@U", user), ("@V", id));

        var change = await FailsAsync("UPDATE agents.ToolVersions SET ConnectorOperationKey = NULL WHERE ToolVersionId = @V;", ("@V", id));
        Assert.Equal(50331, change.Number);
        Assert.Equal(1, await ScalarAsync("SELECT COUNT(*) FROM agents.ToolVersions WHERE ToolVersionId = @V AND ConnectorOperationKey = 'request';", ("@V", id)));
    }

    /// <summary>A Draft published in the same statement that changes the key is refused (content cannot change while publishing).</summary>
    [Fact]
    public async Task ToolVersion_OperationKey_CannotChangeWhilePublishing()
    {
        var (tenant, user) = (await CreateTenantAsync(), await CreateUserAsync());
        var id = await InsertDraftAsync(tenant, user, null);
        var error = await FailsAsync(
            "UPDATE tv SET Status = 'Published', PublishedBy = @U, PublishedAt = SYSUTCDATETIME(), CapturedToolName = t.Name, CapturedToolDescription = t.Description, ConnectorOperationKey = 'request' FROM agents.ToolVersions tv INNER JOIN agents.Tools t ON t.ToolId = tv.ToolId WHERE tv.ToolVersionId = @V;",
            ("@U", user), ("@V", id));
        Assert.Equal(50332, error.Number);
    }

    /// <summary>
    /// Running the migration script and the dev seed again (on a database that already holds every row) changes no row,
    /// schema text or count, and does not touch a runtime-registered (Builtin) HttpApi row. The class runs alone because
    /// the script ALTERs a trigger on agents.ToolVersions, which other tests use.
    /// </summary>
    [Fact]
    public async Task Migration_IsRerunnable()
    {
        await CreateTenantAsync(); // arranges the Builtin HttpApi row and its 'request' operation
        const string fingerprint = "SELECT (SELECT COUNT(*) FROM connectors.ConnectorOperations), (SELECT COUNT(*) FROM connectors.ConnectorRegistry), (SELECT COUNT(*) FROM connectors.ConnectorCapabilities), (SELECT CHECKSUM_AGG(CHECKSUM(ConnectorType, OperationKey, DisplayName, Category, Description, InputSchema, OutputSchema, SideEffect, CredentialScopeHint, Risk, Status, MinConnectorVersion, SortOrder, SchemaVersion, Source)) FROM connectors.ConnectorOperations), (SELECT CHECKSUM_AGG(CHECKSUM(ConnectorId, ConnectorType, DisplayName, Version, EngineType, Source, TenantId)) FROM connectors.ConnectorRegistry);";
        var before = await RowsAsync(fingerprint);
        await RunScriptAsync(Path.Combine("Schema", "0044_Connectors_OperationsCatalog.sql"));
        await RunScriptAsync(Path.Combine("DevSeed", "0002_DevConnectorRegistry.sql"));
        await RunScriptAsync(Path.Combine("DevSeed", "0002_DevConnectorRegistry.sql"));
        Assert.Equal(before, await RowsAsync(fingerprint));
    }

    /// <summary>
    /// Re-running the migration converges a drifted Migration-owned row back to the script and raises SchemaVersion by one
    /// because its schema changed; a second run changes nothing. SchemaVersion is reset afterwards so the seed assertions hold.
    /// </summary>
    [Fact]
    public async Task Migration_Rerun_ConvergesDriftAndBumpsSchemaVersion()
    {
        const string probe = "SELECT SchemaVersion, DisplayName, InputSchema FROM connectors.ConnectorOperations WHERE ConnectorType = 'Slack' AND OperationKey = 'post_message';";
        var original = (await RowsAsync(probe)).Single();
        try
        {
            await ExecAsync("UPDATE connectors.ConnectorOperations SET DisplayName = 'drifted', InputSchema = '{\"type\":\"object\"}' WHERE ConnectorType = 'Slack' AND OperationKey = 'post_message';");
            await RunScriptAsync(Path.Combine("Schema", "0044_Connectors_OperationsCatalog.sql"));
            var converged = (await RowsAsync(probe)).Single();
            Assert.StartsWith("2|", converged, StringComparison.Ordinal);
            Assert.Equal(original[2..], converged[2..]);
            await RunScriptAsync(Path.Combine("Schema", "0044_Connectors_OperationsCatalog.sql"));
            Assert.Equal(converged, (await RowsAsync(probe)).Single());
        }
        finally
        {
            await ExecAsync("UPDATE connectors.ConnectorOperations SET SchemaVersion = 1 WHERE ConnectorType = 'Slack' AND OperationKey = 'post_message';");
        }

        Assert.Equal(original, (await RowsAsync(probe)).Single());
    }

    /// <summary>Builds an INSERT of a catalog row with valid JSON and the given enum-like values.</summary>
    private static string InsertSql(string connector, string key, string side, string risk, string status) =>
        $"INSERT INTO connectors.ConnectorOperations (ConnectorType, OperationKey, DisplayName, Category, Description, InputSchema, OutputSchema, SideEffect, Risk, Status, Source) VALUES ('{connector}', '{key}', 'x', 'x', 'x', '{{}}', '{{}}', '{side}', '{risk}', '{status}', 'Definition');";

    /// <summary>Inserts a Draft tool and tool version for HttpApi with the given operation key.</summary>
    /// <param name="tenantId">Owning tenant.</param>
    /// <param name="user">Author.</param>
    /// <param name="operationKey">Operation key, or null.</param>
    /// <returns>The tool version id.</returns>
    private static async Task<Guid> InsertDraftAsync(Guid tenantId, Guid user, string? operationKey)
    {
        var toolId = Guid.NewGuid();
        var versionId = Guid.NewGuid();
        await ExecAsync("INSERT INTO agents.Tools (ToolId, TenantId, Name, Description) VALUES (@Id, @T, @N, 'd');", ("@Id", toolId), ("@T", tenantId), ("@N", UniqueToolName()));
        await ExecAsync(
            @"INSERT INTO agents.ToolVersions (ToolVersionId, ToolId, VersionNumber, Status, ConnectorType, ConnectorOperationKey, OperationConfigJson, InputSchemaJson, SideEffect, AuthoredBy)
              VALUES (@V, @Id, 1, 'Draft', @C, @K, '{}', '{}', 'ReadOnly', @U);",
            ("@V", versionId), ("@Id", toolId), ("@C", Connector), ("@K", operationKey), ("@U", user));
        return versionId;
    }

    /// <summary>Executes a migration script batch by batch against the test database.</summary>
    /// <param name="relative">Path under Scripts, for example Schema\0044_....sql.</param>
    private static async Task RunScriptAsync(string relative)
    {
        var dir = AppContext.BaseDirectory;
        string? path = null;
        while (dir is not null && path is null)
        {
            var candidate = Path.Combine(dir, "src", "AgentPlatform.DataModel.Migrations", "Scripts", relative);
            if (File.Exists(candidate))
            {
                path = candidate;
            }

            dir = Path.GetDirectoryName(dir);
        }

        Assert.NotNull(path);
        var batches = Regex.Split(await File.ReadAllTextAsync(path!), @"^\s*GO\s*$", RegexOptions.Multiline | RegexOptions.IgnoreCase);
        await using var connection = new SqlConnection(ConnectionString);
        await connection.OpenAsync();
        foreach (var batch in batches.Where(b => !string.IsNullOrWhiteSpace(b)))
        {
            await using var command = connection.CreateCommand();
            command.CommandText = batch;
            await command.ExecuteNonQueryAsync();
        }
    }
}
