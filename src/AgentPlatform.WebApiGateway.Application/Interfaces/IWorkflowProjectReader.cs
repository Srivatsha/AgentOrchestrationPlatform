// File: IWorkflowProjectReader.cs
// Reads the project a workflow belongs to, scoped by an explicit tenant id. Used by Studio chat to derive the
// project an LLM call is attributed to from the workflow, so the project id is never a client value.

namespace AgentPlatform.WebApiGateway.Application.Interfaces;

/// <summary>Finds the project of a tenant's workflow definition.</summary>
public interface IWorkflowProjectReader
{
    /// <summary>Reads a workflow's project.</summary>
    /// <param name="tenantId">The tenant from the validated token.</param>
    /// <param name="workflowId">The workflow definition id supplied by the client.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>A result whose Exists is false for a missing, deleted or other-tenant workflow (the same outcome), and whose ProjectId is null for a workflow with no project.</returns>
    Task<WorkflowProjectLookup> FindAsync(Guid tenantId, Guid workflowId, CancellationToken ct);
}

/// <summary>The outcome of <see cref="IWorkflowProjectReader.FindAsync"/>.</summary>
/// <param name="Exists">Whether the tenant has a live workflow with that id.</param>
/// <param name="ProjectId">The workflow's project, or null.</param>
public sealed record WorkflowProjectLookup(bool Exists, Guid? ProjectId);
