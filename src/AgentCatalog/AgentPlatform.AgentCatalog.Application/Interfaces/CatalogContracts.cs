// File: CatalogContracts.cs
// The four public contracts from component-technical-specification.md section 21 (IAgentCatalogReader,
// IAgentCatalogWriter, IToolCatalogReader, IToolCatalogWriter), with the signatures kept exactly as
// the spec fixes them, plus two additive read methods (GetAgentAsync, GetToolAsync) that the Library
// needs; the additions leave every spec member untouched and are flagged in the completion report.
//
// ISP: the Runner depends only on the reader interfaces; authoring code depends on the writers.
// The writers have no tenant or user parameter: both come from the validated caller (ambient tenant
// and caller accessors), so a client can never name them.

using AgentPlatform.AgentCatalog.Application.Models;

namespace AgentPlatform.AgentCatalog.Application.Interfaces;

/// <summary>Read side of the agent catalog.</summary>
public interface IAgentCatalogReader
{
    /// <remarks>Returns null for a missing or other-tenant version. A published version's content
    /// never changes, so the Runner can read it safely inside a DTF activity. The result carries its
    /// Status: a caller that executes an agent must require Published. Archived agents' published
    /// versions are still returned, so workflows pinned to them keep running.</remarks>
    Task<AgentVersionDefinition?> GetVersionAsync(Guid tenantId, Guid agentVersionId, CancellationToken cancellationToken);

    /// <remarks>Non-archived agents of the tenant. With a project id: that project's agents plus the
    /// tenant-wide ones; with null: every agent of the tenant.</remarks>
    Task<IReadOnlyList<AgentSummary>> ListAsync(Guid tenantId, Guid? projectId, CancellationToken cancellationToken);

    /// <remarks>Addition beyond section 21 (build-console-pagination). One page of exactly the rows <see cref="ListAsync"/>
    /// would return, cut inside the data query, with the total across all pages. Ordered by name.</remarks>
    Task<CatalogPage<AgentSummary>> ListPageAsync(Guid tenantId, Guid? projectId, int page, int pageSize, CancellationToken cancellationToken);

    /// <remarks>Addition beyond section 21. One agent with all of its versions; null when missing or
    /// another tenant's. An archived agent is still returned here (by id), so its history stays readable.</remarks>
    Task<AgentDetail?> GetAgentAsync(Guid tenantId, Guid agentId, CancellationToken cancellationToken);
}

/// <summary>Write side of the agent catalog.</summary>
public interface IAgentCatalogWriter
{
    /// <summary>Creates an agent owned by the caller. Requires agents.manage.</summary>
    Task<Guid> CreateAgentAsync(CreateAgentRequest request, CancellationToken cancellationToken);

    /// <summary>Saves the agent's draft: updates the existing draft, or creates the next draft version
    /// when there is none (editing a published version never changes it). The caller becomes the draft's
    /// author. Requires agents.manage.</summary>
    Task<Guid> SaveDraftVersionAsync(Guid agentId, AgentDraft draft, CancellationToken cancellationToken);

    /// <param name="agentVersionId">The draft version to publish.</param>
    /// <param name="expectedRowVersion">The version's RowVersion token the reviewer saw (the If-Match value). Null or empty is
    /// refused as precondition required; a malformed token is a validation error; a token that no longer matches is a conflict
    /// and changes nothing. The token only adds a refusal: every other rule still runs.</param>
    /// <param name="cancellationToken">Cancels the publish.</param>
    /// <remarks>
    /// Steps:
    /// 1. Require agents.publish for the validated caller; parse the expected row version.
    /// 2. Under the store's lock, compare the expected row version with the draft's current one.
    /// 3. Validate limits, the model alias, and that every tool version is Published in this tenant.
    /// 4. Refuse when the caller authored the draft and any tool writes or needs a credential scope, and also when the
    ///    caller authored any pinned tool version that writes or needs a credential scope.
    /// 5. Set Published; the row's content is immutable from here.
    /// </remarks>
    /// <returns>The result: Warnings holds READ_AND_WRITE_TOOLS_COMBINED when the version pins a definition-backed tool and any Write tool (S4 / C45; non-blocking).</returns>
    Task<AgentPublishResult> PublishVersionAsync(Guid agentVersionId, string? expectedRowVersion, CancellationToken cancellationToken);

    /// <summary>Records the tools a template use intended for the agent, so publish can refuse to leave them out (build-starter-agents phase 2). Requires agents.manage.
    /// A tool already recorded is skipped; a tool of another tenant is never written.</summary>
    Task RecordTemplateToolsAsync(Guid agentId, IReadOnlyCollection<Guid> toolIds, CancellationToken cancellationToken);

    /// <summary>Archives an agent (idempotent). Requires agents.manage.</summary>
    Task ArchiveAgentAsync(Guid agentId, CancellationToken cancellationToken);

