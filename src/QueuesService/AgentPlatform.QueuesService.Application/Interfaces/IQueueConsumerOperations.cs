// File: IQueueConsumerOperations.cs
// ADDITIVE consumer operations (build-queue-consumer). component-technical-specification.md section 16's IQueueConsumer (claim, complete, fail) is a fixed contract and
// stays byte-identical; what a trigger-driven consumer also needs lives here, the same way IWorkQueueManagementService added management operations beside IQueueWriter:
//   * ClaimNextWithinLimitAsync  a claim that is atomic with a per-consumer concurrency limit (threat note QC8): the count of the consumer's InProgress items and the claiming
//                                UPDATE happen under one application lock, so two workers can never both pass the check.
//   * ReleaseClaimAsync          gives a claimed item back to New WITHOUT consuming a retry (used when the run could not start for a reason that is not the item's fault:
//                                tenant quota full, workflow not promoted).
//   * CompleteClaimAsync / FailClaimAsync / ReleaseClaimAsync(.., claimedAtUtc)   the same three writes tied to ONE claim (the claim time is in the WHERE), so a late write of a
//                                worker that lost the lease cannot hit a newer claim of the same item by another worker. A stale write returns false and changes nothing.
//   * GetItemStatusAsync        the item's current status, for the audit row written after a Fail.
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

    /// <summary>Returns a claimed item to New like <see cref="ReleaseClaimAsync(Guid, Guid)"/>, but only while the item still carries THIS claim (same consumer and same claim time).</summary>
    /// <param name="itemId">The item.</param>
    /// <param name="consumerId">The consumer that holds the claim.</param>
    /// <param name="claimedAtUtc">The claim's time (the item's StartedAt as returned by the claim, the link's ClaimedAt).</param>
    /// <returns>True when this call released the claim; false when the item no longer carries that claim (a stale write is a no-op, never an exception).</returns>
    /// <remarks>Steps: one conditional UPDATE with StartedAt = claimedAtUtc in the WHERE; zero rows is a stale claim and changes nothing.</remarks>
    Task<bool> ReleaseClaimAsync(Guid itemId, Guid consumerId, DateTime claimedAtUtc);

    /// <summary>Completes a claimed item like IQueueConsumer.CompleteAsync, but only while the item still carries THIS claim.</summary>
    /// <param name="itemId">The item.</param>
    /// <param name="consumerId">The consumer that holds the claim.</param>
    /// <param name="claimedAtUtc">The claim's time (the link's ClaimedAt).</param>
    /// <param name="outputJson">The recorded output, if any.</param>
    /// <returns>True when this call completed the item; false when the claim is stale (nothing changed).</returns>
    Task<bool> CompleteClaimAsync(Guid itemId, Guid consumerId, DateTime claimedAtUtc, string? outputJson);

    /// <summary>Fails a claimed item like IQueueConsumer.FailAsync (retry up to the queue's limit), but only while the item still carries THIS claim.</summary>
    /// <param name="itemId">The item.</param>
    /// <param name="consumerId">The consumer that holds the claim.</param>
    /// <param name="claimedAtUtc">The claim's time (the link's ClaimedAt).</param>
    /// <param name="exceptionMessage">The fixed error text stored on the item.</param>
    /// <returns>True when this call failed the item; false when the claim is stale (nothing changed).</returns>
    Task<bool> FailClaimAsync(Guid itemId, Guid consumerId, DateTime claimedAtUtc, string exceptionMessage);

    /// <summary>Fails a claimed item like <see cref="FailClaimAsync(Guid, Guid, DateTime, string)"/>, optionally refusing the retry, and records the attempt's OutputData (build-queue-dispatch).</summary>
    /// <param name="itemId">The item.</param>
    /// <param name="consumerId">The consumer that holds the claim.</param>
    /// <param name="claimedAtUtc">The claim's time (the link's ClaimedAt).</param>
    /// <param name="exceptionMessage">The sanitized error text stored on the item.</param>
    /// <param name="allowRetry">False sends the item straight to Failed even when retries remain (a Business failure or a cancel); true retries up to the queue's limit as before.</param>
    /// <param name="outputJson">The new-shape OutputData of this attempt (a later attempt replaces it); null leaves the stored value unchanged.</param>
    /// <returns>True when this call failed the item; false when the claim is stale (nothing changed).</returns>
    Task<bool> FailClaimAsync(Guid itemId, Guid consumerId, DateTime claimedAtUtc, string exceptionMessage, bool allowRetry, string? outputJson);

    /// <summary>Reads an item's current status.</summary>
    /// <param name="itemId">The item.</param>
    /// <returns>The status, or null when the item does not exist in the caller's tenant.</returns>
    Task<QueueItemStatus?> GetItemStatusAsync(Guid itemId);
}
