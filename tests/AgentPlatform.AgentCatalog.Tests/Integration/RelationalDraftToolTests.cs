// File: RelationalDraftToolTests.cs
// Proofs that a tool can be authored over a SQL Server (Relational) wizard connection through the Agent Catalog's own path (build-connection-wizard part B, revision cycle 2): the tool store
// re-validates the pinned definition version with the engine-aware validator and the registered engines (not HTTP only), derives the model's input schema from the Relational declaration,
// writes the same connector shape every definition-backed tool has (HttpApi + 'definition', dispatched by the pinned version's engine), and the normal tool maker-checker publishes it.
//   * RelationalDraftToolTests: draft tools over an approved SQL Server connection, a second person publishes, an unregistered engine is refused, fixed parameters are refused.
//   * RelationalToolSchemaDeriverTests: the schema of an approved query, a read-table and a describe-schema operation (pure).
// The registered engines are a fixed stand-in so a Runner that registered the engine in a shared test database cannot change an outcome.

using System.Text.Json;
using AgentPlatform.AgentCatalog.Application.Connectors;
using AgentPlatform.AgentCatalog.Application.Connectors.Wizard;
using AgentPlatform.AgentCatalog.Application.Models;
using AgentPlatform.AgentCatalog.Domain.Enums;
using AgentPlatform.AgentCatalog.Domain.Exceptions;
using AgentPlatform.AgentCatalog.Infrastructure.Persistence;
using AgentPlatform.RelationalEngine.Application.Manifests;
using AgentPlatform.RelationalEngine.Application.Validation;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using static AgentPlatform.AgentCatalog.Tests.Integration.CatalogTestSupport;
using static AgentPlatform.AgentCatalog.Tests.Integration.ConnectionWizardSupport;

namespace AgentPlatform.AgentCatalog.Tests.Integration;

/// <summary>Draft and published tools over a SQL Server wizard connection.</summary>
public sealed class RelationalDraftToolTests : SettingsTenantTests
{
    private static ConnectionDraftToolService ServiceFor(Actor toolActor, Guid tenantId, Guid userId) =>
        new(new SqlConnectionStore(ConnectionString), new SqlConnectorDefinitionStore(ConnectionString), toolActor.Tools,
            GuardFor(tenantId, userId, ConnectionWizardSupport.MakerCodes), NullLogger<ConnectionDraftToolService>.Instance);

    private static async Task<(Guid TenantId, RelActor Maker, RelActor Checker, WizardSaveResult Saved)> ApprovedSqlServerAsync()
    {
        await ConnectorFrameworkSupport.EnsureDefinitionOperationAsync();
        var (tenant, maker, checker) = await RelationalWizardSupport.NewTenantAsync(HeldTenant);
        var saved = await maker.Wizard.SaveDraftAsync(RelationalWizardSupport.Save(), default);
        var job = await maker.Relational.RequestJobAsync(saved.ConnectionId, "discover", default);
        await RelationalWizardSupport.CompleteIntrospectionAsync(job.JobId);
        await maker.Wizard.SaveDraftAsync(
            RelationalWizardSupport.Save(connectionId: saved.ConnectionId, name: FixedTestData.UniqueName("tools"), selection: new RelationalDiscoverySelection(job.JobId, new[] { "read_orders", "read_vendors" })), default);
        var submission = await maker.Approvals.SubmitAsync(saved.ConnectionId, default);
        var view = await checker.Approvals.GetAsync(submission.SubmissionId, default);
        await checker.Approvals.ApproveAsync(submission.SubmissionId, view.RevisionRowVersion, new ApprovalEcho(view.ManifestSha256, view.RevisionSha256), default);
        return (tenant, maker, checker, saved);
    }

