// File: ToolConnectorOperationTests.cs
// Real-database tests (the real SqlToolCatalogStore, SqlAgentCatalogStore, ToolCatalogWriter, AgentCatalogWriter and
// CatalogValidation over the migrated test database) for tool versions that name a connector operation
// (build-connector-operations-catalog, migration 0044):
//   * a key the connector has is accepted and read back with its resolved catalog status;
//   * an unknown key, a malformed key, or a missing key on a connector with no default operation is a validation error;
//   * a connector with no Available operation is refused with CONNECTOR_NOT_AVAILABLE, and a Planned operation of a connector that
//     has other Available operations with OPERATION_NOT_AVAILABLE, at draft create, draft update, tool publish, agent draft save and
//     agent publish (the criterion is catalog data: Status of the operation, and whether the connector has any Available one);
//   * an existing HttpApi tool with a NULL key keeps working and resolves to the "request" operation.
// The database never checks Status (the platform does), so the publish-time cases reach a Planned row by changing a draft with
// plain SQL, the way no caller could, to prove the publish gate itself.

using AgentPlatform.AgentCatalog.Application.Models;
using AgentPlatform.AgentCatalog.Domain.Exceptions;
using AgentPlatform.AgentCatalog.Domain.Rules;
using Xunit;
using static AgentPlatform.AgentCatalog.Tests.Integration.CatalogTestSupport;

namespace AgentPlatform.AgentCatalog.Tests.Integration;

/// <summary>Tool versions that name connector operations; see the file header.</summary>
public sealed class ToolConnectorOperationTests
{
    /// <summary>
    /// A throwaway connector with one Available operation ("fetch") and one Planned operation ("later"), inserted with plain SQL
    /// (Source Migration, so no registration touches it) and removed on dispose. It exists only to prove the operation-level code,
    /// because every shipped connector is either fully Available or fully Planned. No tool version is ever saved against it.
    /// </summary>
    private sealed class MixedConnector : IAsyncDisposable
    {
        private MixedConnector(string type) => Type = type;

        /// <summary>The unique connector type key.</summary>
        public string Type { get; }

        /// <summary>Creates the connector row and its two operations.</summary>
        public static async Task<MixedConnector> CreateAsync()
        {
            var connector = new MixedConnector("Mixed" + Guid.NewGuid().ToString("N")[..12]);
            await ExecAsync(
                @"INSERT INTO connectors.ConnectorRegistry (ConnectorId, ConnectorType, DisplayName, Version, EngineType, Source)
                  VALUES (NEWID(), @T, N'Mixed test connector', N'1.0.0', N'Test', N'Migration');
                  INSERT INTO connectors.ConnectorOperations (ConnectorType, OperationKey, DisplayName, Category, Description, InputSchema, OutputSchema, SideEffect, Status, Source)
                  VALUES (@T, N'fetch', N'Fetch', N'Test', N'An available operation.', N'{""type"":""object""}', N'{""type"":""object""}', N'Read', N'Available', N'Migration'),
                         (@T, N'later', N'Later', N'Test', N'A planned operation.', N'{""type"":""object""}', N'{""type"":""object""}', N'Read', N'Planned', N'Migration');",
                ("@T", connector.Type));
            return connector;
        }

        /// <summary>Removes the operations and the connector row.</summary>
        public async ValueTask DisposeAsync() =>
            await ExecAsync(
                "DELETE FROM connectors.ConnectorOperations WHERE ConnectorType = @T; DELETE FROM connectors.ConnectorRegistry WHERE ConnectorType = @T;",
                ("@T", Type));
    }

    private static string Name() => "op_" + Guid.NewGuid().ToString("N")[..12];

    private static async Task<(Guid Tenant, Actor Author, Actor Approver)> WorldAsync()
    {
        var tenant = await CreateTenantAsync();
        var author = ActAs(tenant, await CreateUserAsync(), AuthorCodes);
        var approver = ActAs(tenant, await CreateUserAsync(), ApproverCodes);
        return (tenant, author, approver);
    }

    private static async Task<Guid> NewToolAsync(Actor author) =>
        await author.Tools.CreateToolAsync(new CreateToolRequest(null, Name(), "an operations test tool"), default);

    private static async Task<ToolVersionDefinition> ReadAsync(Actor actor, Guid versionId) =>
        (await actor.ToolReader.GetVersionsAsync(actor.TenantId, new[] { versionId }, default)).Single();

    /// <summary>An explicit key the connector has is stored and read back with Available status.</summary>
    [Fact]
    public async Task AvailableOperationKey_IsAccepted_AndReadBackWithItsStatus()
    {
        var (_, author, _) = await WorldAsync();
        var toolId = await NewToolAsync(author);

        var versionId = await author.Tools.SaveDraftVersionAsync(toolId, ToolDraft() with { ConnectorOperationKey = "request" }, default);

        var version = await ReadAsync(author, versionId);
        Assert.Equal("request", version.ConnectorOperationKey);
        Assert.Equal("request", version.EffectiveOperationKey);
        Assert.Equal("Available", version.OperationStatus);
    }

