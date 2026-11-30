// File: RegistryPromotionKit.cs
// Builds the REAL Workflow Registry services (draft store, promotion service, version catalog with its
// promotion check) against the real database for one tenant, so the agent.invoke tests can promote a
// graph exactly the way the Registry does and read the same check the Promote panel reads. Only the
// ambient seams are fixed: the tenant accessor and the maker-checker policy (always required).

namespace AgentPlatform.AgentRunner.Tests.TestSupport;

using AgentPlatform.MultiTenancy.Application.Interfaces;
using AgentPlatform.MultiTenancy.Domain.ValueObjects;
using AgentPlatform.MultiTenancy.Infrastructure.Persistence;
using AgentPlatform.WorkflowRegistry.Application.Interfaces;
using AgentPlatform.WorkflowRegistry.Application.Models;
using AgentPlatform.WorkflowRegistry.Application.Validation;
using AgentPlatform.WorkflowRegistry.Domain.Entities;
using AgentPlatform.WorkflowRegistry.Domain.Enums;
using AgentPlatform.WorkflowRegistry.Domain.ValueObjects;
using AgentPlatform.WorkflowRegistry.Infrastructure.Events;
using AgentPlatform.WorkflowRegistry.Infrastructure.Persistence;
using AgentPlatform.WorkflowRegistry.Infrastructure.Persistence.Records;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

/// <summary>Real Workflow Registry services over the test database, for one tenant.</summary>
public sealed class RegistryPromotionKit : IAsyncDisposable
{
    private readonly WorkflowRegistryDbContext _db;
    private readonly Guid _tenantId;
    private readonly EfWorkflowDefinitionStore _store;
    private readonly SqlTestSupport.RowSet _rows;

    /// <summary>A tenant accessor fixed to one tenant.</summary>
    private sealed class FixedTenant : ITenantContextAccessor
    {
        /// <summary>Creates the accessor.</summary>
        /// <param name="tenantId">The tenant every call acts in.</param>
        public FixedTenant(Guid tenantId) => Current = new TenantId(tenantId);

        /// <summary>The fixed tenant.</summary>
        public TenantId Current { get; }
    }

    /// <summary>A policy provider that always requires maker-checker.</summary>
    private sealed class AlwaysMakerChecker : IPromotionPolicyProvider
    {
        /// <summary>Always requires maker-checker.</summary>
        /// <param name="tenantId">The tenant (unused).</param>
        /// <param name="environmentCode">The environment (unused).</param>
        /// <param name="cancellationToken">Cancellation token (unused).</param>
        /// <returns>True.</returns>
        public Task<bool> IsMakerCheckerRequiredAsync(Guid tenantId, string environmentCode, CancellationToken cancellationToken = default) => Task.FromResult(true);
    }

    /// <summary>Creates the kit.</summary>
    /// <param name="tenantId">The tenant the Registry sees.</param>
    /// <param name="rows">The row set the workflows this kit creates are registered in (removed by id when it is disposed); null uses the process-wide set. A test in a locked serialized tenant passes the lock-holding set.</param>
    public RegistryPromotionKit(Guid tenantId, SqlTestSupport.RowSet? rows = null)
    {
        _tenantId = tenantId;
        _rows = rows ?? SqlTestSupport.RowSet.Ambient;
        var options = new DbContextOptionsBuilder<WorkflowRegistryDbContext>()
            .UseSqlServer(SqlTestSupport.ConnectionString)
            .UseTenantAwareModelCaching()
            .Options;
        _db = new WorkflowRegistryDbContext(options, new FixedTenant(tenantId));
        _store = new EfWorkflowDefinitionStore(_db, new DefaultGraphStructuralValidator(), TimeProvider.System);
    }

    /// <summary>Creates a workflow definition and saves a draft version with an agent.invoke node followed by an end node.</summary>
    /// <param name="authorId">The maker.</param>
    /// <param name="agentId">The pinned agent id.</param>
    /// <param name="agentVersionId">The pinned agent version id.</param>
    /// <param name="taskInput">The task text.</param>
    /// <returns>The workflow id and its draft version id.</returns>
    public Task<(Guid WorkflowId, Guid VersionId)> SaveAgentWorkflowAsync(Guid authorId, Guid agentId, Guid agentVersionId, string taskInput) =>
        SaveAgentWorkflowRawAsync(authorId, agentId.ToString(), agentVersionId.ToString(), taskInput);

