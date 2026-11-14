// File: ToolConnectorOperationTests.cs
// Real-database tests (the real SqlToolCatalogStore, SqlAgentCatalogStore, ToolCatalogWriter, AgentCatalogWriter and
// CatalogValidation over the migrated test database) for tool versions that name a connector operation
// (build-connector-operations-catalog, migration 0044):
//   * a key the connector has is accepted and read back with its resolved catalog status;
//   * an unknown key, a malformed key, or a missing key on a connector with no default operation is a validation error;
//   * a Planned operation is refused with OPERATION_NOT_AVAILABLE at draft create, draft update, tool publish and agent publish;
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

    /// <summary>A key the connector does not have is a validation error without a machine code.</summary>
    [Theory]
    [InlineData("HttpApi", "no_such_operation")]
    [InlineData("BrowserAutomation", "no_such_operation")]
    [InlineData("Slack", "click")]
    public async Task UnknownKey_IsRejected_WithAClearValidationError(string connector, string key)
    {
        var (_, author, _) = await WorldAsync();
        var toolId = await NewToolAsync(author);

        var error = await Assert.ThrowsAsync<AgentCatalogValidationException>(() =>
            author.Tools.SaveDraftVersionAsync(toolId, ToolDraft(connector: connector) with { ConnectorOperationKey = key }, default));

        Assert.Null(error.Code);
        Assert.Contains($"'{key}' is not an operation of connector '{connector}'", error.Message);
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

    /// <summary>A connector with no default operation needs a key; saying nothing is a validation error, not a silent save.</summary>
    [Fact]
    public async Task NullKey_OnAConnectorWithNoDefault_IsRejected()
    {
        var (_, author, _) = await WorldAsync();
        var toolId = await NewToolAsync(author);

        var error = await Assert.ThrowsAsync<AgentCatalogValidationException>(() =>
            author.Tools.SaveDraftVersionAsync(toolId, ToolDraft(connector: "BrowserAutomation"), default));

        Assert.Contains("has no default operation", error.Message);
    }

    /// <summary>A Planned operation is refused with OPERATION_NOT_AVAILABLE when a draft is created and again when it is updated, and nothing is stored.</summary>
    [Theory]
    [InlineData("BrowserAutomation", "click")]
    [InlineData("BrowserAutomation", "inject_javascript")]
    [InlineData("Mainframe3270", "send_keys")]
    [InlineData("Slack", "post_message")]
    public async Task PlannedOperation_IsRefusedAtDraftCreate_AndDraftUpdate(string connector, string key)
    {
        var (_, author, _) = await WorldAsync();
        var toolId = await NewToolAsync(author);
        var planned = ToolDraft(connector: connector) with { ConnectorOperationKey = key };

        var onCreate = await Assert.ThrowsAsync<AgentCatalogValidationException>(() => author.Tools.SaveDraftVersionAsync(toolId, planned, default));
        Assert.Equal(ConnectorOperationRule.NotAvailableCode, onCreate.Code);
        Assert.Equal(0, await ScalarAsync("SELECT COUNT(*) FROM agents.ToolVersions WHERE ToolId = @T;", ("@T", toolId)));

        var versionId = await author.Tools.SaveDraftVersionAsync(toolId, ToolDraft() with { ConnectorOperationKey = "request" }, default);
        var onUpdate = await Assert.ThrowsAsync<AgentCatalogValidationException>(() => author.Tools.SaveDraftVersionAsync(toolId, planned, default));
        Assert.Equal(ConnectorOperationRule.NotAvailableCode, onUpdate.Code);
        Assert.Equal("HttpApi", (await ReadAsync(author, versionId)).ConnectorType);
    }

    /// <summary>Publishing refuses a draft whose operation is Planned, even though the row was changed behind the writer's back.</summary>
    [Fact]
    public async Task PlannedOperation_IsRefusedAtToolPublish_AndTheVersionStaysADraft()
    {
        var (_, author, approver) = await WorldAsync();
        var toolId = await NewToolAsync(author);
        var versionId = await author.Tools.SaveDraftVersionAsync(toolId, ToolDraft(), default);
        await ExecAsync(
            "UPDATE agents.ToolVersions SET ConnectorType = 'BrowserAutomation', ConnectorOperationKey = 'click' WHERE ToolVersionId = @V;", ("@V", versionId));
        var reviewed = await ReadAsync(approver, versionId);
        Assert.Equal("Planned", reviewed.OperationStatus);

        var error = await Assert.ThrowsAsync<AgentCatalogValidationException>(() => approver.Tools.PublishVersionAsync(versionId, reviewed.RowVersion, default));

        Assert.Equal(ConnectorOperationRule.NotAvailableCode, error.Code);
        Assert.Equal(Domain.Enums.DefinitionStatus.Draft, (await ReadAsync(author, versionId)).Status);
    }

    /// <summary>An agent draft cannot pin a Published tool version whose operation is Planned, and an agent draft that already pins one cannot be published.</summary>
    [Fact]
    public async Task PlannedOperation_IsRefusedAtAgentDraftSave_AndAgentPublish()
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
        Assert.Equal(ConnectorOperationRule.NotAvailableCode, onDraft.Code);

        var agentVersion = await author.Agents.SaveDraftVersionAsync(agentId, AgentDraft(), default);
        await ExecAsync("INSERT INTO agents.AgentVersionTools (AgentVersionId, ToolVersionId) VALUES (@A, @T);", ("@A", agentVersion), ("@T", toolVersion));
        var reviewed = (await approver.AgentReader.GetVersionAsync(tenant, agentVersion, default))!;

        var onPublish = await Assert.ThrowsAsync<AgentCatalogValidationException>(() => approver.Agents.PublishVersionAsync(agentVersion, reviewed.RowVersion, default));
        Assert.Equal(ConnectorOperationRule.NotAvailableCode, onPublish.Code);
    }
}
