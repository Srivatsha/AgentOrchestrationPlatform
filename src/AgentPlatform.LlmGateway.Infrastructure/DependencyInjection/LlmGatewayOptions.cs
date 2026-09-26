// File: LlmGatewayOptions.cs
// Binds to the "LlmGateway" configuration section. Holds the settings that are genuinely
// process/environment configuration (rate limits, circuit-breaker thresholds, the max rate-limit
// wait) rather than a per-tenant routing preference (see LlmRoutingOptions, which is deliberately
// a separate file/type since it varies per tenant and per complexity hint, not per process).

namespace AgentPlatform.LlmGateway.Infrastructure.DependencyInjection;

/// <summary>Per-provider token-bucket sizing, bound from configuration or defaulted.</summary>
/// <param name="TokensPerPeriod">Tokens replenished per one-second period.</param>
/// <param name="BurstCapacity">The bucket's maximum token capacity (burst allowance).</param>
/// <param name="QueueLimit">How many callers may queue waiting for a token before a new caller is rejected outright instead of queued.</param>
public sealed record RateLimitSettings(int TokensPerPeriod = 10, int BurstCapacity = 20, int QueueLimit = 100);

/// <summary>Per-provider circuit-breaker thresholds, bound from configuration or defaulted.</summary>
/// <param name="FailureRatio">The fraction of calls (0.0-1.0) within the sampling window that must fault before the breaker trips.</param>
/// <param name="SamplingDuration">The rolling window over which the failure ratio is evaluated.</param>
/// <param name="MinimumThroughput">The minimum number of calls within the window before the breaker will evaluate the ratio at all - avoids tripping on a tiny sample.</param>
/// <param name="BreakDuration">How long the breaker stays open before allowing a half-open trial call.</param>
public sealed record CircuitBreakerSettings(
    double FailureRatio = 0.5,
    int MinimumThroughput = 4)
{
    /// <summary>The rolling window over which the failure ratio is evaluated. Defaults to 30 seconds.</summary>
    public TimeSpan SamplingDuration { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>How long the breaker stays open before allowing a half-open trial call. Defaults to 15 seconds.</summary>
    public TimeSpan BreakDuration { get; init; } = TimeSpan.FromSeconds(15);
}

/// <summary>
/// Process-wide Gateway configuration: rate limiting, circuit breaking, and the maximum queued
/// wait for a rate-limit token.
/// </summary>
public sealed class LlmGatewayOptions
{
    /// <summary>The configuration section name this type binds to.</summary>
    public const string SectionName = "LlmGateway";

    /// <summary>Per-provider rate-limit overrides, keyed by provider id. A provider not listed here uses <see cref="DefaultRateLimit"/>.</summary>
    public Dictionary<string, RateLimitSettings> RateLimits { get; init; } = new();

    /// <summary>The rate-limit settings used for any provider not explicitly listed in <see cref="RateLimits"/>.</summary>
    public RateLimitSettings DefaultRateLimit { get; init; } = new();

    /// <summary>Per-provider circuit-breaker overrides, keyed by provider id. A provider not listed here uses <see cref="DefaultCircuitBreaker"/>.</summary>
    public Dictionary<string, CircuitBreakerSettings> CircuitBreakers { get; init; } = new();

    /// <summary>The circuit-breaker settings used for any provider not explicitly listed in <see cref="CircuitBreakers"/>.</summary>
    public CircuitBreakerSettings DefaultCircuitBreaker { get; init; } = new();

    /// <summary>
    /// The longest <see cref="Application.Interfaces.ILlmGateway.CompleteAsync"/> will let a
    /// caller queue for a rate-limit token before treating the call as a rate-limit failure.
    /// Defaults to 30 seconds.
    /// </summary>
    public TimeSpan MaxRateLimitWait { get; init; } = TimeSpan.FromSeconds(30);
}
