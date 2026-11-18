// File: IRateLimiter.cs
// This chunk's own Deliverable: "IRateLimiter - per-provider token-bucket limits with queued
// backoff, not immediate failure, up to a configured max wait." Not part of §9's literal Core
// contracts code block (which only shows the three interfaces the Gateway composes by name), but
// named explicitly in the Deliverables list and in §9's own Step 3 ("Acquire a rate-limit token
// via IRateLimiter for the resolved provider; if unavailable, queue with backoff rather than fail
// immediately, up to a configured max wait").

namespace AgentPlatform.LlmGateway.Application.Interfaces;

/// <summary>
/// Per-provider token-bucket rate limiting with queued backoff.
/// </summary>
public interface IRateLimiter
{
    /// <summary>
    /// Attempts to acquire one rate-limit token for <paramref name="providerId"/>, waiting
    /// (queued, not spinning) up to <paramref name="maxWait"/> if none is immediately available.
    /// </summary>
    /// <param name="providerId">The provider whose bucket to draw from.</param>
    /// <param name="maxWait">The longest this call will wait before giving up.</param>
    /// <param name="ct">Propagates cancellation of the wait.</param>
    /// <returns>
    /// <see langword="true"/> if a token was acquired within <paramref name="maxWait"/>;
    /// <see langword="false"/> if the wait elapsed with no token available. Never throws for the
    /// "still rate-limited after waiting" case - that is the expected, gracefully-handled outcome
    /// this method's boolean return exists to express, distinct from a real fault.
    /// </returns>
    Task<bool> TryAcquireAsync(string providerId, TimeSpan maxWait, CancellationToken ct);
}