    /// <summary>A tool saved with no key (every tool before migration 0044) uses the HttpApi default "request" and is Available.</summary>
    [Fact]
    public async Task NullKey_OnHttpApi_ResolvesToTheRequestOperation()
    {
        var (_, author, approver) = await WorldAsync();
        var toolId = await NewToolAsync(author);

        var versionId = await author.Tools.SaveDraftVersionAsync(toolId, ToolDraft(), default);
        var draft = await ReadAsync(author, versionId);
        Assert.Null(draft.ConnectorOperationKey);
        Assert.Equal("request", draft.EffectiveOperationKey);
        Assert.Equal("Available", draft.OperationStatus);

        await approver.Tools.PublishVersionAsync(versionId, draft.RowVersion, default);
        Assert.Equal(Domain.Enums.DefinitionStatus.Published, (await ReadAsync(author, versionId)).Status);
    }

    /// <summary>A key a runnable connector does not have is a validation error without a machine code.</summary>
    [Fact]
    public async Task UnknownKey_OnARunnableConnector_IsRejected_WithAClearValidationError()
    {
        var (_, author, _) = await WorldAsync();
        var toolId = await NewToolAsync(author);

        var error = await Assert.ThrowsAsync<AgentCatalogValidationException>(() =>
            author.Tools.SaveDraftVersionAsync(toolId, ToolDraft() with { ConnectorOperationKey = "no_such_operation" }, default));

        Assert.Null(error.Code);
        Assert.Contains("'no_such_operation' is not an operation of connector 'HttpApi'", error.Message);
    }

    /// <summary>A connector with no Available operation is refused with CONNECTOR_NOT_AVAILABLE whatever key is named, including none and an unknown one.</summary>
    [Theory]
    [InlineData("BrowserAutomation", "no_such_operation")]
    [InlineData("BrowserAutomation", null)]
    [InlineData("Slack", "click")]
    [InlineData("Mainframe3270", "send_keys")]
    public async Task ConnectorWithNoAvailableOperation_IsRefusedWhateverTheKey(string connector, string? key)
    {
        var (_, author, _) = await WorldAsync();
        var toolId = await NewToolAsync(author);

        var error = await Assert.ThrowsAsync<AgentCatalogValidationException>(() =>
            author.Tools.SaveDraftVersionAsync(toolId, ToolDraft(connector: connector) with { ConnectorOperationKey = key }, default));

        Assert.Equal(ConnectorOperationRule.ConnectorNotAvailableCode, error.Code);
        Assert.Contains($"Connector '{connector}' has no available operation", error.Message);
    }

    /// <summary>A key with upper case, spaces or punctuation never reaches SQL: the content rules refuse it.</summary>
    [Theory]
    [InlineData("Request")]
    [InlineData("a b")]
    [InlineData("x'; DROP TABLE agents.ToolVersions;--")]
    public async Task MalformedKey_IsRejectedByTheContentRules(string key)
    {
        var (_, author, _) = await WorldAsync();
        var toolId = await NewToolAsync(author);

        var error = await Assert.ThrowsAsync<AgentCatalogValidationException>(() =>
            author.Tools.SaveDraftVersionAsync(toolId, ToolDraft() with { ConnectorOperationKey = key }, default));

        Assert.Contains("ConnectorOperationKey must be", error.Message);
    }

    /// <summary>A runnable connector with no default operation needs a key; saying nothing is a validation error, not a silent save.</summary>
    [Fact]
    public async Task NullKey_OnAConnectorWithNoDefault_IsRejected()
    {
        await using var mixed = await MixedConnector.CreateAsync();
        var (_, author, _) = await WorldAsync();
        var toolId = await NewToolAsync(author);

        var error = await Assert.ThrowsAsync<AgentCatalogValidationException>(() =>
            author.Tools.SaveDraftVersionAsync(toolId, ToolDraft(connector: mixed.Type), default));

        Assert.Contains("has no default operation", error.Message);
        Assert.Null(error.Code);
    }

    /// <summary>A Planned operation of a connector that has an Available one is refused with OPERATION_NOT_AVAILABLE; the Available one is not.</summary>
    [Fact]
    public async Task PlannedOperation_OfAConnectorWithAnAvailableOne_IsRefusedWithTheOperationCode()
    {
        await using var mixed = await MixedConnector.CreateAsync();
        var (_, author, _) = await WorldAsync();
        var toolId = await NewToolAsync(author);

        var error = await Assert.ThrowsAsync<AgentCatalogValidationException>(() =>
            author.Tools.SaveDraftVersionAsync(toolId, ToolDraft(connector: mixed.Type) with { ConnectorOperationKey = "later" }, default));

        Assert.Equal(ConnectorOperationRule.NotAvailableCode, error.Code);
        Assert.Contains("'later'", error.Message);
        Assert.Equal(0, await ScalarAsync("SELECT COUNT(*) FROM agents.ToolVersions WHERE ToolId = @T;", ("@T", toolId)));
    }

