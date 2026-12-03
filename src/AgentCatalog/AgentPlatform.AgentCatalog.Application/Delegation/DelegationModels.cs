// File: DelegationModels.cs
// build-agents-as-tools (queue step 17.1b-1). The shapes and ports of the "agents this agent may call" feature, in the Application layer so the Runner and Harness can use them without
// referencing Infrastructure:
//   * DelegationNode: one agent version as the pin-graph checks and the Agent Card need it (names, contract, kind, pins, and the write facts). Ids, names, schemas and flags only.
//   * IDelegationGraphReader: the read port (SQL in Infrastructure) that loads nodes, the closure below some roots, and the callable candidates, always filtered by the caller's tenant in SQL.
//   * AgentDelegateInfo: what the picker and a version's "delegates" view return per callee (its card fields plus whether it is callable and, if not, the refusal).
//   * IAgentDelegateCatalog (reads) and IAgentDelegateWriter (add and remove a pin on a draft): the two public entry points the routes and the Runner use.
// No type here can carry a prompt, a credential or a tenant id from a client.

using AgentPlatform.AgentCatalog.Application.Models;
using AgentPlatform.AgentCatalog.Domain.Enums;

namespace AgentPlatform.AgentCatalog.Application.Delegation;

/// <summary>One agent version as the delegation checks need it.</summary>
/// <param name="VersionId">The version.</param>
/// <param name="AgentId">Its agent.</param>
/// <param name="ProjectId">The agent's project, or null when tenant-wide.</param>
/// <param name="AgentName">The agent's name.</param>
/// <param name="Description">The agent's description, or null.</param>
/// <param name="VersionNumber">The version number.</param>
/// <param name="Status">Draft or Published.</param>
/// <param name="IsAgentArchived">True when the agent is archived.</param>
/// <param name="Kind">The version's kind.</param>
/// <param name="InputSchemaJson">The input schema, or null.</param>
/// <param name="OutputSchemaJson">The output schema, or null.</param>
/// <param name="Delegates">The versions this version pins as delegates.</param>
/// <param name="HasWriteTool">True when a pinned tool's side effect is Write.</param>
/// <param name="Capabilities">The declared capabilities (the write decision is made from the capability list, not stored here).</param>
/// <param name="CanAskPerson">True when the version has anything that can ask a person. The generic hook: the reader sets it from whatever marks such a step; nothing marks one today.</param>
public sealed record DelegationNode(
    Guid VersionId,
    Guid AgentId,
    Guid? ProjectId,
    string AgentName,
    string? Description,
    int VersionNumber,
    DefinitionStatus Status,
    bool IsAgentArchived,
    string Kind,
    string? InputSchemaJson,
    string? OutputSchemaJson,
    IReadOnlyList<Guid> Delegates,
    bool HasWriteTool,
    IReadOnlyList<CapabilityDeclaration> Capabilities,
    bool CanAskPerson = false);

/// <summary>Why a version cannot be pinned or called.</summary>
/// <param name="Code">The stable refusal code (see DelegationCodes).</param>
/// <param name="Message">A plain sentence safe to show to a user.</param>
public sealed record DelegateRefusal(string Code, string Message);

/// <summary>One callee in the picker or a version's delegates view.</summary>
/// <param name="AgentVersionId">The exact published version.</param>
/// <param name="AgentId">The callee's agent.</param>
/// <param name="AgentName">The agent's name.</param>
/// <param name="VersionNumber">The version number.</param>
/// <param name="Kind">The callee's kind.</param>
/// <param name="Description">The agent's description (the card's skills), or null.</param>
/// <param name="ProjectId">The callee's project, or null when tenant-wide.</param>
/// <param name="InputSchemaJson">The callee's input schema (the tool's fields), or null when missing.</param>
/// <param name="OutputSchemaJson">The callee's output schema, or null when missing.</param>
/// <param name="IsCallable">True when it may be pinned now.</param>
/// <param name="RefusalCode">The refusal code when not callable (for example DELEGATE_NOT_READ_ONLY), else null.</param>
/// <param name="RefusalMessage">The refusal in plain words, else null.</param>
public sealed record AgentDelegateInfo(
    Guid AgentVersionId,
    Guid AgentId,
    string AgentName,
    int VersionNumber,
    string Kind,
    string? Description,
    Guid? ProjectId,
    string? InputSchemaJson,
    string? OutputSchemaJson,
    bool IsCallable,
    string? RefusalCode,
    string? RefusalMessage);

