// File: PlannedOperationRealDatabaseTests.cs
// Planned connector operations (build-connector-operations-catalog) against the REAL Agent Catalog readers and writers, the
// REAL PinnedToolBinding and the REAL Workflow Registry promotion gate over SQL Server:
//   * run time: a tool version read from SQL whose connector has no Available operation (Slack: every operation is
//     Planned) is refused by the binding with CONNECTOR_NOT_AVAILABLE and nothing executes (the operation-level code,
//     OPERATION_NOT_AVAILABLE, is covered by PinnedToolBindingOperationTests because no shipped connector is partly Available); an existing HttpApi tool with a NULL operation key, read from SQL, still invokes as "request";
//   * promotion: an agent version that pins a tool of such a connector is refused with CONNECTOR_NOT_AVAILABLE, and the panel's
//     check and the enforced promote path agree.
// The operation-level code, OPERATION_NOT_AVAILABLE, is proved the same way (promotion check, enforced promotion and the run
// stage over SQL) on a ThrowawayConnector that has an Available operation next to its Planned "later" one.
// The database does not check Status, so these tests reach a Published Planned row with plain SQL, the way no caller could.
// LEFT (queue step 16): this class builds a whole private tenant through AgentInvokeTestSupport.CreateWorldAsync (a throwaway tenant, author and approver; see the
// LEFT note in TestSupport/AgentInvokeTestSupport.cs for the reasons), so it cannot move onto the fixed test tenants yet.

namespace AgentPlatform.AgentRunner.Tests.Integration;

using AgentPlatform.AgentCatalog.Application.Models;
using AgentPlatform.AgentHarness.Application.Models;
using AgentPlatform.AgentRunner.Infrastructure.AgentInvoke;
using AgentPlatform.AgentRunner.Tests.TestSupport;
using AgentPlatform.WorkflowRegistry.Domain.Exceptions;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using static AgentPlatform.AgentRunner.Tests.TestSupport.AgentInvokeTestSupport;

/// <summary>Planned operations at run time and at promotion, on real implementations; see the file header.</summary>
public sealed class PlannedOperationRealDatabaseTests
{
    private const string Config = "{\"method\":\"GET\",\"url\":\"https://api.github.com/zen\"}";

    private const string EmptySchema = "{\"type\":\"object\",\"properties\":{}}";

    private static async Task ExecAsync(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = await SqlTestSupport.OpenConnectionAsync();
        await using var command = new SqlCommand(sql, connection);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        await command.ExecuteNonQueryAsync();
    }

    /// <summary>Creates a Published tool version on Slack.post_message (Planned): saved as an HttpApi draft, switched and published with SQL.</summary>
    private static async Task<Guid> PlannedPublishedToolAsync(World world, string name)
    {
        var (_, versionId) = await CreateToolAsync(world, name, Config, EmptySchema, scope: null, publish: false);
        await ExecAsync("UPDATE agents.ToolVersions SET ConnectorType = 'Slack', ConnectorOperationKey = 'post_message' WHERE ToolVersionId = @V;", ("@V", versionId));
        await ExecAsync(
            @"UPDATE tv SET Status = 'Published', PublishedBy = @P, PublishedAt = SYSUTCDATETIME(), CapturedToolName = t.Name, CapturedToolDescription = t.Description
              FROM agents.ToolVersions tv INNER JOIN agents.Tools t ON t.ToolId = tv.ToolId WHERE tv.ToolVersionId = @V;",
            ("@P", world.Approver.UserId), ("@V", versionId));
        return versionId;
    }

    private static async Task<ToolVersionDefinition> ReadAsync(World world, Guid toolVersionId) =>
        (await world.Author.ToolReader.GetVersionsAsync(world.TenantId, new[] { toolVersionId }, default)).Single();

    private static PinnedToolBinding Binding(ToolVersionDefinition definition, out RecordingConnectorRegistry registry, out RecordingSessionProvider sessions)
    {
        registry = new RecordingConnectorRegistry();
        sessions = new RecordingSessionProvider();
        return new PinnedToolBinding(new[] { new PinnedTool(definition) }, "node-1", registry, sessions, NullLogger.Instance);
    }

