// File: InternalOperationTests.cs
// Real-database tests of internal connector operations (migration 0047, IsInternal): an engine entry such as the HttpApi
// 'definition' operation is never a tool author's pick. Proved here with the real tool writer, the real SQL stores and the real
// availability reader over the test database:
//   * saving a tool draft that names an internal operation directly is refused with OPERATION_NOT_AVAILABLE, and an ordinary
//     operation of the same connector still saves;
//   * a version whose catalog operation became internal after the draft was saved is refused at publish with the same code;
//   * the availability reader (Toolkit Action nodes at draft readiness, promotion and run time) reports the same refusal;
//   * a definition-backed tool is unaffected: ToolVersionDefinition does not refuse its internal 'definition' operation.
// The throwaway connector is plain SQL with a unique type and is removed in finally.

using AgentPlatform.AgentCatalog.Application.Models;
using AgentPlatform.AgentCatalog.Domain.Enums;
using AgentPlatform.AgentCatalog.Domain.Exceptions;
using AgentPlatform.AgentCatalog.Infrastructure.Persistence;
using Xunit;
using static AgentPlatform.AgentCatalog.Tests.Integration.CatalogTestSupport;

namespace AgentPlatform.AgentCatalog.Tests.Integration;

/// <summary>Refusal of a directly picked internal operation; see the file header.</summary>
public sealed class InternalOperationTests
{
    /// <summary>Arranges a throwaway connector with one ordinary and one internal Available operation.</summary>
    /// <param name="type">The unique connector type.</param>
    private static async Task ArrangeConnectorAsync(string type)
    {
        await ExecAsync("INSERT INTO connectors.ConnectorRegistry (ConnectorType, DisplayName, Version, EngineType, Source) VALUES (@T, N'Internal test', N'1', N'Test', N'Builtin');", ("@T", type));
        await ExecAsync(
            @"INSERT INTO connectors.ConnectorOperations (ConnectorType, OperationKey, DisplayName, Category, Description, InputSchema, OutputSchema, SideEffect, Status, Source, IsInternal)
              VALUES (@T, N'public_op', N'Public', N'x', N'x', N'{}', N'{}', N'Read', N'Available', N'Builtin', 0),
                     (@T, N'engine_op', N'Engine', N'x', N'x', N'{}', N'{}', N'Read', N'Available', N'Builtin', 1);",
            ("@T", type));
    }

    /// <summary>Removes the throwaway connector and any tool versions that referenced it.</summary>
    /// <param name="type">The connector type.</param>
    private static Task CleanupAsync(string type) => ExecAsync(
        @"DELETE FROM agents.ToolVersions WHERE ConnectorType = @T;
          DELETE FROM connectors.ConnectorOperations WHERE ConnectorType = @T;
          DELETE FROM connectors.ConnectorRegistry WHERE ConnectorType = @T;",
        ("@T", type));

    private static ToolDraft Draft(string type, string key) => new(type, "{}", "{}", ToolSideEffect.ReadOnly, null, null, key);

    /// <summary>A direct pick of an internal operation is refused at save (OPERATION_NOT_AVAILABLE); an ordinary operation of the same connector saves.</summary>
    [Fact]
    public async Task SaveDraft_RefusesAnInternalOperation_ButNotAnOrdinaryOne()
    {
        var type = "IntOp" + Guid.NewGuid().ToString("N")[..8];
        try
        {
            await ArrangeConnectorAsync(type);
            var tenant = await CreateTenantAsync();
            var author = ActAs(tenant, await CreateUserAsync(), AuthorCodes);
            var toolId = await author.Tools.CreateToolAsync(new CreateToolRequest(null, "i_" + Guid.NewGuid().ToString("N")[..10], "Internal operation test."), default);

            var refused = await Assert.ThrowsAsync<AgentCatalogValidationException>(() => author.Tools.SaveDraftVersionAsync(toolId, Draft(type, "engine_op"), default));
            Assert.Equal("OPERATION_NOT_AVAILABLE", refused.Code);
            Assert.Equal(0, await ScalarAsync("SELECT COUNT(*) FROM agents.ToolVersions WHERE ToolId = @T;", ("@T", toolId)));

            Assert.NotEqual(Guid.Empty, await author.Tools.SaveDraftVersionAsync(toolId, Draft(type, "public_op"), default));
        }
        finally
        {
            await CleanupAsync(type);
        }
    }

