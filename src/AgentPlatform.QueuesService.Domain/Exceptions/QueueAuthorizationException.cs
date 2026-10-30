// File: QueueAuthorizationException.cs
// Thrown by EfQueueWriter/EfQueueConsumer when the caller does not hold the "queues.manage"
// permission in the tenant the mutation is evaluated against - component-technical-specification.md
// §16's Security checklist: "IQueueWriter/IQueueConsumer mutations require queues.manage, checked
// through IPermissionChecker." Mirrors build-projects-service's ProjectAuthorizationException
// exactly - thrown BEFORE any existence check on the target queue/item runs, so an unauthorized
// caller learns nothing about whether a given QueueId/ItemId even exists.

namespace AgentPlatform.QueuesService.Domain.Exceptions;

/// <summary>Thrown when a caller lacking the <c>queues.manage</c> permission attempts a queue
/// mutation (<c>AddItemAsync</c>, <c>ClaimNextAsync</c>, <c>CompleteAsync</c>, <c>FailAsync</c>).</summary>
public sealed class QueueAuthorizationException : Exception
{
    /// <summary>The tenant the permission check was evaluated against.</summary>
    public Guid TenantId { get; }

    /// <summary>The caller who was denied.</summary>
    public Guid UserId { get; }

    /// <summary>Creates the exception for the given denied caller.</summary>
    /// <param name="tenantId">The tenant the permission check was evaluated against.</param>
    /// <param name="userId">The caller who was denied.</param>
    public QueueAuthorizationException(Guid tenantId, Guid userId)
        : base($"User '{userId}' does not hold 'queues.manage' in tenant '{tenantId}'.")
    {
        TenantId = tenantId;
        UserId = userId;
    }
}
