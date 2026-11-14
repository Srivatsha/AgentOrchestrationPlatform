// File: ConnectorOperationsCatalogTests.cs
// Real-database tests for migration 0044_Connectors_OperationsCatalog.sql (build-connector-operations-catalog):
// the seeded operations catalog (counts, statuses, JSON validity, the type_into secure-reference rule, the
// "only HttpApi request is Available" honesty rule), the table's constraints, the read-only grant to app_role,
// agents.ToolVersions.ConnectorOperationKey (composite foreign key, NULL allowed, frozen once Published) and the
// migration being safe to run again.

using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using Xunit;
using static AgentPlatform.AgentCatalog.Tests.Integration.CatalogTestSupport;

namespace AgentPlatform.AgentCatalog.Tests.Integration;

/// <summary>Asserts the shape, seed and guards of the connector operations catalog; see the file header.</summary>
public sealed class ConnectorOperationsCatalogTests
{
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

    /// <summary>The seeded counts per connector and status are exactly the documented ones.</summary>
    [Fact]
    public async Task Seed_HasExpectedCountsAndStatusesPerConnector()
    {
        var rows = await RowsAsync("SELECT ConnectorType, Status, COUNT(*) FROM connectors.ConnectorOperations GROUP BY ConnectorType, Status ORDER BY 1, 2;");
        Assert.Equal(new[] { "BrowserAutomation|Planned|34", "HttpApi|Available|1", "Mainframe3270|Planned|4", "Slack|Planned|2" }, rows);
    }

    /// <summary>The browser set is grouped into the five documented categories with the documented sizes.</summary>
    [Fact]
    public async Task Seed_BrowserOperations_AreGroupedByCategory()
    {
        var rows = await RowsAsync("SELECT Category, COUNT(*) FROM connectors.ConnectorOperations WHERE ConnectorType = 'BrowserAutomation' GROUP BY Category ORDER BY 1;");
        Assert.Equal(new[] { "Browser session|11", "Element interaction|10", "High risk|3", "Reading and extraction|7", "Synchronization|3" }, rows);
    }

    /// <summary>Only HttpApi.request is Available; every other operation is Planned (no runtime exists for them).</summary>
    [Fact]
    public async Task OnlyHttpApiRequest_IsAvailable()
    {
        var rows = await RowsAsync("SELECT ConnectorType + '.' + OperationKey FROM connectors.ConnectorOperations WHERE Status = 'Available';");
        Assert.Equal(new[] { "HttpApi.request" }, rows);
    }

    /// <summary>Risk is High for exactly the three flagged browser operations, all in the High risk category and all Planned.</summary>
    [Fact]
    public async Task HighRisk_IsExactlyTheThreeBrowserOperations()
    {
        var rows = await RowsAsync("SELECT OperationKey + '|' + Category + '|' + Status FROM connectors.ConnectorOperations WHERE Risk = 'High' ORDER BY OperationKey;");
        Assert.Equal(new[] { "block_user_input|High risk|Planned", "inject_javascript|High risk|Planned", "set_browser_data|High risk|Planned" }, rows);
        Assert.Empty(await RowsAsync("SELECT 1 FROM connectors.ConnectorOperations WHERE Category = 'High risk' AND Risk <> 'High';"));
    }

