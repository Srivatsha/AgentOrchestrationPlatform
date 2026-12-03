// File: CatalogPorts.cs
// The ports the catalog's services depend on and a host or Infrastructure supplies:
//   * IAgentCatalogStore / IToolCatalogStore: persistence. Every method takes the tenant explicitly and
//     filters by it in SQL, so a foreign record is indistinguishable from a missing one.
//   * ICallerContextAccessor: who is calling (host-populated once per request, like the Tier 4 services).
//   * IPermissionChecker: a local mirror of the platform's single permission seam (spec section 18),
//     bridged to the canonical implementation in the Gateway composition root, the same documented
//     pattern the Projects, Queues and Assets services use.
//   * IProjectValidator: tenant-scoped project existence, bridged to IProjectReader.
// Publish takes a validate callback that the store runs INSIDE its transaction, on the row it just
// locked, so the content that was validated is exactly the content that gets published.

using AgentPlatform.AgentCatalog.Application.Models;

namespace AgentPlatform.AgentCatalog.Application.Interfaces;

/// <summary>Persistence for agents and their versions.</summary>
public interface IAgentCatalogStore
{
    /// <summary>Finds one version in the tenant, or null.</summary>
    Task<AgentVersionDefinition?> FindVersionAsync(Guid tenantId, Guid agentVersionId, CancellationToken cancellationToken);

    /// <summary>Lists non-archived agents (see IAgentCatalogReader.ListAsync).</summary>
    Task<IReadOnlyList<AgentSummary>> ListAsync(Guid tenantId, Guid? projectId, CancellationToken cancellationToken);

    /// <summary>One page of non-archived agents, cut in the query (count plus OFFSET/FETCH over the same filter, ordered by name).</summary>
    Task<CatalogPage<AgentSummary>> ListPageAsync(Guid tenantId, Guid? projectId, int page, int pageSize, CancellationToken cancellationToken);

    /// <summary>Finds one agent with its versions, or null.</summary>
    Task<AgentDetail?> FindAgentAsync(Guid tenantId, Guid agentId, CancellationToken cancellationToken);

    /// <summary>Inserts an agent and returns its id.</summary>
    Task<Guid> InsertAgentAsync(Guid tenantId, Guid ownerUserId, CreateAgentRequest request, CancellationToken cancellationToken);

    /// <summary>Updates or creates the agent's draft in one transaction holding a per-agent lock; sets AuthoredBy to the caller.
    /// Throws not-found, conflict (archived) or validation (a tool version outside the tenant or the agent's project).</summary>
    Task<Guid> SaveDraftAsync(Guid tenantId, Guid agentId, Guid authorUserId, AgentDraft draft, CancellationToken cancellationToken);

    /// <summary>Locks the draft, requires its row version to equal <paramref name="expectedRowVersion"/>, runs
    /// <paramref name="validate"/> over it and its tool versions, then marks it Published by
    /// <paramref name="publisherUserId"/>. Throws not-found, or conflict when the version is not a draft or the row version
    /// no longer matches (nothing is changed).</summary>
    Task PublishAsync(
        Guid tenantId,
        Guid agentVersionId,
        Guid publisherUserId,
        byte[] expectedRowVersion,
        Action<AgentVersionDefinition, IReadOnlyList<ToolVersionDefinition>> validate,
        CancellationToken cancellationToken);

    /// <summary>Sets ArchivedAt if unset. Throws not-found.</summary>
    Task ArchiveAsync(Guid tenantId, Guid agentId, CancellationToken cancellationToken);

    /// <summary>Records the tools a template use intended for the agent (agents.AgentTemplateTools); a tool already recorded is skipped.
    /// Only tools of the same tenant are written. Throws not-found for a missing or other-tenant agent.</summary>
    Task AddTemplateToolsAsync(Guid tenantId, Guid agentId, IReadOnlyCollection<Guid> toolIds, CancellationToken cancellationToken);

    /// <summary>The agent's intended (non-archived) tools with the status of each tool's newest version; empty when none or when the agent is not the tenant's.</summary>
    Task<IReadOnlyList<IntendedTool>> FindIntendedToolsAsync(Guid tenantId, Guid agentId, CancellationToken cancellationToken);

    /// <summary>Renames an agent and/or changes its description under a row lock, in the tenant. A null <paramref name="name"/> or
    /// <paramref name="description"/> keeps the stored value; an empty description clears it. Nothing is written when nothing differs.
    /// Throws not-found (missing or another tenant's) or conflict (archived). The id, project, owner and versions never change.</summary>
    Task UpdateAgentAsync(Guid tenantId, Guid agentId, string? name, string? description, CancellationToken cancellationToken);

    /// <summary>Pins a delegate version to a DRAFT version under the agent lock (build-agents-as-tools). Idempotent; sets AuthoredBy to the caller and touches the row so its row version changes.
    /// Throws not-found (missing or other tenant's version), conflict (archived agent, or the version is not a Draft) or validation (SQL refused the pin).</summary>
    Task AddDelegateAsync(Guid tenantId, Guid agentVersionId, Guid delegateVersionId, Guid authorUserId, CancellationToken cancellationToken);

