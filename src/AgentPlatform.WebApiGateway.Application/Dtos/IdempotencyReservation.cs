// File: IdempotencyReservation.cs
// The result of IIdempotencyStore.TryReserveAsync - see that interface's own file header for the
// insert-first reservation design this replaces the earlier read-then-execute-then-insert
// approach with (a genuine double-execution race under concurrent retries, caught by
// security-agent review of this chunk and fixed here, not before this file existed).

namespace AgentPlatform.WebApiGateway.Application.Dtos;

/// <summary>
/// Whether a caller's reservation attempt won the race for a given idempotency key, and - if not -
/// what the existing row says (still in flight, or already completed with a response to compare/replay).
/// </summary>
/// <param name="Reserved"><c>true</c> if this call's INSERT won the race and the caller should
/// proceed to execute the write; <c>false</c> if a row for this key already existed.</param>
/// <param name="Existing">The pre-existing row's state when <paramref name="Reserved"/> is
/// <c>false</c>; null when <paramref name="Reserved"/> is <c>true</c>.</param>
public sealed record IdempotencyReservation(bool Reserved, IdempotentResponseRecord? Existing);
