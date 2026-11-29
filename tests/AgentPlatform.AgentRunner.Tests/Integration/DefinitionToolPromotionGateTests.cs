// File: DefinitionToolPromotionGateTests.cs
// The promotion gate for agents that pin a definition-backed tool (build-connector-framework part 1; controls C19, C20, C26), exercised
// through the REAL Workflow Registry (draft store, version catalog with the Promote panel's check, promotion service) and the REAL Agent
// Catalog over SQL Server. The definition, its Published version and the connection with its Active revision are arranged with plain SQL
// that satisfies the 0045 triggers (the connector authoring services have their own tests); the tool is saved and published through the
// real tool writer with a pin. Each test asserts that the panel's read and the enforced promote path agree. Also covers the Runner's
// refusal of a definition tool until the definition engine path is wired (part 2): never a fallback to the legacy request path.
// LEFT (queue step 16): this class builds a whole private tenant through AgentInvokeTestSupport.CreateWorldAsync (a throwaway tenant, author and approver; see the
// LEFT note in TestSupport/AgentInvokeTestSupport.cs for the reasons), so it cannot move onto the fixed test tenants yet.

namespace AgentPlatform.AgentRunner.Tests.Integration;

using AgentPlatform.AgentCatalog.Application.Models;
using AgentPlatform.AgentCatalog.Domain.Enums;
using AgentPlatform.AgentCatalog.Domain.Rules;
using AgentPlatform.AgentHarness.Application.Models;
using AgentPlatform.AgentRunner.Infrastructure.AgentInvoke;
using AgentPlatform.AgentRunner.Tests.TestSupport;
using AgentPlatform.WorkflowRegistry.Domain.Exceptions;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using static AgentPlatform.AgentRunner.Tests.TestSupport.AgentInvokeTestSupport;

/// <summary>Promotion gate and run-time refusal for definition-backed tools.</summary>
public sealed class DefinitionToolPromotionGateTests
{
    private const string Manifest = "{\"manifestVersion\":1,\"engine\":\"HttpApi\",\"provider\":\"generic\",\"version\":\"1.0.0\",\"display\":{\"name\":\"Users\",\"iconKey\":\"http\"},\"auth\":{\"type\":\"none\"},\"operations\":[{\"key\":\"list_users\",\"displayName\":\"List users\",\"http\":{\"method\":\"GET\",\"path\":\"/users\",\"recordsPath\":\"\"}}]}";

    private sealed record Arranged(Guid DefinitionId, Guid VersionId, Guid ConnectionId, Guid RevisionId);

