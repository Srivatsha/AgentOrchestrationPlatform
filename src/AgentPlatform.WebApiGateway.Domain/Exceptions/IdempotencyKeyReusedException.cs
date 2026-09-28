// File: IdempotencyKeyReusedException.cs
// The real-idempotency-semantics counterpart to a plain duplicate-suppression check: a caller
// reusing the same Idempotency-Key header for a request whose BODY differs from the original
// attempt is not a safe retry - it is either a client bug (a key generator not actually keyed on
// request content) or a genuine second, different request that happens to collide with a stale
// key. Per RFC-style idempotency-key semantics (the same standard
// execution.IdempotencyKeys.RequestBodyHash's own migration-script header cites), this must be
// rejected rather than silently replaying the first response for a different request, or silently
// executing the second request as if the key were unused.

namespace AgentPlatform.WebApiGateway.Domain.Exceptions;

/// <summary>
/// Thrown when a caller supplies an <c>Idempotency-Key</c> that was already used for a request
/// with a different body.
/// </summary>
public sealed class IdempotencyKeyReusedException : Exception
{
    /// <summary>The reused key, for logging.</summary>
    public string IdempotencyKey { get; }

    /// <summary>
    /// Creates the exception for the given key.
    /// </summary>
    /// <param name="idempotencyKey">The <c>Idempotency-Key</c> header value that was reused with a different request body.</param>
    public IdempotencyKeyReusedException(string idempotencyKey)
        : base($"Idempotency-Key '{idempotencyKey}' was already used for a request with a different body.")
    {
        IdempotencyKey = idempotencyKey;
    }
}