/// <summary>Loads agent versions and the pin graph below them. Every method filters by the tenant in SQL, so a foreign version is absent exactly like a missing one.</summary>
public interface IDelegationGraphReader
{
    /// <summary>Loads exactly the named versions that exist in the tenant (others are absent from the result).</summary>
    /// <param name="tenantId">The caller's tenant (from the validated caller or the run).</param>
    /// <param name="versionIds">The versions.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The nodes found.</returns>
    Task<IReadOnlyList<DelegationNode>> LoadNodesAsync(Guid tenantId, IReadOnlyCollection<Guid> versionIds, CancellationToken cancellationToken);

    /// <summary>Loads the roots and every version reachable from them through delegate pins, each once (a loop is visited once).</summary>
    /// <param name="tenantId">The caller's tenant.</param>
    /// <param name="rootIds">The starting versions.</param>
    /// <param name="maxNodes">The most nodes to load; more throws a validation exception with code DELEGATION_GRAPH_TOO_LARGE (fail closed).</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The nodes found in the tenant.</returns>
    Task<IReadOnlyList<DelegationNode>> LoadClosureAsync(Guid tenantId, IReadOnlyCollection<Guid> rootIds, int maxNodes, CancellationToken cancellationToken);

    /// <summary>Lists published versions of non-archived agents with both schemas present, tenant-wide agents and (when given) the project's agents.</summary>
    /// <param name="tenantId">The caller's tenant.</param>
    /// <param name="projectId">The caller agent's project, or null for a tenant-wide caller (then only tenant-wide callees qualify).</param>
    /// <param name="maxRows">The most rows to return.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The nodes ordered by agent name then version number descending.</returns>
    Task<IReadOnlyList<DelegationNode>> ListCandidatesAsync(Guid tenantId, Guid? projectId, int maxRows, CancellationToken cancellationToken);
}

/// <summary>Reads the agents a version may call, and builds their Agent Cards.</summary>
public interface IAgentDelegateCatalog
{
    /// <summary>Lists the published, schema-complete versions an agent may call, each flagged callable or refused.</summary>
    /// <param name="tenantId">The caller's tenant.</param>
    /// <param name="callerAgentId">The agent being edited (its own versions are refused as a self-pin), or null.</param>
    /// <param name="callerProjectId">The caller agent's project, or null for a tenant-wide agent. The caller must already have checked project access.</param>
    /// <param name="cancellationToken">Cancels the reads.</param>
    /// <returns>The entries, callable ones first by name; capped.</returns>
    Task<IReadOnlyList<AgentDelegateInfo>> ListCallableAsync(Guid tenantId, Guid? callerAgentId, Guid? callerProjectId, CancellationToken cancellationToken);

    /// <summary>Shows the delegates a version pins, with their contract fields and whether each is still callable.</summary>
    /// <param name="tenantId">The caller's tenant.</param>
    /// <param name="agentVersionId">The caller's version (any status).</param>
    /// <param name="cancellationToken">Cancels the reads.</param>
    /// <returns>One entry per pinned delegate; empty for a missing or foreign version or one with none.</returns>
    Task<IReadOnlyList<AgentDelegateInfo>> GetDelegatesAsync(Guid tenantId, Guid agentVersionId, CancellationToken cancellationToken);

    /// <summary>Builds the Agent Cards of the named versions for the Runner (it offers each as a tool).</summary>
    /// <param name="tenantId">The run's tenant.</param>
    /// <param name="agentVersionIds">The pinned delegate versions.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>A card for every version that is Published, in the tenant and schema-complete; others are simply absent (the Runner refuses them as NOT_PINNED or fails the offer).</returns>
    Task<IReadOnlyList<AgentCard>> GetCardsAsync(Guid tenantId, IReadOnlyCollection<Guid> agentVersionIds, CancellationToken cancellationToken);
}

/// <summary>Adds and removes a delegate pin on a DRAFT agent version. Requires agents.manage; the tenant and user come from the validated caller.</summary>
public interface IAgentDelegateWriter
{
    /// <summary>Pins a published agent version as a delegate of the draft (idempotent: pinning twice keeps one pin).</summary>
    /// <param name="agentVersionId">The draft version.</param>
    /// <param name="delegateVersionId">The published callee version.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>The draft's pins after the change, as picker entries.</returns>
    /// <exception cref="AgentPlatform.AgentCatalog.Domain.Exceptions.AgentCatalogValidationException">A pin rule is broken (the code says which).</exception>
    Task<IReadOnlyList<AgentDelegateInfo>> AddDelegateAsync(Guid agentVersionId, Guid delegateVersionId, CancellationToken cancellationToken);

    /// <summary>Removes a pin from the draft (idempotent: removing a missing pin succeeds).</summary>
    /// <param name="agentVersionId">The draft version.</param>
    /// <param name="delegateVersionId">The callee version to unpin.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>A task that completes when the pin is gone.</returns>
    Task RemoveDelegateAsync(Guid agentVersionId, Guid delegateVersionId, CancellationToken cancellationToken);
}
