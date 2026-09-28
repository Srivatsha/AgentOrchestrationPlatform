// File: IIdempotencyStore.cs
// Generic idempotency-key persistence, backing execution.IdempotencyKeys (see this component's
// own migration script 0013_Execution_IdempotencyKeys.sql for the full schema rationale). Kept
// generic across endpoints (keyed by an explicit Endpoint discriminator, not hardcoded to
// "start-run") so the same port serves both RunsController's POST and ApprovalsController's
// resolve endpoint - two different write endpoints, one mechanism, per OCP.
//
// REVISED SHAPE (post security-agent review of this chunk): the original single SaveAsync(...)
// method was called AFTER the action had already executed, with a prior TryGetAsync check before
// it - a read-then-execute-then-insert shape that does NOT close the concurrent-retry race this
// mechanism exists to prevent (two requests can both pass the pre-check and both execute before
// either one's insert lands). The fix is a real insert-first reservation, split into three steps
// the caller (IdempotencyKeyActionFilter) drives explicitly:
//   1. TryReserveAsync - insert a placeholder row BEFORE the action runs; the composite PRIMARY
//      KEY on execution.IdempotencyKeys is the actual concurrency guard (a losing concurrent
//      caller's insert fails with a real constraint violation, not a stale read).
//   2. CompleteAsync - update the reserved row with the real response, once the action has
//      actually run and succeeded (2xx only - see IdempotencyKeyActionFilter's own remarks for
//      why a non-2xx result releases the reservation instead of caching it).
//   3. ReleaseAsync - delete the reservation if the action faulted or produced a result this
//      mechanism should not cache, so the same key remains usable for a genuine retry.

using AgentPlatform.WebApiGateway.Application.Dtos;
using AgentPlatform.WebApiGateway.Domain.ValueObjects;

namespace AgentPlatform.WebApiGateway.Application.Interfaces;

/// <summary>Durable, tenant-scoped storage of idempotency-key -> response mappings.</summary>
public interface IIdempotencyStore
{
    /// <summary>
    /// Sentinel <c>ResponseStatusCode</c> value meaning "reserved, action not yet completed" -
    /// never a real HTTP status code, so it can never be confused with a genuine cached response.
    /// </summary>
    const int InFlightStatusCode = 0;

    /// <summary>
    /// Attempts to atomically reserve the given idempotency key before the write it guards runs.
    /// </summary>
    /// <param name="tenantId">The tenant the caller is authenticated as.</param>
    /// <param name="endpoint">A stable discriminator for which write endpoint this key applies to
    /// (e.g. <c>"POST /api/v1/runs"</c>) - the same literal key string reused by a different
    /// tenant, or against a different endpoint, is never treated as a collision.</param>
    /// <param name="idempotencyKey">The caller-supplied <c>Idempotency-Key</c> header value.</param>
    /// <param name="requestBodyHash">SHA-256 of the request body being reserved for, so a later
    /// reuse of the same key with a different body can be detected and rejected.</param>
    /// <param name="cancellationToken">Propagates cancellation of the underlying write.</param>
    /// <returns>
    /// An <see cref="IdempotencyReservation"/>: <c>Reserved = true</c> if this call's own insert
    /// won the race (the caller should proceed to execute the write and then call
    /// <see cref="CompleteAsync"/> or <see cref="ReleaseAsync"/>); otherwise the pre-existing row's
    /// state, which is either still <see cref="InFlightStatusCode"/> (a concurrent request is
    /// actively executing right now - the caller should report 409, never replay or re-execute)
    /// or a genuinely completed response (compare the hash: matching means replay it, differing
    /// means reject with 422).
    /// </returns>
    Task<IdempotencyReservation> TryReserveAsync(
        TenantId tenantId,
        string endpoint,
        string idempotencyKey,
        byte[] requestBodyHash,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Completes a previously won reservation with the write's real outcome, so a subsequent
    /// retry with the same key replays it instead of re-executing.
    /// </summary>
    /// <param name="tenantId">The tenant the caller is authenticated as.</param>
    /// <param name="endpoint">The same discriminator passed to <see cref="TryReserveAsync"/>.</param>
    /// <param name="idempotencyKey">The same key passed to <see cref="TryReserveAsync"/>.</param>
    /// <param name="responseStatusCode">The HTTP status code produced - must not be <see cref="InFlightStatusCode"/>.</param>
    /// <param name="responseBodyJson">The JSON response body produced, if any.</param>
    /// <param name="cancellationToken">Propagates cancellation of the underlying write.</param>
    Task CompleteAsync(
        TenantId tenantId,
        string endpoint,
        string idempotencyKey,
        int responseStatusCode,
        string? responseBodyJson,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Releases a previously won reservation without completing it - used when the guarded action
    /// faulted, or produced a result this mechanism should not freeze as a cached response - so the
    /// same key remains available for a genuine subsequent retry.
    /// </summary>
    /// <param name="tenantId">The tenant the caller is authenticated as.</param>
    /// <param name="endpoint">The same discriminator passed to <see cref="TryReserveAsync"/>.</param>
    /// <param name="idempotencyKey">The same key passed to <see cref="TryReserveAsync"/>.</param>
    /// <param name="cancellationToken">Propagates cancellation of the underlying write.</param>
    Task ReleaseAsync(TenantId tenantId, string endpoint, string idempotencyKey, CancellationToken cancellationToken = default);
}
