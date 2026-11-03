// File: IWorkflowLayoutStore.cs
// Port for the Studio canvas's per-workflow node layout (studio.WorkflowLayouts). Deliberately NOT
// part of the workflow graph document or the Workflow Registry: registry versions are immutable and
// content-hashed, so storing x/y there would mint a new version every time an author nudged a box.
// Layout is presentation-only state owned by the Gateway, keyed by workflow id.

namespace AgentPlatform.WebApiGateway.Application.Interfaces;

/// <summary>One node's top-left position on the canvas, in SVG user units.</summary>
/// <param name="X">Horizontal position.</param>
/// <param name="Y">Vertical position.</param>
public sealed record NodeLayoutPosition(double X, double Y);

/// <summary>A workflow's saved canvas layout.</summary>
/// <param name="WorkflowId">The workflow this layout belongs to.</param>
/// <param name="Positions">Node id to position. May reference nodes since deleted - the client prunes on load.</param>
/// <param name="Direction">"horizontal" or "vertical": the flow direction the positions were authored under (x/y are meaningless under the other axis).</param>
/// <param name="UpdatedAt">When the layout was last saved (UTC).</param>
public sealed record WorkflowLayoutDto(
    Guid WorkflowId,
    IReadOnlyDictionary<string, NodeLayoutPosition> Positions,
    string Direction,
    DateTime UpdatedAt);

/// <summary>Reads and writes a workflow's canvas layout, tenant-scoped.</summary>
public interface IWorkflowLayoutStore
{
    /// <summary>Loads the saved layout, or null if none was ever saved (or the workflow is not visible to this tenant).</summary>
    /// <param name="workflowId">The workflow.</param>
    /// <param name="tenantId">The calling tenant.</param>
    /// <param name="ct">Propagates cancellation.</param>
    Task<WorkflowLayoutDto?> GetAsync(Guid workflowId, Guid tenantId, CancellationToken ct);

    /// <summary>Creates or replaces the workflow's layout (whole-document upsert; an empty <paramref name="positions"/> is how "Tidy layout" clears overrides).</summary>
    /// <param name="workflowId">The workflow.</param>
    /// <param name="tenantId">The calling tenant.</param>
    /// <param name="userId">The saving user, recorded as UpdatedBy.</param>
    /// <param name="positions">Node id to position.</param>
    /// <param name="direction">"horizontal" or "vertical".</param>
    /// <param name="ct">Propagates cancellation.</param>
    /// <exception cref="Domain.Exceptions.WorkflowLayoutWorkflowNotFoundException">The workflow does not exist for this tenant.</exception>
    /// <exception cref="ArgumentException">The direction is not a known value.</exception>
    Task<WorkflowLayoutDto> PutAsync(Guid workflowId, Guid tenantId, Guid userId, IReadOnlyDictionary<string, NodeLayoutPosition> positions, string direction, CancellationToken ct);
}