    /// <summary>A draft saved while its operation was ordinary is refused at publish with OPERATION_NOT_AVAILABLE once the catalog marks the operation internal.</summary>
    [Fact]
    public async Task Publish_RefusesAVersionWhoseOperationIsNowInternal()
    {
        var type = "IntOp" + Guid.NewGuid().ToString("N")[..8];
        try
        {
            await ArrangeConnectorAsync(type);
            var tenant = await CreateTenantAsync();
            var author = ActAs(tenant, await CreateUserAsync(), AuthorCodes);
            var approver = ActAs(tenant, await CreateUserAsync(), ApproverCodes);
            var toolId = await author.Tools.CreateToolAsync(new CreateToolRequest(null, "p_" + Guid.NewGuid().ToString("N")[..10], "Publish refusal test."), default);
            var versionId = await author.Tools.SaveDraftVersionAsync(toolId, Draft(type, "public_op"), default);
            await ExecAsync("UPDATE connectors.ConnectorOperations SET IsInternal = 1 WHERE ConnectorType = @T AND OperationKey = N'public_op';", ("@T", type));

            var refused = await Assert.ThrowsAsync<AgentCatalogValidationException>(() => PublishToolAsync(approver, versionId));

            Assert.Equal("OPERATION_NOT_AVAILABLE", refused.Code);
            var read = (await author.ToolReader.GetVersionsAsync(tenant, new[] { versionId }, default)).Single();
            Assert.True(read.OperationIsInternal);
            Assert.Equal("OPERATION_NOT_AVAILABLE", read.AvailabilityRefusalCode);
        }
        finally
        {
            await CleanupAsync(type);
        }
    }

    /// <summary>The availability reader (Toolkit Action nodes: draft readiness, promotion, run) refuses an internal operation with OPERATION_NOT_AVAILABLE and still allows HttpApi request.</summary>
    [Fact]
    public async Task AvailabilityReader_RefusesAnInternalOperation()
    {
        var type = "IntOp" + Guid.NewGuid().ToString("N")[..8];
        try
        {
            await ArrangeConnectorAsync(type);
            await ConnectorCatalogTestSeed.EnsureHttpApiRequestOperationAsync(ConnectionString);
            var reader = new SqlConnectorAvailabilityReader(ConnectionString);

            Assert.Equal("OPERATION_NOT_AVAILABLE", (await reader.GetAsync(type, "engine_op", default)).RefusalCode);
            Assert.Null((await reader.GetAsync(type, "public_op", default)).RefusalCode);
            Assert.Equal("OPERATION_NOT_AVAILABLE", (await reader.GetAsync("HttpApi", "definition", default)).RefusalCode);
            Assert.Null((await reader.GetAsync("HttpApi", null, default)).RefusalCode); // the request default is unaffected
        }
        finally
        {
            await CleanupAsync(type);
        }
    }

    /// <summary>A definition-backed tool (its three pin columns set) is not refused for naming the internal 'definition' operation; the same version without the columns is.</summary>
    [Fact]
    public void DefinitionBackedTool_IsNotRefused_ButTheSameOperationUnpinnedIs()
    {
        var pinned = new ToolVersionDefinition(
            Guid.NewGuid(), Guid.NewGuid(), null, "t", "d", 1, DefinitionStatus.Draft, "HttpApi", "{}", "{}", ToolSideEffect.ReadOnly, null, null,
            Guid.NewGuid(), null, DateTime.UtcNow, null, "0", ConnectorOperationKey: "definition", OperationStatus: "Available", ConnectorHasAvailableOperation: true,
            ConnectorDefinitionVersionId: Guid.NewGuid(), ConnectionId: Guid.NewGuid(), DefinitionOperationKey: "get_user", OperationIsInternal: true);
        var unpinned = pinned with { ConnectorDefinitionVersionId = null, ConnectionId = null, DefinitionOperationKey = null };

        Assert.Null(pinned.AvailabilityRefusalCode);
        Assert.Equal("OPERATION_NOT_AVAILABLE", unpinned.AvailabilityRefusalCode);
    }
}