    /// <summary>Both schema columns are valid JSON Schema objects on every row; every row has an output schema.</summary>
    [Fact]
    public async Task Seed_SchemasAreValidJsonObjects()
    {
        var rows = await RowsAsync("SELECT ConnectorType + '.' + OperationKey + '|' + InputSchema + '|' + OutputSchema FROM connectors.ConnectorOperations;");
        Assert.Equal(41, rows.Count);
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

    /// <summary>The platform features table is untouched by the migration (dev seed rows only).</summary>
    [Fact]
    public async Task ConnectorCapabilities_AreUntouched()
    {
        var rows = await RowsAsync("SELECT r.ConnectorType, c.Capability FROM connectors.ConnectorCapabilities c JOIN connectors.ConnectorRegistry r ON r.ConnectorId = c.ConnectorId WHERE r.ConnectorType IN ('HttpApi','BrowserAutomation','Mainframe3270','Slack') ORDER BY 1, 2;");
        Assert.Equal(new[] { "BrowserAutomation|FileUpload", "BrowserAutomation|ScreenRecording", "BrowserAutomation|Screenshot", "Mainframe3270|ScreenRecording", "Slack|FileUpload" }, rows);
    }

    /// <summary>A second row with the same connector and key is refused (unique constraint).</summary>
    [Fact]
    public async Task DuplicateKey_IsRefused()
    {
        var error = await FailsAsync(InsertSql("HttpApi", "request", "Read", "Normal", "Planned"));
        Assert.Equal(2627, error.Number);
    }

    /// <summary>Bad SideEffect, Risk, Status, key format, non-JSON schemas and an unknown connector are each refused, and refused rows leave nothing behind.</summary>
    [Theory]
    [InlineData("HttpApi", "bad_side", "Delete", "Normal", "Planned", 547)]
    [InlineData("HttpApi", "bad_risk", "Read", "Critical", "Planned", 547)]
    [InlineData("HttpApi", "bad_status", "Read", "Normal", "Live", 547)]
    [InlineData("HttpApi", "Bad-Key", "Read", "Normal", "Planned", 547)]
    [InlineData("HttpApi", "", "Read", "Normal", "Planned", 547)]
    [InlineData("NoSuchConnector", "x", "Read", "Normal", "Planned", 547)]
    public async Task InvalidValues_AreRefused(string connector, string key, string side, string risk, string status, int expectedError)
    {
        var error = await FailsAsync(InsertSql(connector, key, side, risk, status));
        Assert.Equal(expectedError, error.Number);
        Assert.Equal(41, await ScalarAsync("SELECT COUNT(*) FROM connectors.ConnectorOperations;"));
    }

    /// <summary>A schema column that is not JSON is refused.</summary>
    [Fact]
    public async Task NonJsonSchema_IsRefused()
    {
        var error = await FailsAsync(
            "INSERT INTO connectors.ConnectorOperations (ConnectorType, OperationKey, DisplayName, Category, Description, InputSchema, OutputSchema, SideEffect) VALUES ('HttpApi', 'not_json', 'x', 'x', 'x', 'not json', '{}', 'Read');");
        Assert.Equal(547, error.Number);
        error = await FailsAsync(
            "INSERT INTO connectors.ConnectorOperations (ConnectorType, OperationKey, DisplayName, Category, Description, InputSchema, OutputSchema, SideEffect) VALUES ('HttpApi', 'not_json', 'x', 'x', 'x', '{}', '[', 'Read');");
        Assert.Equal(547, error.Number);
    }

    /// <summary>app_role is DENIED insert, update and delete on the catalog (and keeps SELECT through the schema grant).</summary>
    [Fact]
    public async Task AppRole_IsDeniedWrites_OnTheCatalog()
    {
        var rows = await RowsAsync(
            @"SELECT p.permission_name + '|' + p.state_desc FROM sys.database_permissions p
              WHERE p.class = 1 AND p.grantee_principal_id = DATABASE_PRINCIPAL_ID('app_role')
                AND p.major_id = OBJECT_ID('connectors.ConnectorOperations') ORDER BY 1;");
        Assert.Equal(new[] { "DELETE|DENY", "INSERT|DENY", "UPDATE|DENY" }, rows);
    }

    /// <summary>The "request" operation's schema matches the mapper's tool input (any argument object) and documents the pinned config.</summary>
    [Fact]
    public async Task HttpApiRequest_DescribesWhatTheMapperAccepts()
    {
        var rows = await RowsAsync("SELECT InputSchema FROM connectors.ConnectorOperations WHERE ConnectorType = 'HttpApi' AND OperationKey = 'request';");
        using var doc = JsonDocument.Parse(Assert.Single(rows));
        Assert.True(doc.RootElement.GetProperty("additionalProperties").GetBoolean());
        var methods = doc.RootElement.GetProperty("x-operationConfigSchema").GetProperty("properties").GetProperty("method").GetProperty("enum")
            .EnumerateArray().Select(e => e.GetString()).OrderBy(x => x, StringComparer.Ordinal).ToArray();
        Assert.Equal(new[] { "DELETE", "GET", "HEAD", "PATCH", "POST", "PUT" }, methods);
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

    /// <summary>Running the migration script again changes no row, schema text or count, and the dev seed script is also safe to run again.</summary>
    [Fact]
    public async Task Migration_IsRerunnable()
    {
        const string fingerprint = "SELECT (SELECT COUNT(*) FROM connectors.ConnectorOperations), (SELECT COUNT(*) FROM connectors.ConnectorRegistry), (SELECT COUNT(*) FROM connectors.ConnectorCapabilities), (SELECT CHECKSUM_AGG(CHECKSUM(ConnectorType, OperationKey, DisplayName, Category, Description, InputSchema, OutputSchema, SideEffect, CredentialScopeHint, Risk, Status, MinConnectorVersion, SortOrder)) FROM connectors.ConnectorOperations);";
        var before = await RowsAsync(fingerprint);
        await RunScriptAsync(Path.Combine("Schema", "0044_Connectors_OperationsCatalog.sql"));
        await RunScriptAsync(Path.Combine("DevSeed", "0002_DevConnectorRegistry.sql"));
        Assert.Equal(before, await RowsAsync(fingerprint));
    }

    /// <summary>Builds an INSERT of a catalog row with valid JSON and the given enum-like values.</summary>
    private static string InsertSql(string connector, string key, string side, string risk, string status) =>
        $"INSERT INTO connectors.ConnectorOperations (ConnectorType, OperationKey, DisplayName, Category, Description, InputSchema, OutputSchema, SideEffect, Risk, Status) VALUES ('{connector}', '{key}', 'x', 'x', 'x', '{{}}', '{{}}', '{side}', '{risk}', '{status}');";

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