    /// <summary>A tool version read from SQL whose operation is Planned is refused at run time and nothing executes.</summary>
    [Fact]
    public async Task PlannedOperationToolReadFromSql_IsRefusedAtRun_AndNothingExecutes()
    {
        var world = await CreateWorldAsync();
        var versionId = await PlannedPublishedToolAsync(world, "planned_click");
        var definition = await ReadAsync(world, versionId);
        Assert.Equal("Planned", definition.OperationStatus);
        var binding = Binding(definition, out var registry, out var sessions);

        var result = await binding.InvokeAsync(new ToolInvocationRequest(Guid.NewGuid(), "c1", "planned_click", "{}"), CancellationToken.None);

        Assert.False(result.Succeeded);
        Assert.Equal(ToolInvocationErrorKind.Refused, result.ErrorKind);
        Assert.Contains("CONNECTOR_NOT_AVAILABLE", result.ResultJson);
        Assert.Empty(registry.Created);
        Assert.Empty(sessions.Opens);
        Assert.Empty(registry.Connector.Invocations);
    }

    /// <summary>An existing HttpApi tool with a NULL operation key, read from SQL, resolves to "request" (Available) and still invokes.</summary>
    [Fact]
    public async Task ExistingHttpApiToolWithNullKey_ReadFromSql_StillInvokes()
    {
        var world = await CreateWorldAsync();
        var (_, versionId) = await CreateToolAsync(world, "legacy_zen", Config, EmptySchema, scope: "invoke");
        var definition = await ReadAsync(world, versionId);
        Assert.Null(definition.ConnectorOperationKey);
        Assert.Equal("request", definition.EffectiveOperationKey);
        Assert.Equal("Available", definition.OperationStatus);
        var binding = Binding(definition, out var registry, out var sessions);

        var result = await binding.InvokeAsync(new ToolInvocationRequest(Guid.NewGuid(), "c1", "legacy_zen", "{}"), CancellationToken.None);

        Assert.True(result.Succeeded);
        Assert.Single(registry.Connector.Invocations);
        Assert.Single(sessions.Opens);
    }

    /// <summary>An agent version that pins a Planned-operation tool is refused at promotion; the panel's check and the enforced path agree.</summary>
    [Fact]
    public async Task AgentPinningAPlannedOperationTool_IsRefusedAtPromotion()
    {
        var world = await CreateWorldAsync();
        var toolVersion = await PlannedPublishedToolAsync(world, "planned_pin");
        var (agentId, agentVersion) = await CreateAgentAsync(world, "agent", null, 5, 8000, Array.Empty<Guid>(), publish: false);
        await ExecAsync("INSERT INTO agents.AgentVersionTools (AgentVersionId, ToolVersionId) VALUES (@A, @T);", ("@A", agentVersion), ("@T", toolVersion));
        await ExecAsync(
            "UPDATE agents.AgentVersions SET Status = 'Published', PublishedBy = @P, PublishedAt = SYSUTCDATETIME() WHERE AgentVersionId = @V;",
            ("@P", world.Approver.UserId), ("@V", agentVersion));
        await using var registry = new RegistryPromotionKit(world.TenantId, world.Held);
        var (workflowId, versionId) = await registry.SaveAgentWorkflowAsync(world.Author.UserId, agentId, agentVersion, "task");

        var check = await registry.GetCheckAsync(workflowId, versionId);
        var thrown = await Assert.ThrowsAsync<WorkflowVersionNotPromotableException>(() => registry.PromoteAsync(versionId, world.Approver.UserId));

        Assert.Contains(check.Issues, i => i.Code == "CONNECTOR_NOT_AVAILABLE" && i.NodeId == "agent1" && i.Message.Contains("planned_pin"));
        Assert.Contains(thrown.Issues, i => i.Code == "CONNECTOR_NOT_AVAILABLE");
        Assert.Empty(await registry.DeclaredScopesAsync(versionId));
    }