    private static async Task ExecAsync(string sql, params (string Name, object? Value)[] parameters)
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString());
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        await command.ExecuteNonQueryAsync();
    }

    /// <summary>Arranges a Published definition version and a connection with an Active revision carrying the invoke scope, by the author and the approver.</summary>
    private static async Task<Arranged> ArrangeAsync(World world)
    {
        Guid definitionId = Guid.NewGuid(), versionId = Guid.NewGuid(), connectionId = Guid.NewGuid(), revisionId = Guid.NewGuid();
        var (t, a, b) = (world.TenantId, world.Author.UserId, world.Approver.UserId);
        await ExecAsync("INSERT INTO connectors.ConnectorDefinitions (DefinitionId, TenantId, [Key], EngineType, Provider, DisplayName, IconKey, CreatedBy) VALUES (@D, @T, @K, N'HttpApi', N'generic', N'Users', N'http', @A);",
            ("@D", definitionId), ("@T", t), ("@K", "d" + definitionId.ToString("N")[..12]), ("@A", a));
        await ExecAsync("INSERT INTO connectors.ConnectorDefinitionVersions (DefinitionVersionId, DefinitionId, TenantId, VersionNumber, Status, ManifestJson, AuthoredBy) VALUES (@V, @D, @T, 1, N'Draft', @M, @A);",
            ("@V", versionId), ("@D", definitionId), ("@T", t), ("@M", Manifest), ("@A", a));
        await ExecAsync("UPDATE connectors.ConnectorDefinitionVersions SET Status = N'Published', PublishedBy = @B, PublishedAt = SYSUTCDATETIME(), ManifestSha256 = @H WHERE DefinitionVersionId = @V;",
            ("@B", b), ("@H", new string('a', 64)), ("@V", versionId));
        await ExecAsync("INSERT INTO connectors.Connections (ConnectionId, TenantId, DefinitionId, Name, CreatedBy) VALUES (@C, @T, @D, @N, @A);",
            ("@C", connectionId), ("@T", t), ("@D", definitionId), ("@N", "c-" + connectionId.ToString("N")[..10]), ("@A", a));
        await ExecAsync("INSERT INTO connectors.ConnectionRevisions (RevisionId, ConnectionId, TenantId, RevisionNumber, Status, BaseUrl, CredentialTargetType, CredentialScopeName, AuthoredBy) VALUES (@R, @C, @T, 1, N'Draft', N'https://api.example.test/v1', N'HttpApi', N'invoke', @A);",
            ("@R", revisionId), ("@C", connectionId), ("@T", t), ("@A", a));
        await ExecAsync("UPDATE connectors.ConnectionRevisions SET Status = N'Active', ActivatedBy = @B, ActivatedAt = SYSUTCDATETIME() WHERE RevisionId = @R;", ("@B", b), ("@R", revisionId));
        await ExecAsync("UPDATE connectors.Connections SET ActiveRevisionId = @R WHERE ConnectionId = @C;", ("@R", revisionId), ("@C", connectionId));
        return new Arranged(definitionId, versionId, connectionId, revisionId);
    }

    /// <summary>Saves a pinned tool (author) and publishes it (approver); returns the tool version id.</summary>
    private static async Task<Guid> PinnedToolAsync(World world, Arranged a, string name)
    {
        var toolId = await world.Author.Tools.CreateToolAsync(new CreateToolRequest(null, name, "A definition tool."), default);
        var versionId = await world.Author.Tools.SaveDraftVersionAsync(
            toolId, new ToolDraft("HttpApi", "{}", "{}", ToolSideEffect.ReadOnly, null, null, null, new DefinitionPin(a.VersionId, a.ConnectionId, "list_users", null)), default);
        var rowVersion = (await world.Approver.ToolReader.GetVersionsAsync(world.TenantId, new[] { versionId }, default)).Single().RowVersion;
        await world.Approver.Tools.PublishToolVersionAsync(versionId, rowVersion);
        return versionId;
    }

    private static async Task<(RegistryPromotionKit Registry, Guid WorkflowId, Guid VersionId)> WorkflowAsync(World world, Guid toolVersionId)
    {
        var (agentId, agentVersion) = await CreateAgentAsync(world, "agent", null, 5, 8000, new[] { toolVersionId });
        var registry = new RegistryPromotionKit(world.TenantId, world.Held);
        var (workflowId, versionId) = await registry.SaveAgentWorkflowAsync(world.Author.UserId, agentId, agentVersion, "task");
        return (registry, workflowId, versionId);
    }

    private static async Task<string[]> RefusedAsync(RegistryPromotionKit registry, Guid workflowId, Guid versionId, World world)
    {
        var check = await registry.GetCheckAsync(workflowId, versionId);
        var ex = await Assert.ThrowsAsync<WorkflowVersionNotPromotableException>(() => registry.PromoteAsync(versionId, world.Approver.UserId));
        var enforced = ex.Issues.Select(i => i.Code).OrderBy(c => c, StringComparer.Ordinal).ToArray();
        Assert.Equal(check.Issues.Select(i => i.Code).OrderBy(c => c, StringComparer.Ordinal), enforced); // the panel and the enforced path agree
        Assert.Empty(await registry.DeclaredScopesAsync(versionId));
        return enforced;
    }

    /// <summary>A healthy definition tool passes the gate and its copied scope is declared at promotion (the Broker's per-run check then accepts it).</summary>
    [Fact]
    public async Task HealthyDefinitionTool_PassesTheGate_AndDeclaresItsScope()
    {
        var world = await CreateWorldAsync();
        var arranged = await ArrangeAsync(world);
        var tool = await PinnedToolAsync(world, arranged, "def_ok");
        var (registry, workflowId, versionId) = await WorkflowAsync(world, tool);
        await using var _ = registry;

        var check = await registry.GetCheckAsync(workflowId, versionId);
        Assert.Empty(check.Issues);
        await registry.PromoteAsync(versionId, world.Approver.UserId);
        Assert.Equal(new[] { "HttpApi/invoke" }, await registry.DeclaredScopesAsync(versionId));
    }

    /// <summary>C26: a pinned definition version that was archived after the tool was published blocks promotion with DEFINITION_VERSION_NOT_PUBLISHED.</summary>
    [Fact]
    public async Task DefinitionVersionNotPublished_IsRefused()
    {
        var world = await CreateWorldAsync();
        var arranged = await ArrangeAsync(world);
        var tool = await PinnedToolAsync(world, arranged, "def_arch");
        var (registry, workflowId, versionId) = await WorkflowAsync(world, tool);
        await using var _ = registry;
        await ExecAsync("UPDATE connectors.ConnectorDefinitionVersions SET Status = N'Archived', StatusChangedBy = @U, StatusChangedAt = SYSUTCDATETIME() WHERE DefinitionVersionId = @V;", ("@U", world.Approver.UserId), ("@V", arranged.VersionId));

        Assert.Contains("DEFINITION_VERSION_NOT_PUBLISHED", await RefusedAsync(registry, workflowId, versionId, world));
    }

    /// <summary>C20: a deprecated definition version stays promotable (existing pins keep running); an archived connection blocks promotion with CONNECTION_ARCHIVED.</summary>
    [Fact]
    public async Task DeprecatedStaysPromotable_ArchivedConnectionIsRefused()
    {
        var world = await CreateWorldAsync();
        var arranged = await ArrangeAsync(world);
        var tool = await PinnedToolAsync(world, arranged, "def_conn");
        var (registry, workflowId, versionId) = await WorkflowAsync(world, tool);
        await using var _ = registry;
        await ExecAsync("UPDATE connectors.ConnectorDefinitionVersions SET Status = N'Deprecated', StatusChangedBy = @U, StatusChangedAt = SYSUTCDATETIME() WHERE DefinitionVersionId = @V;", ("@U", world.Approver.UserId), ("@V", arranged.VersionId));
        Assert.Empty((await registry.GetCheckAsync(workflowId, versionId)).Issues);

        await ExecAsync("UPDATE connectors.Connections SET ArchivedAt = SYSUTCDATETIME(), ArchivedBy = @U WHERE ConnectionId = @C;", ("@U", world.Approver.UserId), ("@C", arranged.ConnectionId));

        Assert.Contains("CONNECTION_ARCHIVED", await RefusedAsync(registry, workflowId, versionId, world));
    }

    /// <summary>C19: a connection whose active revision no longer has the credential pair the tool copied blocks promotion with CONNECTION_CHANGED; one with no active revision is CONNECTION_NOT_ACTIVE.</summary>
    [Fact]
    public async Task ConnectionChangedAndNotActive_AreRefused()
    {
        var world = await CreateWorldAsync();
        var arranged = await ArrangeAsync(world);
        var tool = await PinnedToolAsync(world, arranged, "def_chg");
        var (registry, workflowId, versionId) = await WorkflowAsync(world, tool);
        await using var _ = registry;

        // a new Active revision without the credential scope (author and activator differ, as the trigger demands)
        var newRevision = Guid.NewGuid();
        await ExecAsync("UPDATE connectors.ConnectionRevisions SET Status = N'Superseded' WHERE RevisionId = @R;", ("@R", arranged.RevisionId));
        await ExecAsync("INSERT INTO connectors.ConnectionRevisions (RevisionId, ConnectionId, TenantId, RevisionNumber, Status, BaseUrl, AuthoredBy) VALUES (@R, @C, @T, 2, N'Draft', N'https://api.example.test/v2', @A);",
            ("@R", newRevision), ("@C", arranged.ConnectionId), ("@T", world.TenantId), ("@A", world.Author.UserId));
        await ExecAsync("UPDATE connectors.ConnectionRevisions SET Status = N'Active', ActivatedBy = @B, ActivatedAt = SYSUTCDATETIME() WHERE RevisionId = @R;", ("@B", world.Approver.UserId), ("@R", newRevision));
        await ExecAsync("UPDATE connectors.Connections SET ActiveRevisionId = @R WHERE ConnectionId = @C;", ("@R", newRevision), ("@C", arranged.ConnectionId));
        Assert.Contains("CONNECTION_CHANGED", await RefusedAsync(registry, workflowId, versionId, world));

        await ExecAsync("UPDATE connectors.Connections SET ActiveRevisionId = NULL WHERE ConnectionId = @C;", ("@C", arranged.ConnectionId));
        Assert.Contains("CONNECTION_NOT_ACTIVE", await RefusedAsync(registry, workflowId, versionId, world));
    }

    private static ToolVersionDefinition PinnedDefinition(bool withColumns) => new(
        Guid.NewGuid(), Guid.NewGuid(), null, "lookup_users", "d", 1, DefinitionStatus.Published,
        "HttpApi", "{}", "{\"type\":\"object\",\"properties\":{}}", ToolSideEffect.ReadOnly,
        "HttpApi", "invoke", Guid.NewGuid(), Guid.NewGuid(), DateTime.UtcNow, DateTime.UtcNow, "rv",
        ConnectorOperationKey: "definition", OperationStatus: "Available", ConnectorHasAvailableOperation: true,
        ConnectorDefinitionVersionId: withColumns ? Guid.NewGuid() : null, ConnectionId: withColumns ? Guid.NewGuid() : null,
        DefinitionOperationKey: withColumns ? "list_users" : null);

    /// <summary>C25: until the Runner's definition engine path exists (part 2), a definition tool is refused with DEFINITION_RUNTIME_UNAVAILABLE and nothing is created, opened or invoked; a 'definition' key without its three columns is refused the same way, never run as the legacy request.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RunPath_RefusesADefinitionTool_NeverFallsBackToTheLegacyPath(bool withColumns)
    {
        var registry = new RecordingConnectorRegistry();
        var sessions = new RecordingSessionProvider();
        var binding = new PinnedToolBinding(new[] { new PinnedTool(PinnedDefinition(withColumns)) }, "node-1", registry, sessions, NullLogger.Instance);

        var result = await binding.InvokeAsync(new ToolInvocationRequest(Guid.NewGuid(), "c1", "lookup_users", "{}"), CancellationToken.None);

        Assert.False(result.Succeeded);
        Assert.Equal(ToolInvocationErrorKind.Refused, result.ErrorKind);
        Assert.Contains(ConnectorOperationRule.DefinitionRuntimeUnavailableCode, result.ResultJson);
        Assert.Empty(registry.Created);
        Assert.Empty(sessions.Opens);
        Assert.Empty(registry.Connector.Invocations);
    }

    /// <summary>C25: HasRuntime is true for exactly the ordinal pairs HttpApi + request and HttpApi + definition; case variants, padded keys and other connectors have none; the legacy and definition predicates are exclusive.</summary>
    [Theory]
    [InlineData("HttpApi", "request", true, true, false)]
    [InlineData("HttpApi", "definition", true, false, true)]
    [InlineData("HttpApi", "Definition", false, false, false)]
    [InlineData("HttpApi", " definition", false, false, false)]
    [InlineData("HttpApi", "Request", false, false, false)]
    [InlineData("httpapi", "definition", false, false, false)]
    [InlineData("HttpApi", "search", false, false, false)]
    [InlineData("Slack", "definition", false, false, false)]
    [InlineData("HttpApi", null, false, false, false)]
    public void HasRuntime_IsExactlyTheTwoOrdinalPairs(string connector, string? key, bool hasRuntime, bool legacy, bool definition)
    {
        Assert.Equal(hasRuntime, ConnectorOperationRule.HasRuntime(connector, key));
        Assert.Equal(legacy, ConnectorOperationRule.IsLegacyRequest(connector, key));
        Assert.Equal(definition, ConnectorOperationRule.IsDefinition(connector, key));
    }
}