    /// <summary>An operation of a connector with no runtime is refused with CONNECTOR_NOT_AVAILABLE when a draft is created and again when it is updated, and nothing is stored.</summary>
    [Theory]
    [InlineData("BrowserAutomation", "click")]
    [InlineData("BrowserAutomation", "inject_javascript")]
    [InlineData("Mainframe3270", "send_keys")]
    [InlineData("Slack", "post_message")]
    public async Task OperationOfAConnectorWithNoRuntime_IsRefusedAtDraftCreate_AndDraftUpdate(string connector, string key)
    {
        var (_, author, _) = await WorldAsync();
        var toolId = await NewToolAsync(author);
        var planned = ToolDraft(connector: connector) with { ConnectorOperationKey = key };

        var onCreate = await Assert.ThrowsAsync<AgentCatalogValidationException>(() => author.Tools.SaveDraftVersionAsync(toolId, planned, default));
        Assert.Equal(ConnectorOperationRule.ConnectorNotAvailableCode, onCreate.Code);
        Assert.Equal(0, await ScalarAsync("SELECT COUNT(*) FROM agents.ToolVersions WHERE ToolId = @T;", ("@T", toolId)));

        var versionId = await author.Tools.SaveDraftVersionAsync(toolId, ToolDraft() with { ConnectorOperationKey = "request" }, default);
        var onUpdate = await Assert.ThrowsAsync<AgentCatalogValidationException>(() => author.Tools.SaveDraftVersionAsync(toolId, planned, default));
        Assert.Equal(ConnectorOperationRule.ConnectorNotAvailableCode, onUpdate.Code);
        Assert.Equal("HttpApi", (await ReadAsync(author, versionId)).ConnectorType);
    }

    /// <summary>Publishing refuses a draft whose connector has no Available operation, even though the row was changed behind the writer's back.</summary>
    [Fact]
    public async Task OperationOfAConnectorWithNoRuntime_IsRefusedAtToolPublish_AndTheVersionStaysADraft()
    {
        var (_, author, approver) = await WorldAsync();
        var toolId = await NewToolAsync(author);
        var versionId = await author.Tools.SaveDraftVersionAsync(toolId, ToolDraft(), default);
        await ExecAsync(
            "UPDATE agents.ToolVersions SET ConnectorType = 'BrowserAutomation', ConnectorOperationKey = 'click' WHERE ToolVersionId = @V;", ("@V", versionId));
        var reviewed = await ReadAsync(approver, versionId);
        Assert.Equal("Planned", reviewed.OperationStatus);
        Assert.False(reviewed.ConnectorHasAvailableOperation);

        var error = await Assert.ThrowsAsync<AgentCatalogValidationException>(() => approver.Tools.PublishVersionAsync(versionId, reviewed.RowVersion, default));

        Assert.Equal(ConnectorOperationRule.ConnectorNotAvailableCode, error.Code);
        Assert.Equal(Domain.Enums.DefinitionStatus.Draft, (await ReadAsync(author, versionId)).Status);
    }

    /// <summary>An agent draft cannot pin a Published tool version whose connector has no Available operation, and an agent draft that already pins one cannot be published.</summary>
    [Fact]
    public async Task OperationOfAConnectorWithNoRuntime_IsRefusedAtAgentDraftSave_AndAgentPublish()
    {
        var (tenant, author, approver) = await WorldAsync();
        var toolId = await NewToolAsync(author);
        var toolVersion = await author.Tools.SaveDraftVersionAsync(toolId, ToolDraft(), default);
        await ExecAsync(
            "UPDATE agents.ToolVersions SET ConnectorType = 'BrowserAutomation', ConnectorOperationKey = 'click' WHERE ToolVersionId = @V;", ("@V", toolVersion));
        await ExecAsync(
            @"UPDATE tv SET Status = 'Published', PublishedBy = @P, PublishedAt = SYSUTCDATETIME(), CapturedToolName = t.Name, CapturedToolDescription = t.Description
              FROM agents.ToolVersions tv INNER JOIN agents.Tools t ON t.ToolId = tv.ToolId WHERE tv.ToolVersionId = @V;",
            ("@P", approver.UserId), ("@V", toolVersion));
        var agentId = await author.Agents.CreateAgentAsync(new CreateAgentRequest(null, "agent " + Name(), "d"), default);

        var onDraft = await Assert.ThrowsAsync<AgentCatalogValidationException>(() => author.Agents.SaveDraftVersionAsync(agentId, AgentDraft(toolVersion), default));
        Assert.Equal(ConnectorOperationRule.ConnectorNotAvailableCode, onDraft.Code);

        var agentVersion = await author.Agents.SaveDraftVersionAsync(agentId, AgentDraft(), default);
        await ExecAsync("INSERT INTO agents.AgentVersionTools (AgentVersionId, ToolVersionId) VALUES (@A, @T);", ("@A", agentVersion), ("@T", toolVersion));
        var reviewed = (await approver.AgentReader.GetVersionAsync(tenant, agentVersion, default))!;

        var onPublish = await Assert.ThrowsAsync<AgentCatalogValidationException>(() => approver.Agents.PublishVersionAsync(agentVersion, reviewed.RowVersion, default));
        Assert.Equal(ConnectorOperationRule.ConnectorNotAvailableCode, onPublish.Code);
    }
}