    /// <summary>Creates a Published tool version on the throwaway connector's Planned "later" operation: saved on "fetch", switched and published with SQL.</summary>
    private static async Task<Guid> PublishedLaterToolAsync(World world, ThrowawayConnector connector, string name)
    {
        var (_, versionId) = await CreateConnectorToolAsync(world, connector.Type, "fetch", name, publish: false);
        await ExecAsync("UPDATE agents.ToolVersions SET ConnectorOperationKey = 'later' WHERE ToolVersionId = @V;", ("@V", versionId));
        await ExecAsync(
            @"UPDATE tv SET Status = 'Published', PublishedBy = @P, PublishedAt = SYSUTCDATETIME(), CapturedToolName = t.Name, CapturedToolDescription = t.Description
              FROM agents.ToolVersions tv INNER JOIN agents.Tools t ON t.ToolId = tv.ToolId WHERE tv.ToolVersionId = @V;",
            ("@P", world.Approver.UserId), ("@V", versionId));
        return versionId;
    }

    /// <summary>B4(c): a connector with an Available operation whose pinned tool uses a Planned one is refused at promotion with OPERATION_NOT_AVAILABLE, in the panel's check and the enforced path alike.</summary>
    [Fact]
    public async Task AgentPinningAPlannedOperationOfAMixedConnector_IsRefusedAtPromotion_WithTheOperationCode()
    {
        await using var connector = await ThrowawayConnector.CreateAsync();
        var world = await CreateWorldAsync();
        var toolVersion = await PublishedLaterToolAsync(world, connector, "mixed_later_pin");
        var (agentId, agentVersion) = await CreateAgentAsync(world, "agent", null, 5, 8000, Array.Empty<Guid>(), publish: false);
        await ExecAsync("INSERT INTO agents.AgentVersionTools (AgentVersionId, ToolVersionId) VALUES (@A, @T);", ("@A", agentVersion), ("@T", toolVersion));
        await ExecAsync(
            "UPDATE agents.AgentVersions SET Status = 'Published', PublishedBy = @P, PublishedAt = SYSUTCDATETIME() WHERE AgentVersionId = @V;",
            ("@P", world.Approver.UserId), ("@V", agentVersion));
        await using var registry = new RegistryPromotionKit(world.TenantId, world.Held);
        var (workflowId, versionId) = await registry.SaveAgentWorkflowAsync(world.Author.UserId, agentId, agentVersion, "task");

        var check = await registry.GetCheckAsync(workflowId, versionId);
        var thrown = await Assert.ThrowsAsync<WorkflowVersionNotPromotableException>(() => registry.PromoteAsync(versionId, world.Approver.UserId));

        Assert.Contains(check.Issues, i => i.Code == "OPERATION_NOT_AVAILABLE" && i.NodeId == "agent1" && i.Message.Contains("mixed_later_pin"));
        Assert.DoesNotContain(check.Issues, i => i.Code == "CONNECTOR_NOT_AVAILABLE");
        Assert.Contains(thrown.Issues, i => i.Code == "OPERATION_NOT_AVAILABLE");
        Assert.Empty(await registry.DeclaredScopesAsync(versionId));
    }

    /// <summary>B4(e): a tool version on a Planned operation of a connector that has an Available one, read from SQL, is refused by the real binding with OPERATION_NOT_AVAILABLE and nothing executes.</summary>
    [Fact]
    public async Task PlannedOperationOfAMixedConnector_ReadFromSql_IsRefusedAtRunWithTheOperationCode()
    {
        await using var connector = await ThrowawayConnector.CreateAsync();
        var world = await CreateWorldAsync();
        var versionId = await PublishedLaterToolAsync(world, connector, "mixed_later_run");
        var definition = await ReadAsync(world, versionId);
        Assert.Equal("Planned", definition.OperationStatus);
        Assert.True(definition.ConnectorHasAvailableOperation);
        var binding = Binding(definition, out var registry, out var sessions);

        var result = await binding.InvokeAsync(new ToolInvocationRequest(Guid.NewGuid(), "c1", "mixed_later_run", "{}"), CancellationToken.None);

        Assert.False(result.Succeeded);
        Assert.Equal(ToolInvocationErrorKind.Refused, result.ErrorKind);
        Assert.Contains("OPERATION_NOT_AVAILABLE", result.ResultJson);
        Assert.DoesNotContain("CONNECTOR_NOT_AVAILABLE", result.ResultJson);
        Assert.Empty(registry.Created);
        Assert.Empty(sessions.Opens);
        Assert.Empty(registry.Connector.Invocations);
    }
}
