// File: IServicePrincipalPermissionChecker.cs
// The seam that lets the queue consumer be a SERVICE principal (build-queue-consumer, pre-start condition C4). IPermissionChecker answers for users (database personas);
// a service account is not a user and never holds a persona, so it is answered from the service permission set (tenancy.ServiceAccountPermissions). The host adapts this
// to the principal-aware checker of Identity and Access. EfQueueConsumer asks the user checker for queues.manage first and this checker for svc.queues.consume second;
// there is no crossover (a user id is never a service account id and the reverse).

namespace AgentPlatform.QueuesService.Application.Interfaces;

/// <summary>Answers whether a registered, active service account holds a service permission.</summary>
public interface IServicePrincipalPermissionChecker
{
    /// <summary>Whether the service account holds the service permission for the acting tenant.</summary>
    /// <param name="tenantId">The tenant the service acts for.</param>
    /// <param name="serviceAccountId">The service account id (tenancy.ServiceAccounts).</param>
    /// <param name="permissionCode">The service permission code (starts with svc.).</param>
    /// <returns>True only for an active account that holds the code; never throws, false for anything unknown.</returns>
    Task<bool> HasPermissionAsync(Guid tenantId, Guid serviceAccountId, string permissionCode);
}
