// File: ConnectorRegistrationRealDatabaseTests.cs
// Startup registration of a connector definition, on REAL implementations over SQL Server: the real validating parser reading
// the real embedded HttpApi manifest text, the real ConnectorRegistrationService, the real EfConnectorCatalogStore and the real
// connectors.* tables of the test database. To leave the shared HttpApi rows alone, each test registers the shipped manifest under
// a throwaway connector type (only the "connectorType" text differs) and removes it afterwards; one test registers the real
// HttpApi definition itself. What is proved:
//   * the first registration inserts the connector row (Source Builtin, TenantId NULL, EngineType from the definition), its
//     platform features and its operations (SchemaVersion 1, Status from the manifest);
//   * a second registration is a no-op (Unchanged) and keeps the ConnectorId and SchemaVersion;
//   * SchemaVersion rises by exactly 1, only when an input or output schema differs in value (whitespace and property order do not count);
//   * a description-only drift is corrected without a bump;
//   * a type with no runtime is refused and nothing is written;
//   * rows owned by a migration (the connector, or one operation) are left alone;
//   * two registrations racing on a fresh type both succeed and leave one row.

using System.Text.Json;
using System.Text.Json.Nodes;
using AgentPlatform.AgentToolkit.Application.Dtos;
using AgentPlatform.AgentToolkit.Application.Interfaces;
using AgentPlatform.AgentToolkit.Application.Services;
using AgentPlatform.AgentToolkit.Domain.Entities;
using AgentPlatform.AgentToolkit.Infrastructure.Manifests;
using AgentPlatform.AgentToolkit.Infrastructure.Persistence;
using AgentPlatform.AgentToolkit.Infrastructure.Registry;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace AgentPlatform.AgentToolkit.Tests.Persistence;

/// <summary>Registration of connector definitions through the real service, store, parser and database; see the file header.</summary>
public sealed class ConnectorRegistrationRealDatabaseTests
{
    private static readonly string ConnectionString = TestDatabase.ConnectionString();

    /// <summary>A snapshot of one operation row.</summary>
    private sealed record OperationRow(string Status, int SchemaVersion, string Source, string Description, string InputSchema);

    /// <summary>Builds a context over the test database; each call is a new unit of work, as each Runner start gets its own scope.</summary>
    private static AgentToolkitDbContext NewContext() =>
        new(new DbContextOptionsBuilder<AgentToolkitDbContext>().UseSqlServer(ConnectionString).Options);