    /// <summary>Same as <see cref="SaveAgentWorkflowAsync"/> but with the pin as raw text, to test refusal of values such as "latest".</summary>
    /// <param name="authorId">The maker.</param>
    /// <param name="agentId">The AgentId property text.</param>
    /// <param name="agentVersionId">The AgentVersionId property text.</param>
    /// <param name="taskInput">The task text.</param>
    /// <returns>The workflow id and its draft version id.</returns>
    public async Task<(Guid WorkflowId, Guid VersionId)> SaveAgentWorkflowRawAsync(Guid authorId, string agentId, string agentVersionId, string taskInput)
    {
        var workflowId = Guid.NewGuid();
        _rows.AddWorkflow(workflowId);
        _db.WorkflowDefinitions.Add(new WorkflowDefinitionRecord
        {
            WorkflowId = workflowId,
            TenantId = new TenantId(_tenantId),
            Name = FixedTestData.UniqueName("agent-flow"),
            CreatedBy = authorId,
            CreatedAt = DateTime.UtcNow
        });
        await _db.SaveChangesAsync();

        var graph = new WorkflowGraphDocument(
            "agent1",
            new[]
            {
                new GraphNode("agent1", "agent.invoke", "Agent", new Dictionary<string, string>
                {
                    ["AgentId"] = agentId,
                    ["AgentVersionId"] = agentVersionId,
                    ["TaskInput"] = taskInput
                }),
                new GraphNode("end", "terminal", "End", new Dictionary<string, string>())
            },
            new[] { new GraphEdge("e1", "agent1", "end", EdgeConditionType.Always) });
        var version = await _store.SaveDraftAsync(new WorkflowId(workflowId), graph, new UserId(authorId));
        return (workflowId, version.Value);
    }

    /// <summary>Creates a workflow definition and saves a draft version with any graph (agent contracts: a chain of agent and data.transform nodes).</summary>
    /// <param name="authorId">The maker.</param>
    /// <param name="startNodeId">The start node id.</param>
    /// <param name="nodes">The nodes: id, type and Properties bag.</param>
    /// <param name="edges">The edges as (from, to) pairs, all Always edges.</param>
    /// <returns>The workflow id and its draft version id.</returns>
    public async Task<(Guid WorkflowId, Guid VersionId)> SaveGraphWorkflowAsync(
        Guid authorId, string startNodeId, IReadOnlyList<(string Id, string Type, Dictionary<string, string> Properties)> nodes, IReadOnlyList<(string From, string To)> edges)
    {
        var workflowId = Guid.NewGuid();
        _rows.AddWorkflow(workflowId);
        _db.WorkflowDefinitions.Add(new WorkflowDefinitionRecord
        {
            WorkflowId = workflowId,
            TenantId = new TenantId(_tenantId),
            Name = FixedTestData.UniqueName("graph-flow"),
            CreatedBy = authorId,
            CreatedAt = DateTime.UtcNow
        });
        await _db.SaveChangesAsync();

        var graph = new WorkflowGraphDocument(
            startNodeId,
            nodes.Select(n => new GraphNode(n.Id, n.Type, n.Id, new Dictionary<string, string>(n.Properties))).ToArray(),
            edges.Select(e => new GraphEdge($"{e.From}-{e.To}", e.From, e.To, EdgeConditionType.Always)).ToArray());
        var version = await _store.SaveDraftAsync(new WorkflowId(workflowId), graph, new UserId(authorId));
        return (workflowId, version.Value);
    }

    /// <summary>Creates a workflow definition and saves a draft version with one toolkit.http node followed by an end node.</summary>
    /// <param name="authorId">The maker.</param>
    /// <param name="properties">The toolkit node's Properties bag.</param>
    /// <returns>The workflow id and its draft version id.</returns>
    public async Task<(Guid WorkflowId, Guid VersionId)> SaveToolkitWorkflowAsync(Guid authorId, Dictionary<string, string> properties)
    {
        var workflowId = Guid.NewGuid();
        _rows.AddWorkflow(workflowId);
        _db.WorkflowDefinitions.Add(new WorkflowDefinitionRecord
        {
            WorkflowId = workflowId,
            TenantId = new TenantId(_tenantId),
            Name = FixedTestData.UniqueName("toolkit-flow"),
            CreatedBy = authorId,
            CreatedAt = DateTime.UtcNow
        });
        await _db.SaveChangesAsync();

        var graph = new WorkflowGraphDocument(
            "tk1",
            new[]
            {
                new GraphNode("tk1", "toolkit.http", "Toolkit", new Dictionary<string, string>(properties)),
                new GraphNode("end", "terminal", "End", new Dictionary<string, string>())
            },
            new[] { new GraphEdge("e1", "tk1", "end", EdgeConditionType.Always) });
        var version = await _store.SaveDraftAsync(new WorkflowId(workflowId), graph, new UserId(authorId));
        return (workflowId, version.Value);
    }