    /// <summary>Draft tools are created for the read operations of an approved SQL Server connection: pinned to the Published Relational version and the connection, HttpApi + 'definition', read-only, credential pair copied, schema derived from the declaration; a second person publishes one.</summary>
    [Fact]
    public async Task ApprovedSqlServerConnection_DraftToolsAreCreated_AndASecondPersonPublishes()
    {
        var (tenant, maker, _, saved) = await ApprovedSqlServerAsync();
        var engines = new FixedEngines(true);
        var makerTools = ActAs(tenant, maker.UserId, ConnectionWizardSupport.MakerCodes, engines: engines);

        var tools = await ServiceFor(makerTools, tenant, maker.UserId).GenerateAsync(saved.ConnectionId, new DraftToolsRequest(null, null), default);

        Assert.Equal(new[] { "read_orders", "read_vendors" }, tools.Select(t => t.OperationKey).OrderBy(k => k).ToArray());
        var orders = tools.Single(t => t.OperationKey == "read_orders");
        var version = (await makerTools.ToolReader.GetVersionsAsync(tenant, new[] { orders.ToolVersionId }, default)).Single();
        Assert.Equal((ToolSideEffect.ReadOnly, true, "Draft", "HttpApi", "definition"), (version.SideEffect, version.IsDefinitionBacked, version.Status.ToString(), version.ConnectorType, version.ConnectorOperationKey));
        Assert.Equal((saved.ConnectionId, "read_orders", "Relational", "db-read"), (version.ConnectionId, version.DefinitionOperationKey, version.CredentialTargetType, version.CredentialScopeName));
        Assert.Equal("Relational", await TextAsync("SELECT d.EngineType FROM connectors.ConnectorDefinitionVersions v INNER JOIN connectors.ConnectorDefinitions d ON d.DefinitionId = v.DefinitionId WHERE v.DefinitionVersionId = @V;", ("@V", version.ConnectorDefinitionVersionId)));

        using var schema = JsonDocument.Parse(version.InputSchemaJson);
        Assert.False(schema.RootElement.GetProperty("additionalProperties").GetBoolean());
        var properties = schema.RootElement.GetProperty("properties");
        Assert.Equal(new[] { "columns", "filters", "limit", "offset", "orderBy" }, properties.EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray());
        Assert.Equal(new[] { "OrderId", "Supplier" }, properties.GetProperty("columns").GetProperty("items").GetProperty("enum").EnumerateArray().Select(e => e.GetString()!).ToArray());

        var checkerTools = ActAs(tenant, UserFor(tenant, 6), ConnectionWizardSupport.CheckerCodes, engines: engines);
        await checkerTools.Tools.PublishVersionAsync(version.ToolVersionId, version.RowVersion, default);
        Assert.Equal("Published", (await checkerTools.ToolReader.GetVersionsAsync(tenant, new[] { version.ToolVersionId }, default)).Single().Status.ToString());
    }

    /// <summary>When the Relational engine is not registered, pinning a Relational definition is refused with DEFINITION_INVALID and no tool version is written (the pin is validated against the real registered engines).</summary>
    [Fact]
    public async Task EngineNotRegistered_PinRefused()
    {
        var (tenant, maker, _, saved) = await ApprovedSqlServerAsync();
        var makerTools = ActAs(tenant, maker.UserId, ConnectionWizardSupport.MakerCodes, engines: new FixedEngines(false));

        var refused = await Assert.ThrowsAsync<AgentCatalogValidationException>(
            () => ServiceFor(makerTools, tenant, maker.UserId).GenerateAsync(saved.ConnectionId, new DraftToolsRequest(null, new[] { "read_orders" }), default));

        Assert.Equal("DEFINITION_INVALID", refused.Code);
        Assert.Equal(0, long.Parse(await TextAsync("SELECT COUNT(*) FROM agents.ToolVersions tv INNER JOIN agents.Tools t ON t.ToolId = tv.ToolId WHERE t.TenantId = @T AND tv.ConnectionId = @C;", ("@T", tenant), ("@C", saved.ConnectionId)) ?? "-1"));
    }

