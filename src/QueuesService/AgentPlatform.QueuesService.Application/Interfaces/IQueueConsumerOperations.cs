// File: IQueueConsumerOperations.cs
// ADDITIVE consumer operations (build-queue-consumer). component-technical-specification.md section 16's IQueueConsumer (claim, complete, fail) is a fixed contract and
// stays byte-identical; what a trigger-driven consumer also needs lives here, the same way IWorkQueueManagementService added management operations beside IQueueWriter:
//   * ClaimNextWithinLimitAsync  a claim that is atomic with a per-consumer concurrency limit (threat note QC8): the count of the consumer's InProgress items and the claiming
//                                UPDATE happen under one application lock, so two workers can never both pass the check.
//   * ReleaseClaimAsync          gives a claimed item back to New WITHOUT consuming a retry (used when the run could not start for a reason that is not the item's fault:
//                                tenant quota full, workflow not promoted).
//   * GetItemStatusAsync         the item's current status, for the audit row written after a Fail.
// The same permission rule as IQueueConsumer applies to every method: a user holding queues.manage, or a service principal holding svc.queues.consume.

namespace AgentPlatform.QueuesService.Application.Interfaces;

using AgentPlatform.QueuesService.Application.Models;
using AgentPlatform.QueuesService.Domain.Enums;

/// <summary>Consumer operations beyond the fixed <see cref="IQueueConsumer"/> contract.</summary>
public interface IQueueConsumerOperations
{
    /// <summary>Claims the next New item of a queue unless the consumer already holds <paramref name="maxInProgress"/> InProgress items of that queue.</summary>
    /// <param name="queueId">The queue to claim from.</param>
    /// <param name="consumerId">The consumer identity (the Queue trigger's id): it is stamped on the item and is what the limit counts.</param>
    /// <param name="tenantId">The tenant that owns the queue, derived server-side by the caller.</param>
    /// <param name="maxInProgress">The most items this consumer may hold InProgress in this queue; at least 1.</param>
    /// <returns>The claimed item, or null when the queue has nothing claimable or the consumer is at its limit.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Check the permission (queues.manage for a user, svc.queues.consume for a service principal).
    /// 2. In one transaction take an application lock named for the queue and consumer, count the consumer's InProgress items of the queue, and when below the limit run the same
    ///    single-statement claim IQueueConsumer.ClaimNextAsync uses (tenant join, UPDLOCK, READPAST).
    /// 3. Commit and return the item, or null.
    /// </remarks>
    Task<QueueItem?> ClaimNextWithinLimitAsync(Guid queueId, Guid consumerId, Guid tenantId, int maxInProgress);

    /// <summary>Returns a claimed item to New without consuming a retry and without recording an error.</summary>
    /// <param name="itemId">The item.</param>
    /// <param name="consumerId">The consumer that holds the claim.</param>
    /// <exception cref="Domain.Exceptions.QueueItemNotFoundException">No such item in the caller's tenant.</exception>
    /// <exception cref="Domain.Exceptions.QueueItemClaimMismatchException">The item is not InProgress under this consumer.</exception>
    Task ReleaseClaimAsync(Guid itemId, Guid consumerId);

    /// <summary>Reads an item's current status.</summary>
    /// <param name="itemId">The item.</param>
    /// <returns>The status, or null when the item does not exist in the caller's tenant.</returns>
    Task<QueueItemStatus?> GetItemStatusAsync(Guid itemId);
}
