// File: DelegateScopeDeclarationTests.cs
// Real SQL (OwnerTest) and the REAL Credential Broker scope reader: the credential scopes a workflow version declares at promotion include those of the agent versions its pinned agent may call
// (delegate pins, up to 3 levels) and of every declared capability's connection (its Active revision pair). Promotion check (the panel), the declaration rows and the Broker's own authorization
// check (EfCredentialScopeAuthorizationReader, the call PolicyEvaluatorService makes before it issues a lease) must agree: a callee's SQL capability on a connection with a login is ALLOWED for that
// workflow version, and a scope outside the pinned graph, or a version that declared nothing, is still DENIED. Fixed Test Main tenant and fixed Maker/Checker; every name carries the tst- prefix.
// The raw connectors.* rows these tests insert (definitions, connections, revisions) have no service to delete them; they rely on scripts/dev-cleanup-test-data.ps1 (tst- names, Test Main and Acme).

namespace AgentPlatform.AgentRunner.Tests.Integration;

using AgentPlatform.AgentCatalog.Application.Models;
using AgentPlatform.AgentRunner.Tests.TestSupport;
using AgentPlatform.CredentialBroker.Infrastructure.Persistence;
using AgentPlatform.CredentialBroker.Infrastructure.Persistence.Readers;
using Microsoft.EntityFrameworkCore;
using Xunit;
using static AgentPlatform.AgentRunner.Tests.TestSupport.AgentInvokeTestSupport;
using static AgentPlatform.AgentRunner.Tests.TestSupport.DefinitionRig;

/// <summary>Promotion declares delegate and capability scopes, and the Broker authorizes exactly those.</summary>
public sealed class DelegateScopeDeclarationTests
{
    private const string Schema = "{\"type\":\"object\",\"properties\":{\"answer\":{\"type\":\"string\"}}}";

    /// <summary>Inserts a Relational definition, a connection and its Active revision carrying the Relational / db-read pair (a scope on the platform list).</summary>
    /// <param name="world">The world (Test Main).</param>
    /// <returns>The connection id.</returns>
    /// <remarks>Steps: 1. Insert the definition and the connection with unique tst- names. 2. Insert the revision with the pair and make it Active.</remarks>
    private static async Task<Guid> AddSqlConnectionAsync(World world)
    {
        var definitionId = Guid.NewGuid();
        var connectionId = Guid.NewGuid();
        await ExecAsync("INSERT INTO connectors.ConnectorDefinitions (DefinitionId, TenantId, [Key], EngineType, Provider, DisplayName, IconKey, CreatedBy) VALUES (@D, @T, @K, N'Relational', N'SqlServer', N'Scope test', N'http', @U);",
            ("@D", definitionId), ("@T", world.TenantId), ("@K", FixedTestData.UniqueName("d")), ("@U", world.Author.UserId));
        await ExecAsync("INSERT INTO connectors.Connections (ConnectionId, TenantId, DefinitionId, Name, CreatedBy) VALUES (@C, @T, @D, @N, @U);",
            ("@C", connectionId), ("@T", world.TenantId), ("@D", definitionId), ("@N", FixedTestData.UniqueName("conn")), ("@U", world.Author.UserId));
        await InsertActiveRevisionAsync(world, connectionId, Guid.NewGuid(), 1, "https://db.example.test/", "Relational", "db-read", 1000, null);
        return connectionId;
    }

    /// <summary>Creates and publishes an agent version with both contract schemas, an optional SQL capability and optional delegate pins.</summary>
    /// <param name="world">The world.</param>
    /// <param name="connectionId">The connection of a read_table capability, or null for none.</param>
    /// <param name="delegates">The published versions it may call, or null.</param>
    /// <returns>The agent id and published version id.</returns>
    private static async Task<(Guid AgentId, Guid VersionId)> PublishAsync(World world, Guid? connectionId, params Guid[] delegates)
    {
        var agentId = await world.Author.Agents.CreateAgentAsync(new CreateAgentRequest(null, FixedTestData.UniqueName("agent"), "Scope test agent."), default);
        var draft = new AgentDraft(
            "You are a scope test agent.", null, 3, 8000, Array.Empty<Guid>(), null, null, Schema, Schema,
            Capabilities: connectionId is { } c ? new[] { new CapabilityDeclaration("sql", c, new[] { "read_table" }) } : null,
            DelegateVersionIds: delegates.Length == 0 ? null : delegates);
        var versionId = await world.Author.Agents.SaveDraftVersionAsync(agentId, draft, default);
        await PublishAgentVersionAsync(world, versionId);
        return (agentId, versionId);
    }

    /// <summary>Asks the real Broker reader whether a workflow version declared a scope.</summary>
    /// <param name="workflowVersionId">The promoted workflow version.</param>
    /// <param name="targetType">The scope's target type.</param>
    /// <param name="scopeName">The scope's name.</param>
    /// <returns>True when the Broker would authorize the scope for that version.</returns>
    private static async Task<bool> BrokerAuthorizesAsync(Guid workflowVersionId, string targetType, string scopeName)
    {
        var options = new DbContextOptionsBuilder<CredentialBrokerDbContext>().UseSqlServer(SqlTestSupport.ConnectionString).Options;
        await using var db = new CredentialBrokerDbContext(options);
        return await new EfCredentialScopeAuthorizationReader(db).IsScopeAuthorizedAsync(
            new AgentPlatform.CredentialBroker.Domain.ValueObjects.WorkflowVersionId(workflowVersionId),
            new AgentPlatform.CredentialBroker.Domain.ValueObjects.CredentialScope(targetType, scopeName));
    }

