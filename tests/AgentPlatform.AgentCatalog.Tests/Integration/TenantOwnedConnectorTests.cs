// File: TenantOwnedConnectorTests.cs
// Real-database tests (real SqlToolCatalogStore, ToolCatalogWriter and CatalogValidation over the migrated test database) that a
// connectors.ConnectorRegistry row owned by a tenant (TenantId not NULL) is never trusted by the Agent Catalog. Until a tenant-custom
// connector feature exists, only platform built-ins (TenantId IS NULL) count, so the catalog fails closed:
//   * a tool draft naming a tenant-owned connector is refused as "not registered";
//   * a tool version already pointing at one reads back with no resolvable operation and no available operation, so it is refused
//     with CONNECTOR_NOT_AVAILABLE at publish.
// The row is inserted with plain SQL and removed in a finally block. The class is in the schema-mutating collection so it never runs
// beside the test that checksums the connector tables.

using AgentPlatform.AgentCatalog.Application.Models;
using AgentPlatform.AgentCatalog.Domain.Exceptions;
using AgentPlatform.AgentCatalog.Domain.Rules;
using Xunit;
using static AgentPlatform.AgentCatalog.Tests.Integration.CatalogTestSupport;

namespace AgentPlatform.AgentCatalog.Tests.Integration;

/// <summary>A tenant-owned connector registry row is ignored by tool validation and reads; see the file header.</summary>
[Collection(SchemaMutatingCollection.Name)]
public sealed class TenantOwnedConnectorTests
{
    /// <summary>Inserts a tenant-owned connector with one Available operation ("fetch"), runs the body, then removes the rows.</summary>
    /// <param name="tenant">The owning tenant.</param>
    /// <param name="body">Receives the throwaway connector type.</param>
    private static async Task WithTenantConnectorAsync(Guid tenant, Func<string, Task> body)
    {
        var type = "TenantOwned" + Guid.NewGuid().ToString("N")[..10];
        try
        {
            await ExecAsync(
                @"INSERT INTO connectors.ConnectorRegistry (ConnectorId, ConnectorType, DisplayName, Version, EngineType, Source, TenantId)
                  VALUES (NEWID(), @T, N'Tenant owned test connector', N'1.0.0', N'Test', N'Definition', @Tenant);
                  INSERT INTO connectors.ConnectorOperations (ConnectorType, OperationKey, DisplayName, Category, Description, InputSchema, OutputSchema, SideEffect, Status, Source)
                  VALUES (@T, N'fetch', N'Fetch', N'Test', N'An available operation.', N'{""type"":""object""}', N'{""type"":""object""}', N'Read', N'Available', N'Definition');",
                ("@T", type), ("@Tenant", tenant));
            await body(type);
        }
        finally
        {
            await ExecAsync(
                "DELETE FROM connectors.ConnectorOperations WHERE ConnectorType = @T; DELETE FROM connectors.ConnectorRegistry WHERE ConnectorType = @T;",
                ("@T", type));
        }
    }

    /// <summary>A draft naming a tenant-owned connector is refused: only platform built-in connectors count.</summary>
    [Fact]
    public async Task ToolDraft_NamingATenantOwnedConnector_IsRefused()
    {
        var tenant = await CreateTenantAsync();
        var author = ActAs(tenant, await CreateUserAsync(), AuthorCodes);
        var toolId = await author.Tools.CreateToolAsync(new CreateToolRequest(null, "t_" + Guid.NewGuid().ToString("N")[..10], "tenant connector test"), default);

        await WithTenantConnectorAsync(tenant, async type =>
        {
            var error = await Assert.ThrowsAsync<AgentCatalogValidationException>(() =>
                author.Tools.SaveDraftVersionAsync(toolId, ToolDraft(connector: type) with { ConnectorOperationKey = "fetch" }, default));

            Assert.Contains("not registered", error.Message);
        });
    }

    /// <summary>A version that points at a tenant-owned connector reads back unresolved and is refused at publish with CONNECTOR_NOT_AVAILABLE.</summary>
    [Fact]
    public async Task VersionPointingAtATenantOwnedConnector_ReadsUnresolved_AndIsRefusedAtPublish()
    {
        var tenant = await CreateTenantAsync();
        var author = ActAs(tenant, await CreateUserAsync(), AuthorCodes);
        var approver = ActAs(tenant, await CreateUserAsync(), ApproverCodes);
        var toolId = await author.Tools.CreateToolAsync(new CreateToolRequest(null, "t_" + Guid.NewGuid().ToString("N")[..10], "tenant connector test"), default);
        var versionId = await author.Tools.SaveDraftVersionAsync(toolId, ToolDraft(), default);

        await WithTenantConnectorAsync(tenant, async type =>
        {
            await ExecAsync(
                "UPDATE agents.ToolVersions SET ConnectorType = @C, ConnectorOperationKey = 'fetch' WHERE ToolVersionId = @V;",
                ("@C", type), ("@V", versionId));
            var read = (await approver.ToolReader.GetVersionsAsync(approver.TenantId, new[] { versionId }, default)).Single();
            Assert.Null(read.OperationStatus);
            Assert.False(read.ConnectorHasAvailableOperation);
            Assert.Equal(ConnectorOperationRule.ConnectorNotAvailableCode, read.AvailabilityRefusalCode);

            var error = await Assert.ThrowsAsync<AgentCatalogValidationException>(() => approver.Tools.PublishVersionAsync(versionId, read.RowVersion, default));

            Assert.Equal(ConnectorOperationRule.ConnectorNotAvailableCode, error.Code);
            await ExecAsync(
                "UPDATE agents.ToolVersions SET ConnectorType = N'HttpApi', ConnectorOperationKey = NULL WHERE ToolVersionId = @V;", ("@V", versionId));
        });
    }

    /// <summary>The rule fails closed: unknown inputs are never treated as available.</summary>
    [Theory]
    [InlineData(null, false, "CONNECTOR_NOT_AVAILABLE")]
    [InlineData("Available", false, "CONNECTOR_NOT_AVAILABLE")]
    [InlineData(null, true, "OPERATION_NOT_AVAILABLE")]
    [InlineData("Planned", true, "OPERATION_NOT_AVAILABLE")]
    [InlineData("Available", true, null)]
    public void RefusalCode_FailsClosed(string? status, bool connectorAvailable, string? expected) =>
        Assert.Equal(expected, ConnectorOperationRule.RefusalCode(status, connectorAvailable));
}
