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

    /// <remarks>
    /// Steps:
    /// 1. Require agents.publish for the validated caller.
    /// 2. Validate limits, the model alias, and that every tool version is Published in this tenant.
    /// 3. If any tool writes or needs a credential scope, refuse when the caller authored the draft.
    /// 4. Set Published; the row's content is immutable from here.
    /// </remarks>
    Task PublishVersionAsync(Guid agentVersionId, CancellationToken cancellationToken);

    /// <summary>Archives an agent (idempotent). Requires agents.manage.</summary>
    Task ArchiveAgentAsync(Guid agentId, CancellationToken cancellationToken);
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
}

/// <summary>Write side of the tool catalog. Every method requires tools.manage.</summary>
public interface IToolCatalogWriter
{
    /// <summary>Creates a tool. A taken name in the tenant is a conflict.</summary>
    Task<Guid> CreateToolAsync(CreateToolRequest request, CancellationToken cancellationToken);

    /// <summary>Saves the tool's draft, as for agents. The connector type must be registered.</summary>
    Task<Guid> SaveDraftVersionAsync(Guid toolId, ToolDraft draft, CancellationToken cancellationToken);

    /// <summary>Publishes a tool version. Section 21 gives tools no maker-checker (flagged as an owner decision).</summary>
    Task PublishVersionAsync(Guid toolVersionId, CancellationToken cancellationToken);
}
