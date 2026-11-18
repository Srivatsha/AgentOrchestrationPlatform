// File: IdempotentResponseRecord.cs
// The shape IIdempotencyStore reads and writes - a previously recorded HTTP response for a given
// (tenant, endpoint, idempotency key), so a genuine retry of the same write receives the exact
// same response the original attempt produced (component-technical-specification.md §3's Design
// & build checklist: "every write endpoint accepts an Idempotency-Key header and de-duplicates on
// it").

namespace AgentPlatform.WebApiGateway.Application.Dtos;

/// <summary>A previously recorded response for a given idempotency key, replayed verbatim on retry.</summary>
/// <param name="RequestBodyHash">SHA-256 of the original request body, used to detect a caller
/// reusing the same key for a genuinely different request - see
/// <see cref="Domain.Exceptions.IdempotencyKeyReusedException"/>.</param>
/// <param name="ResponseStatusCode">The HTTP status code the original attempt produced.</param>
/// <param name="ResponseBodyJson">The JSON response body the original attempt produced, if any.</param>
public sealed record IdempotentResponseRecord(byte[] RequestBodyHash, int ResponseStatusCode, string? ResponseBodyJson);
