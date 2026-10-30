// File: WorkflowNameAlreadyExistsException.cs
// Added 2026-10-30 (flat project scoping, CreateAsync). Mirrors
// AgentPlatform.ProjectsService.Domain.Exceptions.ProjectNameAlreadyExistsException's precedent:
// the real UQ_WorkflowDefinitions_TenantName constraint is the actual backstop (never a
// check-then-insert race), and EfWorkflowDefinitionStore.CreateAsync translates the SqlException
// it raises into this.

namespace AgentPlatform.WorkflowRegistry.Domain.Exceptions;

/// <summary>Thrown when a workflow name is already taken within the calling tenant.</summary>
public sealed class WorkflowNameAlreadyExistsException : Exception
{
    /// <summary>Creates the exception naming the tenant and name that collided.</summary>
    /// <param name="tenantId">The tenant the name collided within.</param>
    /// <param name="name">The name that was already taken.</param>
    public WorkflowNameAlreadyExistsException(Guid tenantId, string name)
        : base($"A workflow named '{name}' already exists for tenant '{tenantId}'.")
    {
    }
}
