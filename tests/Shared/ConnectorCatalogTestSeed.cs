// File: ConnectorCatalogTestSeed.cs
// Shared test helper (linked into each test project that needs it, like TestDatabase.cs). Since migration 0044 was
// reworked, the HttpApi connector and its 'request' operation are no longer seeded by any migration: the Agent Runner
// registers them itself at start (Source = 'Builtin'). A test database made with `--seed` therefore holds only the
// dev-seed HttpApi registry row and NO 'request' operation until a Runner has started. Tests that pin a tool to the
// 'request' operation call EnsureHttpApiRequestOperationAsync in their arrange step, which inserts the row with plain
// SQL exactly as the registrar would (Source 'Builtin', SchemaVersion 1) when it is absent, and never touches it
// when present. The schemas below mirror the HttpApi manifest the Runner embeds.

using Microsoft.Data.SqlClient;

/// <summary>Arranges the runtime-registered HttpApi connector and its 'request' operation in a test database.</summary>
internal static class ConnectorCatalogTestSeed
{
    /// <summary>
    /// Flips the 24 BrowserAutomation operations that have a runtime to Available, as a Runner with the Browser engine registers them at start (the other ten stay Planned).
    /// Steps: (1) one UPDATE of Status for exactly those keys; (2) idempotent; a duplicate scope row from a parallel test is fine, and a deadlock (1205) is RETRIED (up to six times), never swallowed, so the state is always arranged when this returns.
    /// </summary>
    /// <param name="connectionString">Connection string of the (test) database.</param>
    public static async Task EnsureBrowserOperationsAvailableAsync(string connectionString)
    {
        const string sql = @"UPDATE connectors.ConnectorOperations SET Status = N'Available'
            WHERE ConnectorType = N'BrowserAutomation' AND Status <> N'Available' AND OperationKey IN (
              N'open_browser', N'navigate_to_url', N'go_back', N'go_forward', N'refresh_page', N'close_tab', N'get_page_url', N'handle_dialog', N'upload_file', N'wait_for_page_load',
              N'click', N'type_into', N'set_text', N'hover', N'set_checked', N'select_item', N'send_hotkey', N'scroll',
              N'get_text', N'get_attribute', N'extract_table', N'element_exists', N'wait_for_element', N'take_screenshot');
            IF NOT EXISTS (SELECT 1 FROM registry.AllowedCredentialScopes WHERE TargetType = N'Browser' AND ScopeName = N'portal-login')
                INSERT INTO registry.AllowedCredentialScopes (TargetType, ScopeName) VALUES (N'Browser', N'portal-login');";
        for (var attempt = 1; ; attempt++)
        {
            await using var connection = new SqlConnection(connectionString);
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            try
            {
                await command.ExecuteNonQueryAsync();
                return;
            }
            catch (SqlException ex) when (ex.Number is 2627 or 2601)
            {
                return; // a parallel test inserted the same scope row; the wanted state exists
            }
            catch (SqlException ex) when (ex.Number == 1205 && attempt < 6)
            {
                await Task.Delay(150 * attempt); // chosen as a deadlock victim: the statement is idempotent, so retry it instead of leaving the state unarranged
            }
        }
    }

    private const string RequestInputSchema =
        "{\"$schema\":\"https://json-schema.org/draft/2020-12/schema\",\"type\":\"object\",\"additionalProperties\":true,\"description\":\"Tool input: any argument object, mapped to the query string or the request body according to the pinned configuration.\",\"x-operationConfigSchema\":{\"type\":\"object\",\"required\":[\"method\",\"url\"],\"additionalProperties\":false,\"properties\":{\"method\":{\"type\":\"string\",\"enum\":[\"GET\",\"HEAD\",\"DELETE\",\"POST\",\"PUT\",\"PATCH\"]},\"url\":{\"type\":\"string\",\"format\":\"uri\",\"description\":\"Absolute http or https URL.\"},\"argumentMapping\":{\"type\":\"string\",\"enum\":[\"query\",\"body\"],\"description\":\"Defaults to query for GET, HEAD and DELETE and body otherwise.\"}}}}";

    private const string RequestOutputSchema =
        "{\"$schema\":\"https://json-schema.org/draft/2020-12/schema\",\"type\":\"object\",\"additionalProperties\":false,\"properties\":{\"statusCode\":{\"type\":\"integer\",\"description\":\"HTTP status code of the response.\"},\"body\":{\"type\":\"string\",\"description\":\"Response body, summarised and truncated to the connector output limit.\"}},\"required\":[\"statusCode\",\"body\"]}";