    /// <summary>A tool over a Relational operation takes no fixed parameters (the engine binds only the model's arguments against the declaration): FIXED_PARAMETERS_INVALID.</summary>
    [Fact]
    public async Task FixedParameters_Refused()
    {
        var (tenant, maker, _, saved) = await ApprovedSqlServerAsync();
        var makerTools = ActAs(tenant, maker.UserId, ConnectionWizardSupport.MakerCodes, engines: new FixedEngines(true));
        var toolId = await makerTools.Tools.CreateToolAsync(new CreateToolRequest(null, FixedTestData.UniqueName("fixed"), "d"), default);
        var published = (await new SqlConnectionStore(ConnectionString).FindAsync(tenant, saved.ConnectionId, default))!;
        var definition = await new SqlConnectorDefinitionStore(ConnectionString).FindAsync(tenant, published.Connection.DefinitionId, default);
        var pin = new DefinitionPin(definition!.Definition.LatestPublishedVersionId!.Value, saved.ConnectionId, "read_orders", null, "{\"x\":1}");

        var refused = await Assert.ThrowsAsync<AgentCatalogValidationException>(
            () => makerTools.Tools.SaveDraftVersionAsync(toolId, new ToolDraft("HttpApi", "{}", "{}", ToolSideEffect.ReadOnly, null, null, null, pin), default));

        Assert.Equal("FIXED_PARAMETERS_INVALID", refused.Code);
    }
}

/// <summary>The schema a model sees for each relational operation kind.</summary>
public sealed class RelationalToolSchemaDeriverTests
{
    private const string Manifest = """
        {"manifestVersion":1,"engine":"Relational","provider":"SqlServer","version":"1.0.0","display":{"name":"Lab","description":"d"},"auth":{"type":"databaseLogin"},
         "operations":[
          {"key":"get_po","displayName":"Get","description":"d","kind":"approvedQuery","sql":"SELECT PoNumber FROM dbo.PurchaseOrders WHERE PoNumber = @po AND Created >= @since",
           "parameters":[{"name":"po","type":"string","required":true,"maxLength":40},{"name":"since","type":"date","required":false}],"columns":[{"name":"PoNumber","type":"varchar"}]},
          {"key":"read_orders","displayName":"R","description":"d","kind":"readTable","object":{"schema":"dbo","name":"Orders"},"columns":[{"name":"OrderId","type":"int"}],"keyColumns":["OrderId"],"limit":50},
          {"key":"describe","displayName":"D","description":"d","kind":"describeSchema","objects":[{"schema":"dbo","name":"Orders"}]}]}
        """;

    private static RelationalOperationSpec Operation(string key)
    {
        var parsed = RelationalManifestParser.Parse(Manifest, new HashSet<string> { "SqlServer" }, new AllowListStatementValidator());
        Assert.True(parsed.IsValid, string.Join(";", parsed.Errors.Select(e => e.Code + e.Path)));
        return parsed.Manifest!.Operations.Single(o => o.Key == key);
    }

    /// <summary>An approved query: one property per declared parameter (date as a formatted string), the required ones listed, closed.</summary>
    [Fact]
    public void ApprovedQuery_ParametersBecomeProperties()
    {
        using var schema = JsonDocument.Parse(RelationalToolSchemaDeriver.Derive(Operation("get_po")));
        var root = schema.RootElement;

        Assert.False(root.GetProperty("additionalProperties").GetBoolean());
        Assert.Equal(40, root.GetProperty("properties").GetProperty("po").GetProperty("maxLength").GetInt32());
        Assert.Equal("date", root.GetProperty("properties").GetProperty("since").GetProperty("format").GetString());
        Assert.Equal(new[] { "po" }, root.GetProperty("required").EnumerateArray().Select(e => e.GetString()!).ToArray());
    }

    /// <summary>A read table: the engine's fixed argument set, the limit capped by the operation's own limit.</summary>
    [Fact]
    public void ReadTable_FixedArgumentSet_WithOperationLimit()
    {
        using var schema = JsonDocument.Parse(RelationalToolSchemaDeriver.Derive(Operation("read_orders")));

        Assert.Equal(50, schema.RootElement.GetProperty("properties").GetProperty("limit").GetProperty("maximum").GetInt32());
        Assert.Empty(schema.RootElement.GetProperty("required").EnumerateArray());
    }

    /// <summary>A describe-schema operation takes no arguments.</summary>
    [Fact]
    public void DescribeSchema_TakesNoArguments()
    {
        using var schema = JsonDocument.Parse(RelationalToolSchemaDeriver.Derive(Operation("describe")));

        Assert.Empty(schema.RootElement.GetProperty("properties").EnumerateObject());
    }
}
