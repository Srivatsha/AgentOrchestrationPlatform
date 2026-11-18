// File: WorkflowNameAlreadyExistsException.cs
// Added 2026-10-30 (flat project scoping, CreateAsync). Mirrors
// AgentPlatform.ProjectsService.Domain.Exceptions.ProjectNameAlreadyExistsException's precedent:
// the real per-project unique indexes (UQ_WorkflowDefinitions_ProjectName / _NoProjectName) are the actual backstop (never a
// check-then-insert race), and EfWorkflowDefinitionStore.CreateAsync translates the SqlException
// it raises into this.

namespace AgentPlatform.WorkflowRegistry.Domain.Exceptions;

/// <summary>Thrown when a workflow name is already taken within the target project (or among workflows with no project).</summary>
public sealed class WorkflowNameAlreadyExistsException : Exception
{
    /// <summary>The machine-readable code every name-collision response carries (the same for projects and workflows).</summary>
    public const string ErrorCode = "name_not_available";

    /// <summary>
    /// The ONLY text a caller is shown for a name collision. Names are unique per tenant, so a precise message ("a project named X
    /// exists", its id, which project) would let a caller learn that a project they cannot reach uses a name. This says nothing
    /// about where the clash is. The detailed <see cref="Exception.Message"/> stays in server logs only.
    /// </summary>
    public const string PublicMessage = "That name is not available. Choose a different name.";

    /// <summary>Creates the exception naming the tenant and name that collided.</summary>
    /// <param name="tenantId">The tenant the name collided within.</param>
    /// <param name="name">The name that was already taken.</param>
    public WorkflowNameAlreadyExistsException(Guid tenantId, string name)
        : base($"A workflow named '{name}' already exists for tenant '{tenantId}'.")
    {
    }
}