    /// <summary>Gets the shipped HttpApi manifest as a definition under another connector type, using the real parser.</summary>
    /// <param name="type">The throwaway connector type.</param>
    /// <param name="mutate">An optional change to the manifest text, applied before parsing.</param>
    private static ConnectorDefinition DefinitionFor(string type, Func<string, string>? mutate = null)
    {
        // These tests are about one operation's registration behaviour: use the request operation only (the 'definition' operation has its own tests).
        var node = System.Text.Json.Nodes.JsonNode.Parse(Manifests.ConnectorManifestParserTests.HttpApiManifestText())!.AsObject();
        var operations = node["operations"]!.AsArray();
        foreach (var extra in operations.Where(o => o!["key"]!.GetValue<string>() != "request").ToList())
        {
            operations.Remove(extra);
        }

        var text = node.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }).Replace("\"connectorType\": \"HttpApi\"", $"\"connectorType\": \"{type}\"", StringComparison.Ordinal);
        return ConnectorManifestParser.Parse(mutate is null ? text : mutate(text), $"{type}.connector.json");
    }

    /// <summary>Registers a definition through the real service with a fresh context, the way one Runner start would.</summary>
    private static async Task<ConnectorRegistrationResult> RegisterAsync(ConnectorDefinition definition, params string[] runtimeTypes)
    {
        await using var context = NewContext();
        var registry = new InMemoryConnectorRegistry(runtimeTypes.ToDictionary(t => t, _ => (Func<IToolConnector>)(() => throw new NotSupportedException()), StringComparer.Ordinal));
        var service = new ConnectorRegistrationService(new EfConnectorCatalogStore(context, NullLogger<EfConnectorCatalogStore>.Instance), registry, NullLogger<ConnectorRegistrationService>.Instance);
        return await service.RegisterAsync(definition, CancellationToken.None);
    }

    /// <summary>Runs one SQL statement as the test login (which, unlike app_role, may delete).</summary>
    private static async Task ExecAsync(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new SqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = new SqlCommand(sql, connection);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        await command.ExecuteNonQueryAsync();
    }

    /// <summary>Reads one scalar as text (null when no row).</summary>
    private static async Task<string?> ScalarAsync(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new SqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = new SqlCommand(sql, connection);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return (await command.ExecuteScalarAsync())?.ToString();
    }

    /// <summary>Reads one operation row.</summary>
    private static async Task<OperationRow> OperationAsync(string type, string key = "request")
    {
        await using var connection = new SqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = new SqlCommand(
            "SELECT Status, SchemaVersion, Source, Description, InputSchema FROM connectors.ConnectorOperations WHERE ConnectorType = @T AND OperationKey = @K;", connection);
        command.Parameters.AddWithValue("@T", type);
        command.Parameters.AddWithValue("@K", key);
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync(), $"No operation row {type}/{key}.");
        return new OperationRow(reader.GetString(0), reader.GetInt32(1), reader.GetString(2), reader.GetString(3), reader.GetString(4));
    }

    /// <summary>Removes everything a throwaway connector type left behind.</summary>
    private static Task CleanupAsync(string type) => ExecAsync(
        @"DELETE FROM connectors.ConnectorOperations WHERE ConnectorType = @T;
          DELETE FROM connectors.ConnectorCapabilities WHERE ConnectorId IN (SELECT ConnectorId FROM connectors.ConnectorRegistry WHERE ConnectorType = @T);
          DELETE FROM connectors.ConnectorRegistry WHERE ConnectorType = @T;",
        ("@T", type));

    private static string NewType() => "Reg" + Guid.NewGuid().ToString("N")[..12];

    /// <summary>The first registration inserts the connector row, its features and its operations from the manifest.</summary>
    [Fact]
    public async Task FirstRegistration_InsertsRowFeaturesAndOperations()
    {
        var type = NewType();
        try
        {
            var definition = DefinitionFor(type, t => t.Replace("\"platformFeatures\": []", "\"platformFeatures\": [ \"Screenshot\" ]"));

            var result = await RegisterAsync(definition, type);

            Assert.Equal(ConnectorRegistrationOutcome.Inserted, result.Outcome);
            Assert.Equal(1, result.OperationsInserted);
            Assert.Equal("Builtin|HttpApi|1.0.0|Generic HTTP/REST API|1", await ScalarAsync(
                "SELECT Source + '|' + EngineType + '|' + Version + '|' + DisplayName + '|' + CAST(CASE WHEN TenantId IS NULL THEN 1 ELSE 0 END AS NVARCHAR(5)) FROM connectors.ConnectorRegistry WHERE ConnectorType = @T;", ("@T", type)));
            Assert.Equal("Screenshot", await ScalarAsync(
                "SELECT Capability FROM connectors.ConnectorCapabilities c INNER JOIN connectors.ConnectorRegistry r ON r.ConnectorId = c.ConnectorId WHERE r.ConnectorType = @T;", ("@T", type)));
            var operation = await OperationAsync(type);
            Assert.Equal(("Available", 1, "Builtin"), (operation.Status, operation.SchemaVersion, operation.Source));
            using var input = JsonDocument.Parse(operation.InputSchema);
            Assert.True(input.RootElement.TryGetProperty("x-operationConfigSchema", out _));
        }
        finally
        {
            await CleanupAsync(type);
        }
    }

    /// <summary>A second registration of the same definition writes nothing: Unchanged, same ConnectorId, same SchemaVersion; a changed platform feature set is converged.</summary>
    [Fact]
    public async Task SecondRegistration_IsANoOp_AndFeaturesAreReplacedNotAccumulated()
    {
        var type = NewType();
        try
        {
            var definition = DefinitionFor(type);
            await RegisterAsync(definition, type);
            var connectorId = await ScalarAsync("SELECT CAST(ConnectorId AS NVARCHAR(50)) FROM connectors.ConnectorRegistry WHERE ConnectorType = @T;", ("@T", type));

            var second = await RegisterAsync(definition, type);

            Assert.Equal(ConnectorRegistrationOutcome.Unchanged, second.Outcome);
            Assert.Equal((0, 0, 0), (second.OperationsInserted, second.OperationsUpdated, second.SchemaVersionBumps));
            Assert.Equal(connectorId, await ScalarAsync("SELECT CAST(ConnectorId AS NVARCHAR(50)) FROM connectors.ConnectorRegistry WHERE ConnectorType = @T;", ("@T", type)));
            Assert.Equal(1, (await OperationAsync(type)).SchemaVersion);
            Assert.Equal("1", await ScalarAsync("SELECT CAST(COUNT(*) AS NVARCHAR(10)) FROM connectors.ConnectorOperations WHERE ConnectorType = @T;", ("@T", type)));

            var withFeature = DefinitionFor(type, t => t.Replace("\"platformFeatures\": []", "\"platformFeatures\": [ \"FileUpload\" ]"));
            var third = await RegisterAsync(withFeature, type);
            Assert.Equal(ConnectorRegistrationOutcome.Updated, third.Outcome);
            Assert.Equal("FileUpload", await ScalarAsync(
                "SELECT STRING_AGG(Capability, ',') FROM connectors.ConnectorCapabilities c INNER JOIN connectors.ConnectorRegistry r ON r.ConnectorId = c.ConnectorId WHERE r.ConnectorType = @T;", ("@T", type)));
            Assert.Equal(connectorId, await ScalarAsync("SELECT CAST(ConnectorId AS NVARCHAR(50)) FROM connectors.ConnectorRegistry WHERE ConnectorType = @T;", ("@T", type)));
        }
        finally
        {
            await CleanupAsync(type);
        }
    }

    /// <summary>A drifted input schema is restored and SchemaVersion rises by exactly 1; registering again does not bump it again.</summary>
    [Fact]
    public async Task DriftedSchema_BumpsSchemaVersionByOne_ExactlyOnce()
    {
        var type = NewType();
        try
        {
            var definition = DefinitionFor(type);
            await RegisterAsync(definition, type);
            await ExecAsync("UPDATE connectors.ConnectorOperations SET InputSchema = N'{\"type\":\"object\"}' WHERE ConnectorType = @T;", ("@T", type));

            var drifted = await RegisterAsync(definition, type);

            Assert.Equal(ConnectorRegistrationOutcome.Updated, drifted.Outcome);
            Assert.Equal(1, drifted.SchemaVersionBumps);
            var operation = await OperationAsync(type);
            Assert.Equal(2, operation.SchemaVersion);
            Assert.Contains("x-operationConfigSchema", operation.InputSchema);

            var again = await RegisterAsync(definition, type);
            Assert.Equal(ConnectorRegistrationOutcome.Unchanged, again.Outcome);
            Assert.Equal(2, (await OperationAsync(type)).SchemaVersion);

            await ExecAsync("UPDATE connectors.ConnectorOperations SET OutputSchema = N'{\"type\":\"object\"}' WHERE ConnectorType = @T;", ("@T", type));
            await RegisterAsync(definition, type);
            Assert.Equal(3, (await OperationAsync(type)).SchemaVersion);
        }
        finally
        {
            await CleanupAsync(type);
        }
    }

    /// <summary>The same schema with different whitespace and property order is not a change: no bump, no update.</summary>
    [Fact]
    public async Task SameSchemaWithOtherWhitespaceAndOrder_IsNotAChange()
    {
        var type = NewType();
        try
        {
            var definition = DefinitionFor(type);
            await RegisterAsync(definition, type);
            var original = (JsonObject)JsonNode.Parse((await OperationAsync(type)).InputSchema)!;
            var reordered = new JsonObject();
            foreach (var property in original.Reverse())
            {
                reordered.Add(property.Key, JsonNode.Parse(property.Value!.ToJsonString()));
            }

            await ExecAsync("UPDATE connectors.ConnectorOperations SET InputSchema = @S WHERE ConnectorType = @T;",
                ("@S", reordered.ToJsonString(new JsonSerializerOptions { WriteIndented = true })), ("@T", type));

            var result = await RegisterAsync(definition, type);

            Assert.Equal(ConnectorRegistrationOutcome.Unchanged, result.Outcome);
            Assert.Equal(1, (await OperationAsync(type)).SchemaVersion);
        }
        finally
        {
            await CleanupAsync(type);
        }
    }

    /// <summary>A drift in a descriptive field is corrected (an update) without a SchemaVersion bump.</summary>
    [Fact]
    public async Task DescriptionDrift_IsCorrected_WithoutABump()
    {
        var type = NewType();
        try
        {
            var definition = DefinitionFor(type);
            await RegisterAsync(definition, type);
            await ExecAsync("UPDATE connectors.ConnectorOperations SET Description = N'old text' WHERE ConnectorType = @T;", ("@T", type));

            var result = await RegisterAsync(definition, type);

            Assert.Equal(ConnectorRegistrationOutcome.Updated, result.Outcome);
            Assert.Equal((1, 0), (result.OperationsUpdated, result.SchemaVersionBumps));
            var operation = await OperationAsync(type);
            Assert.Equal(1, operation.SchemaVersion);
            Assert.StartsWith("Sends one HTTP request", operation.Description);
        }
        finally
        {
            await CleanupAsync(type);
        }
    }

    /// <summary>A connector type the process cannot construct is refused, and nothing is written for it.</summary>
    [Fact]
    public async Task TypeWithNoRuntime_IsRefused_AndNothingIsWritten()
    {
        var type = NewType();
        try
        {
            var definition = DefinitionFor(type);

            await Assert.ThrowsAsync<InvalidOperationException>(() => RegisterAsync(definition, "SomeOtherConnector"));

            Assert.Null(await ScalarAsync("SELECT ConnectorType FROM connectors.ConnectorRegistry WHERE ConnectorType = @T;", ("@T", type)));
            Assert.Null(await ScalarAsync("SELECT ConnectorType FROM connectors.ConnectorOperations WHERE ConnectorType = @T;", ("@T", type)));
        }
        finally
        {
            await CleanupAsync(type);
        }
    }

    /// <summary>A connector row owned by a migration is left exactly as it is, with its operations, even when the runtime has a definition for the type.</summary>
    [Fact]
    public async Task MigrationOwnedConnector_IsLeftAlone()
    {
        var type = NewType();
        try
        {
            await ExecAsync(
                @"INSERT INTO connectors.ConnectorRegistry (ConnectorId, ConnectorType, DisplayName, Version, EngineType, Source) VALUES (NEWID(), @T, N'Owned by a migration', N'0.5.0', N'Other', N'Migration');
                  INSERT INTO connectors.ConnectorOperations (ConnectorType, OperationKey, DisplayName, Category, Description, InputSchema, OutputSchema, SideEffect, Status, Source)
                  VALUES (@T, N'request', N'Mine', N'Mine', N'Planned by a migration.', N'{""type"":""object""}', N'{""type"":""object""}', N'Read', N'Planned', N'Migration');",
                ("@T", type));

            var result = await RegisterAsync(DefinitionFor(type), type);

            Assert.Equal(ConnectorRegistrationOutcome.SkippedNotBuiltin, result.Outcome);
            Assert.Equal("Owned by a migration|0.5.0|Other|Migration", await ScalarAsync(
                "SELECT DisplayName + '|' + Version + '|' + EngineType + '|' + Source FROM connectors.ConnectorRegistry WHERE ConnectorType = @T;", ("@T", type)));
            var operation = await OperationAsync(type);
            Assert.Equal(("Planned", 1, "Migration", "Planned by a migration."), (operation.Status, operation.SchemaVersion, operation.Source, operation.Description));
        }
        finally
        {
            await CleanupAsync(type);
        }
    }

    /// <summary>A single operation row owned by a migration under a Builtin connector is left alone; the rest of the connector converges.</summary>
    [Fact]
    public async Task MigrationOwnedOperation_UnderABuiltinConnector_IsLeftAlone()
    {
        var type = NewType();
        try
        {
            var definition = DefinitionFor(type);
            await RegisterAsync(definition, type);
            await ExecAsync("UPDATE connectors.ConnectorOperations SET Source = N'Migration', Description = N'curated', InputSchema = N'{\"type\":\"object\"}' WHERE ConnectorType = @T;", ("@T", type));

            var result = await RegisterAsync(definition, type);

            Assert.Equal(ConnectorRegistrationOutcome.Unchanged, result.Outcome);
            var operation = await OperationAsync(type);
            Assert.Equal(("Migration", "curated", 1), (operation.Source, operation.Description, operation.SchemaVersion));
        }
        finally
        {
            await CleanupAsync(type);
        }
    }

    /// <summary>N3 (C51): an operation the definition no longer declares is not deleted but demoted to Planned, and counted.</summary>
    [Fact]
    public async Task UndeclaredBuiltinOperationDemoted()
    {
        var type = NewType();
        try
        {
            await RegisterAsync(DefinitionFor(type), type);
            await ExecAsync(
                @"INSERT INTO connectors.ConnectorOperations (ConnectorType, OperationKey, DisplayName, Category, Description, InputSchema, OutputSchema, SideEffect, Status, Source)
                  VALUES (@T, N'old_op', N'Old', N'Old', N'Declared by an older release.', N'{""type"":""object""}', N'{""type"":""object""}', N'Read', N'Available', N'Builtin');",
                ("@T", type));

            var result = await RegisterAsync(DefinitionFor(type), type);

            Assert.Equal(1, result.OperationsNotDeclared);
            Assert.Equal(("Planned", 1), ((await OperationAsync(type, "old_op")).Status, (await OperationAsync(type, "old_op")).SchemaVersion));
        }
        finally
        {
            await CleanupAsync(type);
        }
    }

    /// <summary>Migration 0047: the registrar writes IsInternal from the manifest on insert and converges it on a later start (a row flagged wrongly is corrected).</summary>
    [Fact]
    public async Task Registration_WritesIsInternal_OnInsertAndOnConvergence()
    {
        var type = NewType();
        try
        {
            var internalDefinition = DefinitionFor(type, text => text.Replace("\"sortOrder\": 10,", "\"sortOrder\": 10, \"internal\": true,", StringComparison.Ordinal));
            await RegisterAsync(internalDefinition, type);
            Assert.Equal("1", await ScalarAsync("SELECT CAST(IsInternal AS NVARCHAR(5)) FROM connectors.ConnectorOperations WHERE ConnectorType = @T AND OperationKey = N'request';", ("@T", type)));

            await RegisterAsync(DefinitionFor(type), type);
            Assert.Equal("0", await ScalarAsync("SELECT CAST(IsInternal AS NVARCHAR(5)) FROM connectors.ConnectorOperations WHERE ConnectorType = @T AND OperationKey = N'request';", ("@T", type)));
        }
        finally
        {
            await CleanupAsync(type);
        }
    }

    /// <summary>Migration 0047: the real HttpApi manifest registers 'definition' as internal and 'request' as not.</summary>
    [Fact]
    public async Task RealHttpApiDefinition_RegistersTheDefinitionOperationAsInternal()
    {
        var definition = Assert.Single(new EmbeddedConnectorDefinitionSource().GetDefinitions(), d => d.ConnectorType == "HttpApi");

        await RegisterAsync(definition, "HttpApi");

        Assert.Equal("1", await ScalarAsync("SELECT CAST(IsInternal AS NVARCHAR(5)) FROM connectors.ConnectorOperations WHERE ConnectorType = N'HttpApi' AND OperationKey = N'definition';"));
        Assert.Equal("0", await ScalarAsync("SELECT CAST(IsInternal AS NVARCHAR(5)) FROM connectors.ConnectorOperations WHERE ConnectorType = N'HttpApi' AND OperationKey = N'request';"));
    }

    /// <summary>Two registrations of a new type racing each other both succeed and leave exactly one connector row and one operation.</summary>
    [Fact]
    public async Task TwoRacingFirstRegistrations_BothSucceed_AndLeaveOneRow()
    {
        var type = NewType();
        try
        {
            var definition = DefinitionFor(type);

            var results = await Task.WhenAll(RegisterAsync(definition, type), RegisterAsync(definition, type));

            Assert.All(results, r => Assert.NotEqual(ConnectorRegistrationOutcome.SkippedNotBuiltin, r.Outcome));
            Assert.Contains(results, r => r.Outcome == ConnectorRegistrationOutcome.Inserted);
            Assert.Equal("1", await ScalarAsync("SELECT CAST(COUNT(*) AS NVARCHAR(10)) FROM connectors.ConnectorRegistry WHERE ConnectorType = @T;", ("@T", type)));
            Assert.Equal("1", await ScalarAsync("SELECT CAST(COUNT(*) AS NVARCHAR(10)) FROM connectors.ConnectorOperations WHERE ConnectorType = @T;", ("@T", type)));
            Assert.Equal(1, (await OperationAsync(type)).SchemaVersion);
        }
        finally
        {
            await CleanupAsync(type);
        }
    }

    /// <summary>The real HttpApi definition registers into the catalog (converging the dev-seed row) and a second registration is a no-op that keeps the ConnectorId and SchemaVersion.</summary>
    [Fact]
    public async Task RealHttpApiDefinition_Registers_ThenIsANoOp()
    {
        var definition = Assert.Single(new EmbeddedConnectorDefinitionSource().GetDefinitions(), d => d.ConnectorType == "HttpApi");
        var idBefore = await ScalarAsync("SELECT CAST(ConnectorId AS NVARCHAR(50)) FROM connectors.ConnectorRegistry WHERE ConnectorType = N'HttpApi';");

        var first = await RegisterAsync(definition, "HttpApi");
        var versionAfterFirst = (await OperationAsync("HttpApi")).SchemaVersion;
        var second = await RegisterAsync(definition, "HttpApi");

        Assert.NotEqual(ConnectorRegistrationOutcome.SkippedNotBuiltin, first.Outcome);
        Assert.Equal(ConnectorRegistrationOutcome.Unchanged, second.Outcome);
        var operation = await OperationAsync("HttpApi");
        Assert.Equal(("Available", "Builtin", versionAfterFirst), (operation.Status, operation.Source, operation.SchemaVersion));
        if (idBefore is not null)
        {
            Assert.Equal(idBefore, await ScalarAsync("SELECT CAST(ConnectorId AS NVARCHAR(50)) FROM connectors.ConnectorRegistry WHERE ConnectorType = N'HttpApi';"));
        }
    }

    /// <summary>
    /// A registry row owned by a tenant (TenantId not NULL) is not returned by any catalog read of the store: not by GetAll, the summary
    /// list, GetByType or the operations read. Platform built-ins only (fail closed). The row is plain SQL, removed in finally.
    /// </summary>
    [Fact]
    public async Task TenantOwnedRow_IsNotReturnedByAnyCatalogRead()
    {
        var type = NewType();
        try
        {
            var tenant = await ScalarAsync("SELECT TOP 1 CAST(TenantId AS NVARCHAR(40)) FROM tenancy.Tenants;");
            Assert.NotNull(tenant);
            await ExecAsync(
                @"INSERT INTO connectors.ConnectorRegistry (ConnectorId, ConnectorType, DisplayName, Version, EngineType, Source, TenantId)
                  VALUES (NEWID(), @T, N'Tenant owned test connector', N'1.0.0', N'Test', N'Definition', @Tenant);
                  INSERT INTO connectors.ConnectorOperations (ConnectorType, OperationKey, DisplayName, Category, Description, InputSchema, OutputSchema, SideEffect, Status, Source)
                  VALUES (@T, N'fetch', N'Fetch', N'Test', N'An available operation.', N'{}', N'{}', N'Read', N'Available', N'Definition');",
                ("@T", type), ("@Tenant", Guid.Parse(tenant!)));
            await using var context = NewContext();
            var store = new EfConnectorCatalogStore(context, NullLogger<EfConnectorCatalogStore>.Instance);

            Assert.DoesNotContain(await store.GetAllAsync(CancellationToken.None), c => c.ConnectorType == type);
            Assert.DoesNotContain(await store.ListSummariesAsync(CancellationToken.None), c => c.ConnectorType == type);
            Assert.Null(await store.GetByTypeAsync(type, CancellationToken.None));
            Assert.Null(await store.GetOperationsAsync(type, new ConnectorOperationFilter(null, null, null), CancellationToken.None));
        }
        finally
        {
            await CleanupAsync(type);
        }
    }
}