    /// <summary>Renames an agent and/or edits its description; the id, project, owner and versions never change. Requires agents.manage.
    /// A null name or description keeps the stored value; an empty description clears it; an update that changes nothing succeeds.
    /// Throws a validation error for a blank or over-long name, not-found for a missing or other tenant's agent, and conflict for an archived one.</summary>
    Task UpdateAgentAsync(Guid agentId, string? name, string? description, CancellationToken cancellationToken);
}

/// <summary>Read side of the tool catalog.</summary>
public interface IToolCatalogReader
{
    /// <remarks>Returns the requested tool versions that exist in the tenant; ids that are missing or
    /// another tenant's are simply absent from the result.</remarks>
    Task<IReadOnlyList<ToolVersionDefinition>> GetVersionsAsync(Guid tenantId, IReadOnlyCollection<Guid> toolVersionIds, CancellationToken cancellationToken);

    /// <remarks>Non-archived tools of the tenant; project filtering as in IAgentCatalogReader.ListAsync.</remarks>
    Task<IReadOnlyList<ToolSummary>> ListAsync(Guid tenantId, Guid? projectId, CancellationToken cancellationToken);

    /// <remarks>Addition beyond section 21. One tool with all of its versions; null when missing or
    /// another tenant's.</remarks>
    Task<ToolDetail?> GetToolAsync(Guid tenantId, Guid toolId, CancellationToken cancellationToken);

    /// <remarks>Addition beyond section 21 (Agent Hub). With <paramref name="includeArchived"/> false this is exactly
    /// <see cref="ListAsync(Guid, Guid?, CancellationToken)"/>; true also returns archived tools. The CALLER of this
    /// method decides who may ask for archived tools (the controller requires tools.archive).</remarks>
    Task<IReadOnlyList<ToolSummary>> ListAsync(Guid tenantId, Guid? projectId, bool includeArchived, CancellationToken cancellationToken);

    /// <remarks>Addition beyond section 21 (build-console-pagination). One page of exactly the rows the includeArchived overload
    /// of ListAsync would return, cut inside the data query, with the total across all pages. Ordered by name.</remarks>
    Task<CatalogPage<ToolSummary>> ListPageAsync(Guid tenantId, Guid? projectId, bool includeArchived, int page, int pageSize, CancellationToken cancellationToken);

    /// <remarks>Addition beyond section 21 (Agent Hub). The agent versions, in the tenant, that pin any version of the
    /// tool; empty when the tool is missing or another tenant's. Callers decide whether the tool exists first.</remarks>
    Task<IReadOnlyList<AgentToolPinUsage>> FindAgentVersionsPinningToolAsync(Guid tenantId, Guid toolId, CancellationToken cancellationToken);
}

/// <summary>Finds the workflow versions that pin given agent versions (the Agent Hub "where used" for an agent).
/// Implemented next to the Workflow Registry's data; the catalog never reads registry tables itself.</summary>
public interface IAgentUsageReader
{
    /// <summary>Workflow versions of the tenant whose agent.invoke nodes pin any of the given agent versions.</summary>
    /// <param name="tenantId">The caller's tenant (from the validated token).</param>
    /// <param name="agentVersionIds">The agent versions to look for.</param>
    /// <param name="visibleProjectIds">The projects the caller may reach, or null for unrestricted (a tenant Admin). Workflows with no
    /// project are always included. Applied in the query so the result cap counts only rows the caller may see; the caller should
    /// still check each row (defence in depth).</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>One row per (workflow version, pinned agent version), capped AFTER the pin is confirmed and the project filter applied,
    /// with Truncated set when more may exist.</returns>
    Task<WorkflowPinUsageResult> FindWorkflowVersionsPinningAsync(
        Guid tenantId, IReadOnlyCollection<Guid> agentVersionIds, IReadOnlyCollection<Guid>? visibleProjectIds, CancellationToken cancellationToken);
}

/// <summary>Write side of the tool catalog. Create and save draft require tools.manage; publish requires tools.publish.</summary>
public interface IToolCatalogWriter
{
    /// <summary>Creates a tool. A taken name in the tenant is a conflict.</summary>
    Task<Guid> CreateToolAsync(CreateToolRequest request, CancellationToken cancellationToken);

    /// <summary>Saves the tool's draft, as for agents. The connector type must be registered.</summary>
    Task<Guid> SaveDraftVersionAsync(Guid toolId, ToolDraft draft, CancellationToken cancellationToken);