    /// <summary>A lead with no capabilities whose callee, and the callee's callee, hold a SQL capability: the panel lists the scope, promotion declares it, and the Broker allows it (and nothing outside the graph).</summary>
    [Fact]
    public async Task DelegateSqlCapability_IsListedDeclaredAndAuthorizedByTheBroker()
    {
        var world = await CreateWorldAsync();
        var connection = await AddSqlConnectionAsync(world);
        var leaf = await PublishAsync(world, connection);
        var mid = await PublishAsync(world, null, leaf.VersionId);
        var lead = await PublishAsync(world, null, mid.VersionId);
        await using var registry = new RegistryPromotionKit(world.TenantId, world.Held);
        var (workflowId, versionId) = await registry.SaveAgentWorkflowAsync(world.Author.UserId, lead.AgentId, lead.VersionId, "task");
        var (otherWorkflow, otherVersion) = await registry.SaveToolkitWorkflowAsync(world.Author.UserId, new Dictionary<string, string> { ["Url"] = "https://api.github.com/zen" });

        var check = await registry.GetCheckAsync(workflowId, versionId);
        Assert.Empty(check.Issues);
        Assert.Equal(new[] { "Relational/db-read" }, check.CredentialScopes.Select(s => s.TargetType + "/" + s.ScopeName).ToArray());

        await registry.PromoteAsync(versionId, world.Approver.UserId);
        Assert.Equal(new[] { "Relational/db-read" }, await registry.DeclaredScopesAsync(versionId));

        Assert.True(await BrokerAuthorizesAsync(versionId, "Relational", "db-read"));
        Assert.False(await BrokerAuthorizesAsync(versionId, "Relational", "db-write"));
        Assert.False(await BrokerAuthorizesAsync(versionId, "HttpApi", "invoke"));
        Assert.False(await BrokerAuthorizesAsync(otherVersion, "Relational", "db-read")); // another workflow version that declared nothing for it
    }

    /// <summary>The pinned agent's OWN capability connection is declared too (it was missed before), and an archived connection (no longer usable) adds nothing.</summary>
    [Fact]
    public async Task DirectCapability_IsDeclared_AndAnArchivedConnectionAddsNothing()
    {
        var world = await CreateWorldAsync();
        var connection = await AddSqlConnectionAsync(world);
        var direct = await PublishAsync(world, connection);
        await using var registry = new RegistryPromotionKit(world.TenantId, world.Held);
        var (workflowId, versionId) = await registry.SaveAgentWorkflowAsync(world.Author.UserId, direct.AgentId, direct.VersionId, "task");

        var before = await registry.GetCheckAsync(workflowId, versionId);
        Assert.Equal(new[] { "Relational/db-read" }, before.CredentialScopes.Select(s => s.TargetType + "/" + s.ScopeName).ToArray());

        await ExecAsync("UPDATE connectors.Connections SET ArchivedAt = SYSUTCDATETIME(), ArchivedBy = @U WHERE ConnectionId = @C;", ("@U", world.Approver.UserId), ("@C", connection));
        var after = await registry.GetCheckAsync(workflowId, versionId);

        Assert.Empty(after.CredentialScopes);

        await registry.PromoteAsync(versionId, world.Approver.UserId);
        Assert.Empty(await registry.DeclaredScopesAsync(versionId));
        Assert.False(await BrokerAuthorizesAsync(versionId, "Relational", "db-read"));
    }

    /// <summary>A capability naming Acme's connection can never reach a Test Main agent: the Catalog refuses it at save time, and the database trigger refuses a raw write of it (50346); so nothing from Acme is panel-listed, declared or authorized.</summary>
    [Fact]
    public async Task CapabilityOnAnotherTenantsConnection_IsRefusedAndAddsNothing()
    {
        var world = await CreateWorldAsync();
        var foreign = await CreateForeignWorldAsync();
        var foreignConnection = await AddSqlConnectionAsync(foreign);

        await Assert.ThrowsAsync<AgentPlatform.AgentCatalog.Domain.Exceptions.AgentCatalogValidationException>(() => PublishAsync(world, foreignConnection));

        var own = await AddSqlConnectionAsync(world);
        var draftAgent = await world.Author.Agents.CreateAgentAsync(new CreateAgentRequest(null, FixedTestData.UniqueName("agent"), "Scope test agent."), default);
        var draftVersion = await world.Author.Agents.SaveDraftVersionAsync(draftAgent, new AgentDraft(
            "You are a scope test agent.", null, 3, 8000, Array.Empty<Guid>(), null, null, Schema, Schema,
            Capabilities: new[] { new CapabilityDeclaration("sql", own, new[] { "read_table" }) }), default);
        var refusal = await Assert.ThrowsAnyAsync<Microsoft.Data.SqlClient.SqlException>(() =>
            ExecAsync("UPDATE agents.AgentVersionCapabilities SET ConnectionId = @C WHERE AgentVersionId = @V;", ("@C", foreignConnection), ("@V", draftVersion)));
        Assert.Equal(50346, refusal.Number);

        var agent = await PublishAsync(world, null);
        await using var registry = new RegistryPromotionKit(world.TenantId, world.Held);
        var (workflowId, versionId) = await registry.SaveAgentWorkflowAsync(world.Author.UserId, agent.AgentId, agent.VersionId, "task");
        Assert.Empty((await registry.GetCheckAsync(workflowId, versionId)).CredentialScopes);

        await registry.PromoteAsync(versionId, world.Approver.UserId);
        Assert.Empty(await registry.DeclaredScopesAsync(versionId));
        Assert.False(await BrokerAuthorizesAsync(versionId, "Relational", "db-read"));
    }
}
