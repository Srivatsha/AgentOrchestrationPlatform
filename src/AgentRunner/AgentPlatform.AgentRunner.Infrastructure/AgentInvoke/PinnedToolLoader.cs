// File: PinnedToolLoader.cs
// Loads exactly the pinned tool version for one tool.run execution, through the Agent Catalog's read contract only (the same
// IToolCatalogReader the agent loader uses). It runs inside the node executor, which runs as a DTF activity, never in the orchestrator
// body, so nothing is read from the catalog during replay. The tenant is the run's, never the node's, and "latest" is never resolved:
// the only input is the ToolVersionId the node pins. The checks mirror PinnedAgentLoader's tool checks (Published, tool not archived) and
// add the project rule: a project tool is reachable only from a run of that project; a tenant-level tool from any run of the tenant.
// A tool that is missing, of another tenant, or of another project gets the SAME answer, so a guessed id learns nothing.

using AgentPlatform.AgentCatalog.Application.Interfaces;
using AgentPlatform.AgentCatalog.Application.Models;
using AgentPlatform.AgentCatalog.Domain.Enums;
using AgentPlatform.AgentRunner.Application.Interfaces;
using Microsoft.Extensions.DependencyInjection;

namespace AgentPlatform.AgentRunner.Infrastructure.AgentInvoke;

/// <summary>The outcome of loading a pinned tool version: the tool, or a stable code and a fixed sentence.</summary>
/// <param name="Tool">The loaded tool version, or null on failure.</param>
/// <param name="Code">TOOL_VERSION_NOT_FOUND, TOOL_VERSION_NOT_PUBLISHED or TOOL_ARCHIVED on failure; null on success.</param>
/// <param name="Message">Fixed, value-free text safe to show to the operator; null on success.</param>
public sealed record PinnedToolLoadResult(ToolVersionDefinition? Tool, string? Code, string? Message)
{
    /// <summary>Builds a success result.</summary>
    /// <param name="tool">The tool version.</param>
    /// <returns>A successful result.</returns>
    public static PinnedToolLoadResult Ok(ToolVersionDefinition tool) => new(tool, null, null);

    /// <summary>Builds a failure result.</summary>
    /// <param name="code">The stable code.</param>
    /// <param name="message">The fixed text.</param>
    /// <returns>A failed result.</returns>
    public static PinnedToolLoadResult Fail(string code, string message) => new(null, code, message);
}

/// <summary>Loads and validates a pinned tool version at run time.</summary>
public sealed class PinnedToolLoader
{
    /// <summary>Code: the tool version does not exist for this tenant, or is a project tool of another project.</summary>
    public const string NotFoundCode = "TOOL_VERSION_NOT_FOUND";

    /// <summary>Code: the tool version is not Published.</summary>
    public const string NotPublishedCode = "TOOL_VERSION_NOT_PUBLISHED";

    /// <summary>Code: the owning tool has been archived.</summary>
    public const string ArchivedCode = "TOOL_ARCHIVED";

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IRunAttributionReader? _runAttribution;

    /// <summary>Creates the loader. The catalog reader is scoped, so each load opens its own scope.</summary>
    /// <param name="scopeFactory">Creates the per-load scope.</param>
    /// <param name="runAttribution">Reads the run's own project for the scope rule (null: only tenant-level tools are reachable).</param>
    public PinnedToolLoader(IServiceScopeFactory scopeFactory, IRunAttributionReader? runAttribution = null)
    {
        _scopeFactory = scopeFactory;
        _runAttribution = runAttribution;
    }

    /// <summary>
    /// Loads the pinned tool version.
    /// </summary>
    /// <param name="tenantId">The run's tenant (from the run context).</param>
    /// <param name="runId">The run, used only to read its project.</param>
    /// <param name="toolId">The ToolId the node names; must be the pinned version's tool.</param>
    /// <param name="toolVersionId">The exact pinned tool version.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The tool version, or a failure that names why it cannot run.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Read that exact version for this tenant; a missing or other-tenant version is the same answer (absent).
    /// 2. Refuse a version that belongs to a different tool than the node names (same answer as absent).
    /// 3. Refuse a project tool unless the run belongs to that project (same answer as absent).
    /// 4. Refuse a version that is not Published, then a tool that has been archived.
    /// </remarks>
    public async Task<PinnedToolLoadResult> LoadAsync(Guid tenantId, Guid runId, Guid toolId, Guid toolVersionId, CancellationToken cancellationToken)
    {
        await using var scope = _scopeFactory.CreateAsyncScope();
        var tools = scope.ServiceProvider.GetRequiredService<IToolCatalogReader>();

        var found = await tools.GetVersionsAsync(tenantId, new[] { toolVersionId }, cancellationToken).ConfigureAwait(false);
        var tool = found.FirstOrDefault(t => t.ToolVersionId == toolVersionId);
        if (tool is null || tool.ToolId != toolId)
        {
            return PinnedToolLoadResult.Fail(NotFoundCode, "The pinned tool version does not exist for this tenant.");
        }

        if (tool.ProjectId is { } toolProject)
        {
            var runProject = _runAttribution is null ? null : (await _runAttribution.GetAsync(tenantId, runId, cancellationToken).ConfigureAwait(false)).ProjectId;
            if (runProject != toolProject)
            {
                return PinnedToolLoadResult.Fail(NotFoundCode, "The pinned tool version does not exist for this tenant.");
            }
        }

        if (tool.Status != DefinitionStatus.Published)
        {
            return PinnedToolLoadResult.Fail(NotPublishedCode, "The pinned tool version is not published; only a published version can run.");
        }

        if (tool.IsArchived)
        {
            return PinnedToolLoadResult.Fail(ArchivedCode, "The pinned tool has been archived, so this step can no longer run.");
        }

        return PinnedToolLoadResult.Ok(tool);
    }
}
