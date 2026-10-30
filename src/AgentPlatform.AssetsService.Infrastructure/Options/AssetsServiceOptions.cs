// File: AssetsServiceOptions.cs
// The one configuration surface this component exposes to a consuming host's appsettings -
// grouped in a single options class (rather than scattered IConfiguration["..."] reads), mirroring
// build-agent-toolkit's own AgentToolkitOptions.cs precedent for the identical "HTTP
// timeout/retry/circuit-breaker knobs in one discoverable place" shape, sized for this chunk's one
// outbound call: the real Credential Broker checkout.

namespace AgentPlatform.AssetsService.Infrastructure.Options;

/// <summary>Configuration for this component's real Credential Broker HTTP client.</summary>
public sealed class AssetsServiceOptions
{
    /// <summary>The configuration section name a consuming host binds this options class from.</summary>
    public const string SectionName = "AssetsService";

    /// <summary>The running Credential Broker Api's base URL. Defaults to the Broker's own
    /// production default port (8443).</summary>
    public string CredentialBrokerBaseAddress { get; init; } = "http://localhost:8443";

    /// <summary>Per-request timeout for the Credential Broker HTTP client, in seconds. Default 30.</summary>
    public int RequestTimeoutSeconds { get; init; } = 30;

    /// <summary>Number of retry attempts on a transient failure before giving up. Default 3.</summary>
    public int RetryCount { get; init; } = 3;

    /// <summary>Consecutive-failure threshold before the circuit breaker opens. Default 5.</summary>
    public int CircuitBreakerFailureThreshold { get; init; } = 5;

    /// <summary>How long the circuit stays open before allowing a trial request, in seconds. Default 30.</summary>
    public int CircuitBreakerDurationOfBreakSeconds { get; init; } = 30;
}
