// File: NoRollbackTargetException.cs
// IPromotionService.RollbackAsync's contract: "Reverts an environment to its immediately prior
// promoted version." Thrown when no such prior version is recorded - either the environment has
// never been promoted to, or the current promotion was the first one ever made for it.

namespace AgentPlatform.WorkflowRegistry.Domain.Exceptions;

/// <summary>Thrown when a rollback is requested for a (workflow, environment) pair that has no
/// prior promoted version to revert to.</summary>
public sealed class NoRollbackTargetException : Exception
{
    /// <summary>Creates the exception naming the workflow/environment pair with no rollback target.</summary>
    /// <param name="workflowId">The workflow whose promotion pointer was targeted.</param>
    /// <param name="environment">The environment with no prior promoted version.</param>
    public NoRollbackTargetException(ValueObjects.WorkflowId workflowId, ValueObjects.EnvironmentName environment)
        : base($"Workflow '{workflowId}' has no prior promoted version in environment '{environment}' to roll back to.")
    {
    }
}
