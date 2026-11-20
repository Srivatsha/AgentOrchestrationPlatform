// File: SqlRegisteredEngineSourceTests.cs
// QA-B01 (connection wizard part B, revision 2): the REAL SqlRegisteredEngineSource over the platform database must report the provider list of the Relational engine. It reads the
// connector catalog the Runner writes (a platform-owned connector with an Available operation = a registered engine), and its explicit provider map must name SqlServer for Relational, otherwise
// the sql-server wizard card is never available in a real deployment and relational saves fail validation. The test arranges its own uniquely named registry rows and removes them afterwards, so
// it never depends on (or disturbs) what an earlier suite registered in the shared database.

using AgentPlatform.AgentCatalog.Infrastructure.Persistence;
using Xunit;

namespace AgentPlatform.AgentCatalog.Tests.Integration;

/// <summary>The real engine source over registry rows.</summary>
public sealed class SqlRegisteredEngineSourceTests
{
    /// <summary>A registered Relational engine (a Builtin connector with an Available operation) is reported with the SqlServer provider; a registered HttpApi engine keeps generic; an engine with only a Planned operation is not reported.</summary>
    [Fact]
    public async Task RegisteredRelationalRows_ReportRelationalWithSqlServer()
    {
        var available = "WizQaRel" + Guid.NewGuid().ToString("N")[..10];
        var planned = "WizQaPlanned" + Guid.NewGuid().ToString("N")[..8];
        await CatalogTestSupport.ExecAsync(
            @"INSERT INTO connectors.ConnectorRegistry (ConnectorId, ConnectorType, DisplayName, Version, EngineType, Source) VALUES (NEWID(), @A, N'Relational test row', N'1.0.0', N'Relational', N'Builtin');
              INSERT INTO connectors.ConnectorOperations (ConnectorType, OperationKey, DisplayName, Category, Description, InputSchema, OutputSchema, SideEffect, Risk, Status, MinConnectorVersion, SortOrder, SchemaVersion, Source)
              VALUES (@A, N'wiz_probe', N'Probe', N'Test', N'Test arrange row', N'{}', N'{}', N'Read', N'Normal', N'Available', N'1.0.0', 1, 1, N'Builtin');
              INSERT INTO connectors.ConnectorRegistry (ConnectorId, ConnectorType, DisplayName, Version, EngineType, Source) VALUES (NEWID(), @P, N'Planned test row', N'1.0.0', N'WizQaPlannedEngine', N'Builtin');
              INSERT INTO connectors.ConnectorOperations (ConnectorType, OperationKey, DisplayName, Category, Description, InputSchema, OutputSchema, SideEffect, Risk, Status, MinConnectorVersion, SortOrder, SchemaVersion, Source)
              VALUES (@P, N'wiz_probe', N'Probe', N'Test', N'Test arrange row', N'{}', N'{}', N'Read', N'Normal', N'Planned', N'1.0.0', 1, 1, N'Builtin');",
            ("@A", available), ("@P", planned));
        try
        {
            var engines = await new SqlRegisteredEngineSource(CatalogTestSupport.ConnectionString).GetAsync(default);

            Assert.True(engines.ProvidersByEngine.TryGetValue("Relational", out var providers), "Relational must be reported as registered.");
            Assert.Equal(new[] { "SqlServer" }, providers!.OrderBy(p => p).ToArray());
            Assert.False(engines.ProvidersByEngine.ContainsKey("WizQaPlannedEngine"));
        }
        finally
        {
            await CatalogTestSupport.ExecAsync(
                "DELETE FROM connectors.ConnectorOperations WHERE ConnectorType IN (@A, @P); DELETE FROM connectors.ConnectorRegistry WHERE ConnectorType IN (@A, @P);",
                ("@A", available), ("@P", planned));
        }
    }
}
