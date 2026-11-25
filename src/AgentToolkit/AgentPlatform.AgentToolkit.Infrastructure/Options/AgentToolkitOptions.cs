// File: AgentToolkitOptions.cs
// The one configuration surface this component exposes to a consuming host's appsettings -
// grouped in a single options class (rather than scattered IConfiguration["..."] reads) so every
// tunable (output budget, HTTP timeout/retry/circuit-breaker knobs) is
// discoverable in one place, per this chunk's "connector-level retry and circuit-breaker policy
// configurable per connector type" Deliverable.

namespace AgentPlatform.AgentToolkit.Infrastructure.Options;

/// <summary>Configuration for the Agent Toolkit's HTTP/API connector and its shared policies.</summary>
public sealed class AgentToolkitOptions
{
    /// <summary>The configuration section name a consuming host binds this options class from.</summary>
    public const string SectionName = "AgentToolkit";

    // AllowedHosts was retired by build-destination-simplification (owner decision 2026-11-20): outbound reach is limited by the approved connection's destination and the fixed protections.
    // A host that still carries the key logs once that it is no longer used (ConnectorEgressPolicy.LogRetiredKeys).

    /// <summary>The maximum characters kept in a connector's trimmed output before truncation (see <c>DefaultOutputSummarizer</c>). Default 4000 — generous enough for a typical API response, small enough to protect the Harness's context budget.</summary>
    public int MaxOutputCharacters { get; init; } = 4000;

    /// <summary>Per-request timeout for the HTTP/API connector, in seconds. Default 30.</summary>
    public int RequestTimeoutSeconds { get; init; } = 30;

    /// <summary>Number of retry attempts on a transient failure before giving up. Default 3.</summary>
    public int RetryCount { get; init; } = 3;

    /// <summary>Consecutive-failure threshold before the circuit breaker opens. Default 5.</summary>
    public int CircuitBreakerFailureThreshold { get; init; } = 5;

    /// <summary>How long the circuit stays open before allowing a trial request, in seconds. Default 30.</summary>
    public int CircuitBreakerDurationOfBreakSeconds { get; init; } = 30;

    /// <summary>Largest response body the HTTP engine's definition path reads, in bytes (build-connector-framework C33). Default 8 MiB; values above 32 MiB are lowered to 32 MiB.</summary>
    public int HttpEngineMaxResponseBytes { get; init; } = 8 * 1024 * 1024;

    /// <summary>Most pages one definition call fetches. Default 10 (C33).</summary>
    public int HttpEngineMaxPages { get; init; } = 10;
}