    /// <summary>Creates a workflow definition (optionally in a project) and saves a draft version with one tool.run node followed by an end node.</summary>
    /// <param name="authorId">The maker.</param>
    /// <param name="properties">The tool.run node's Properties bag.</param>
    /// <param name="projectId">The workflow's project, or null for none.</param>
    /// <returns>The workflow id and its draft version id.</returns>
    public async Task<(Guid WorkflowId, Guid VersionId)> SaveToolRunWorkflowAsync(Guid authorId, Dictionary<string, string> properties, Guid? projectId = null)
    {
        var workflowId = Guid.NewGuid();
        _rows.AddWorkflow(workflowId);
        _db.WorkflowDefinitions.Add(new WorkflowDefinitionRecord
        {
            WorkflowId = workflowId,
            TenantId = new TenantId(_tenantId),
            Name = FixedTestData.UniqueName("toolrun-flow"),
            CreatedBy = authorId,
            CreatedAt = DateTime.UtcNow,
            ProjectId = projectId
        });
        await _db.SaveChangesAsync();

        var graph = new WorkflowGraphDocument(
            "run1",
            new[]
            {
                new GraphNode("run1", "tool.run", "Run tool", new Dictionary<string, string>(properties)),
                new GraphNode("end", "terminal", "End", new Dictionary<string, string>())
            },
            new[] { new GraphEdge("e1", "run1", "end", EdgeConditionType.Always) });
        var version = await _store.SaveDraftAsync(new WorkflowId(workflowId), graph, new UserId(authorId));
        return (workflowId, version.Value);
    }

    /// <summary>Reads the promotion check the Promote panel reads.</summary>
    /// <param name="workflowId">The workflow.</param>
    /// <param name="versionId">The version.</param>
    /// <returns>The check.</returns>
    public Task<PromotionCheck> GetCheckAsync(Guid workflowId, Guid versionId)
    {
        var catalog = new EfWorkflowVersionCatalog(_db, _store, new AlwaysMakerChecker(), new FixedTenant(_tenantId), AgentPinResolver.ForConnectionString(SqlTestSupport.ConnectionString));
        return catalog.GetPromotionCheckAsync(new WorkflowId(workflowId), new WorkflowVersionId(versionId));
    }

    /// <summary>Promotes a version to Dev through the real enforced path.</summary>
    /// <param name="versionId">The version.</param>
    /// <param name="approverId">The checker (a different user from the author).</param>
    /// <returns>A task that completes when promoted; throws when the gate refuses.</returns>
    public Task PromoteAsync(Guid versionId, Guid approverId)
    {
        var service = new EfPromotionService(
            _db, new AlwaysMakerChecker(), new FixedTenant(_tenantId),
            new LoggingDomainEventPublisher(NullLogger<LoggingDomainEventPublisher>.Instance), TimeProvider.System,
            AgentPinResolver.ForConnectionString(SqlTestSupport.ConnectionString));
        return service.PromoteAsync(new WorkflowVersionId(versionId), EnvironmentName.Dev, new UserId(approverId));
    }

    /// <summary>Lists the credential scopes declared for a version, as "TargetType/ScopeName".</summary>
    /// <param name="versionId">The version.</param>
    /// <returns>The declared scopes, sorted.</returns>
    public async Task<string[]> DeclaredScopesAsync(Guid versionId) =>
        (await _db.CredentialScopeDeclarations.AsNoTracking().Where(d => d.WorkflowVersionId == versionId)
            .Select(d => d.TargetType + "/" + d.ScopeName).ToListAsync()).OrderBy(s => s, StringComparer.Ordinal).ToArray();

    /// <inheritdoc/>
    public ValueTask DisposeAsync() => _db.DisposeAsync();
}