    /// <summary>
    /// Inserts the HttpApi registry row and its 'request' operation when absent; does nothing when present.
    /// Steps: (1) insert the HttpApi registry row if the type is missing; (2) insert the 'request' operation if the
    /// (connector, key) pair is missing, with Status Available, Source Builtin and SchemaVersion 1; (3) a duplicate-key
    /// error from a parallel test doing the same is ignored, because the wanted state then exists.
    /// </summary>
    /// <param name="connectionString">Connection string of the (test) database.</param>
    public static async Task EnsureHttpApiRequestOperationAsync(string connectionString)
    {
        const string sql = @"
IF NOT EXISTS (SELECT 1 FROM connectors.ConnectorRegistry WHERE ConnectorType = N'HttpApi')
    INSERT INTO connectors.ConnectorRegistry (ConnectorId, ConnectorType, DisplayName, Version, EngineType, Source)
    VALUES ('33333333-3333-3333-3333-333333333331', N'HttpApi', N'Generic HTTP/REST API', N'1.0.0', N'HttpApi', N'Builtin');
IF NOT EXISTS (SELECT 1 FROM connectors.ConnectorOperations WHERE ConnectorType = N'HttpApi' AND OperationKey = N'request')
    INSERT INTO connectors.ConnectorOperations (ConnectorType, OperationKey, DisplayName, Category, Description, InputSchema, OutputSchema, SideEffect, CredentialScopeHint, Risk, Status, MinConnectorVersion, SortOrder, SchemaVersion, Source)
    VALUES (N'HttpApi', N'request', N'HTTP request', N'Requests', N'Sends one HTTP request (test arrange row mirroring the HttpApi manifest).', @In, @Out, N'Write', NULL, N'Normal', N'Available', N'1.0.0', 10, 1, N'Builtin');
-- build-connector-framework: the Builtin 'definition' operation (Read) the embedded manifest now also declares.
IF NOT EXISTS (SELECT 1 FROM connectors.ConnectorOperations WHERE ConnectorType = N'HttpApi' AND OperationKey = N'definition')
    INSERT INTO connectors.ConnectorOperations (ConnectorType, OperationKey, DisplayName, Category, Description, InputSchema, OutputSchema, SideEffect, CredentialScopeHint, Risk, Status, MinConnectorVersion, SortOrder, SchemaVersion, Source, IsInternal)
    VALUES (N'HttpApi', N'definition', N'Definition operation', N'Definitions', N'Runs one read-only operation of a published connector definition (test arrange row mirroring the HttpApi manifest).', @In2, @Out2, N'Read', NULL, N'Normal', N'Available', N'1.0.0', 20, 1, N'Builtin', 1);
-- migration 0047: the 'definition' row is an internal engine entry (the registrar writes it on every Runner start).
UPDATE connectors.ConnectorOperations SET IsInternal = 1 WHERE ConnectorType = N'HttpApi' AND OperationKey = N'definition' AND IsInternal = 0;";
        // A deadlock (1205) or command timeout (-2) is RETRIED (up to four attempts; the batch is idempotent and a victim is rolled back whole):
        // under concurrent suites this arrange step was a deadlock victim, which failed unrelated tests.
        for (var attempt = 1; ; attempt++)
        {
            await using var connection = new SqlConnection(connectionString);
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            command.CommandTimeout = 120;
            command.Parameters.AddWithValue("@In", RequestInputSchema);
            command.Parameters.AddWithValue("@Out", RequestOutputSchema);
            command.Parameters.AddWithValue("@In2", "{\"$schema\":\"https://json-schema.org/draft/2020-12/schema\",\"type\":\"object\",\"additionalProperties\":false}");
            command.Parameters.AddWithValue("@Out2", "{\"$schema\":\"https://json-schema.org/draft/2020-12/schema\",\"type\":\"object\",\"additionalProperties\":true}");
            try
            {
                await command.ExecuteNonQueryAsync();
                return;
            }
            catch (SqlException ex) when (ex.Number is 2627 or 2601)
            {
                return; // A parallel test inserted the same row between the existence check and the insert; the wanted state exists.
            }
            catch (SqlException ex) when (attempt < 4 && (ex.Number == 1205 || ex.Number == -2))
            {
                await Task.Delay(250 * attempt);
            }
        }
    }
}
