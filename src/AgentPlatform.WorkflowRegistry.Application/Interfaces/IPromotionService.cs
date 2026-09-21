// File: IPromotionService.cs
// The literal contract from component-technical-specification.md §4's Core contracts block,
// unchanged in signature. Implemented in Infrastructure/Persistence/EfPromotionService.cs.

using AgentPlatform.WorkflowRegistry.Domain.ValueObjects;

namespace AgentPlatform.WorkflowRegistry.Application.Interfaces;

/// <summary>Maker-checker promotion of a draft version into an environment.</summary>
public interface IPromotionService
{
    /// <summary>
    /// Promotes a version into an environment, enforcing maker-checker separation.
    /// </summary>
    /// <param name="versionId">The version to promote.</param>
    /// <param name="environment">The target environment.</param>
    /// <param name="approver">The user performing the promotion.</param>
    /// <exception cref="Domain.Exceptions.WorkflowVersionNotFoundException">Thrown when
    /// <paramref name="versionId"/> does not resolve to a version visible to the current tenant.</exception>
    /// <exception cref="Domain.Exceptions.MakerCheckerViolationException">Thrown when
    /// <paramref name="approver"/> is the same user who authored <paramref name="versionId"/>,
    /// under a tenant policy that requires maker-checker separation.</exception>
    /// <remarks>
    /// Steps:
    /// 1. Confirm the requesting user is not the same user who authored the draft (maker-checker
    ///    - configurable per tenant policy).
    /// 2. Confirm the target environment's prior promoted version, if any, is recorded, so a
    ///    rollback target always exists.
    /// 3. Mark the version Status = Promoted for the given environment and record an immutable
    ///    PromotionHistory entry (who, when, from-version, to-version).
    /// 4. Emit a WorkflowPromoted event so Runners can pre-warm caches.
    /// </remarks>
    Task PromoteAsync(WorkflowVersionId versionId, EnvironmentName environment, UserId approver);

    /// <summary>Reverts an environment to its immediately prior promoted version.</summary>
    /// <param name="workflowId">The workflow whose environment pointer is being reverted.</param>
    /// <param name="environment">The environment to roll back.</param>
    /// <param name="approver">The user performing the rollback.</param>
    /// <exception cref="Domain.Exceptions.NoRollbackTargetException">Thrown when there is no
    /// prior promoted version recorded for this (workflow, environment) pair.</exception>
    /// <exception cref="Domain.Exceptions.MakerCheckerViolationException">Thrown when
    /// <paramref name="approver"/> is the same user who authored the version being rolled back
    /// to, under a tenant policy that requires maker-checker separation.</exception>
    Task RollbackAsync(WorkflowId workflowId, EnvironmentName environment, UserId approver);
}