    /// <param name="toolVersionId">The draft tool version to publish.</param>
    /// <param name="expectedRowVersion">The version's RowVersion token the reviewer saw (the If-Match value); see
    /// <see cref="IAgentCatalogWriter.PublishVersionAsync"/> for how null, malformed and stale values are treated.</param>
    /// <param name="cancellationToken">Cancels the publish.</param>
    /// <remarks>
    /// Steps:
    /// 1. Require tools.publish (tools.manage alone no longer publishes); parse the expected row version.
    /// 2. Under the store's lock, compare the expected row version with the draft's current one.
    /// 3. Re-validate the content; refuse when the caller authored the version and it writes or has a credential scope.
    /// 4. Capture the tool's name and description onto the version and set Published; both are immutable from here.
    /// </remarks>
    Task PublishVersionAsync(Guid toolVersionId, string? expectedRowVersion, CancellationToken cancellationToken);

    /// <summary>Archives a tool (idempotent); requires tools.archive (Admin only; it was tools.manage until 2026-11-13). Amended 2026-11-12 (build-agent-tool-calling).</summary>
    /// <param name="toolId">The tool to archive; a missing or other-tenant tool is not found.</param>
    /// <param name="cancellationToken">Cancels the archive.</param>
    /// <remarks>
    /// An archived tool disappears from lists and can no longer be added to an agent draft. An agent version that already
    /// pins one of its versions is refused at publish, at promotion and at run time (the run fails before any model call
    /// with a clear reason); nothing is deleted.
    /// </remarks>
    Task ArchiveToolAsync(Guid toolId, CancellationToken cancellationToken);

    /// <summary>Restores an archived tool (idempotent); requires tools.archive (Admin only). Added 2026-11-13 (build-library-console).</summary>
    /// <param name="toolId">The tool to restore; a missing or other-tenant tool is not found.</param>
    /// <param name="cancellationToken">Cancels the unarchive.</param>
    /// <remarks>Clears ArchivedAt and nothing else, so agent versions pinning the tool run, promote and publish again.</remarks>
    Task UnarchiveToolAsync(Guid toolId, CancellationToken cancellationToken);
}

/// <summary>Reads and changes a tenant's tool-call maximum (amended 2026-11-12, build-agent-tool-calling).</summary>
public interface ITenantAgentSettingsService
{
    /// <summary>Reads the tenant's maximum; with no row it is the configured platform default.</summary>
    /// <param name="tenantId">The tenant (from the validated token or the run).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The effective maximum and where it came from.</returns>
    Task<AgentToolCallSettings> GetAsync(Guid tenantId, CancellationToken cancellationToken);

    /// <summary>Sets the tenant's maximum. Lowering it never edits an existing version; the Runner enforces the lower of the two.</summary>
    /// <param name="tenantId">The tenant (from the validated token).</param>
    /// <param name="maxToolCallsPerResponse">1 to 64.</param>
    /// <param name="maxToolCallsPerNode">1 to 1000, at least the per-response value.</param>
    /// <param name="actorUserId">The authenticated user making the change.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <param name="toolResultWindow">Optional tenant default for how many newest tool results a run keeps in full (0 to 50; 0 keeps all); null stores the platform default.</param>
    /// <returns>The stored settings.</returns>
    /// <exception cref="AgentPlatform.AgentCatalog.Domain.Exceptions.AgentCatalogValidationException">When a value is out of range or the order is wrong.</exception>
    Task<AgentToolCallSettings> SetAsync(Guid tenantId, int maxToolCallsPerResponse, int maxToolCallsPerNode, Guid actorUserId, CancellationToken cancellationToken, int? toolResultWindow = null);
}

/// <summary>Sets a tenant's delegation depth limit (build-agents-as-tools). Reading it is <see cref="ITenantAgentSettingsService.GetAsync"/> (MaxDelegationDepth; 3 when the tenant never set one).</summary>
public interface ITenantDelegationSettingsService
{
    /// <summary>Validates a depth (1 to the hard maximum 3) without storing it, so a caller can refuse before applying other changes.</summary>
    /// <param name="maxDelegationDepth">The proposed depth.</param>
    /// <exception cref="AgentPlatform.AgentCatalog.Domain.Exceptions.AgentCatalogValidationException">0, negative or above 3 (code DELEGATION_DEPTH_SETTING_INVALID).</exception>
    void ValidateDepth(int maxDelegationDepth);

    /// <summary>Sets the tenant's depth limit. A tenant may lower it, never raise it above 3. Existing versions are not edited; publish re-checks, and the Runner enforces the lower of the version's graph and this value.</summary>
    /// <param name="tenantId">The tenant (from the validated token).</param>
    /// <param name="maxDelegationDepth">1 to 3.</param>
    /// <param name="actorUserId">The authenticated user making the change.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The stored settings.</returns>
    /// <exception cref="AgentPlatform.AgentCatalog.Domain.Exceptions.AgentCatalogValidationException">The value is out of range.</exception>
    Task<AgentToolCallSettings> SetMaxDelegationDepthAsync(Guid tenantId, int maxDelegationDepth, Guid actorUserId, CancellationToken cancellationToken);
}