    /// <summary>Removes a delegate pin from a DRAFT version under the agent lock. Idempotent; sets AuthoredBy and touches the row. Same exceptions as <see cref="AddDelegateAsync"/>.</summary>
    Task RemoveDelegateAsync(Guid tenantId, Guid agentVersionId, Guid delegateVersionId, Guid authorUserId, CancellationToken cancellationToken);
}

/// <summary>Persistence for tools and their versions.</summary>
public interface IToolCatalogStore
{
    /// <summary>Returns the requested tool versions that exist in the tenant.</summary>
    Task<IReadOnlyList<ToolVersionDefinition>> GetVersionsAsync(Guid tenantId, IReadOnlyCollection<Guid> toolVersionIds, CancellationToken cancellationToken);

    /// <summary>Lists non-archived tools, or every tool including archived ones when <paramref name="includeArchived"/> is true.</summary>
    Task<IReadOnlyList<ToolSummary>> ListAsync(Guid tenantId, Guid? projectId, bool includeArchived, CancellationToken cancellationToken);

    /// <summary>One page of tools, cut in the query (count plus OFFSET/FETCH over the same filter, ordered by name).</summary>
    Task<CatalogPage<ToolSummary>> ListPageAsync(Guid tenantId, Guid? projectId, bool includeArchived, int page, int pageSize, CancellationToken cancellationToken);

    /// <summary>Agent versions of the tenant that pin any version of the tool.</summary>
    Task<IReadOnlyList<AgentToolPinUsage>> FindAgentVersionsPinningToolAsync(Guid tenantId, Guid toolId, CancellationToken cancellationToken);

    /// <summary>Clears the tool's ArchivedAt (idempotent). Throws not-found for a missing or other-tenant tool.</summary>
    Task UnarchiveAsync(Guid tenantId, Guid toolId, CancellationToken cancellationToken);

    /// <summary>Finds one tool with its versions, or null.</summary>
    Task<ToolDetail?> FindToolAsync(Guid tenantId, Guid toolId, CancellationToken cancellationToken);

    /// <summary>Inserts a tool; a taken name throws conflict.</summary>
    Task<Guid> InsertToolAsync(Guid tenantId, CreateToolRequest request, CancellationToken cancellationToken);

    /// <summary>Sets the tool's ArchivedAt if unset (idempotent). Throws not-found for a missing or other-tenant tool.</summary>
    Task ArchiveAsync(Guid tenantId, Guid toolId, CancellationToken cancellationToken);

    /// <summary>Updates or creates the tool's draft; throws not-found, conflict (archived) or validation (unregistered connector type).</summary>
    Task<Guid> SaveDraftAsync(Guid tenantId, Guid toolId, Guid authorUserId, ToolDraft draft, CancellationToken cancellationToken);

    /// <summary>Locks the draft, requires its row version to equal <paramref name="expectedRowVersion"/>, runs
    /// <paramref name="validate"/>, then captures the tool's name and description and marks it Published. Throws not-found,
    /// or conflict when not a draft or the row version no longer matches (nothing is changed).</summary>
    Task PublishAsync(
        Guid tenantId,
        Guid toolVersionId,
        Guid publisherUserId,
        byte[] expectedRowVersion,
        Action<ToolVersionDefinition> validate,
        CancellationToken cancellationToken);
}

/// <summary>Persistence for a tenant's tool-call maximum (agents.TenantAgentSettings; no row means the platform defaults).</summary>
public interface ITenantAgentSettingsStore
{
    /// <summary>Finds the tenant's row, or null when the tenant never set a maximum.</summary>
    Task<TenantAgentSettingsRow?> FindAsync(Guid tenantId, CancellationToken cancellationToken);

    /// <summary>Inserts or replaces the tenant's row, recording who changed it.</summary>
    Task UpsertAsync(Guid tenantId, AgentToolCallLimits limits, Guid actorUserId, CancellationToken cancellationToken, int? toolResultWindow = null);

    /// <summary>Sets only the tenant's delegation depth limit (build-agents-as-tools). Updates the row when there is one (leaving the tool-call maximums alone); otherwise inserts a row holding
    /// <paramref name="defaultsForNewRow"/> for the maximums and the given depth.</summary>
    Task UpsertDelegationDepthAsync(Guid tenantId, int maxDelegationDepth, AgentToolCallLimits defaultsForNewRow, Guid actorUserId, CancellationToken cancellationToken);
}

/// <summary>Who is calling. Populated once per request by the host, after authentication.</summary>
public interface ICallerContextAccessor
{
    /// <summary>The validated caller's user id; throws if the host has not populated it.</summary>
    Guid CurrentUserId { get; }
}

/// <summary>The platform's permission seam (spec section 18), mirrored locally and bridged by the host.</summary>
public interface IPermissionChecker
{
    /// <summary>True when the user holds the permission in the tenant; false (never throws) for unknown combinations.</summary>
    Task<bool> HasPermissionAsync(Guid tenantId, Guid userId, string permissionCode);
}

/// <summary>Tenant-scoped project existence, bridged by the host to IProjectReader.</summary>
public interface IProjectValidator
{
    /// <summary>True only when the project exists in the ambient tenant; false for a missing or foreign id.</summary>
    Task<bool> ProjectExistsAsync(Guid projectId);
}
