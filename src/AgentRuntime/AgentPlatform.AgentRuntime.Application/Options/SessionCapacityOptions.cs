// File: SessionCapacityOptions.cs
// Configuration surface for the per-target-system session-capacity governor
// component-technical-specification.md §6 requires. Kept as its own small options type (bound
// from configuration at whatever host composes this library, same pattern
// build-credential-broker's CredentialBrokerPolicyOptions already established) so concurrency
// ceilings are a deployment knob, not a magic constant buried in the governor implementation.

namespace AgentPlatform.AgentRuntime.Application.Options;

/// <summary>Configurable per-target-type concurrent-session ceilings.</summary>
public sealed class SessionCapacityOptions
{
    /// <summary>The configuration section name this type binds from.</summary>
    public const string SectionName = "SessionCapacity";

    /// <summary>
    /// Maximum concurrent open sessions per target type, keyed by <c>TargetType</c>. A target
    /// type with no entry here falls back to <see cref="DefaultMaxConcurrentSessions"/>.
    /// </summary>
    public Dictionary<string, int> MaxConcurrentSessionsByTargetType { get; set; } = new();

    /// <summary>
    /// The ceiling applied to any target type not explicitly listed in
    /// <see cref="MaxConcurrentSessionsByTargetType"/>. Defaults to 5 - a deliberately
    /// conservative default given the blueprint's own note that session capacity, not compute,
    /// is the platform's real bottleneck.
    /// </summary>
    public int DefaultMaxConcurrentSessions { get; set; } = 5;
}
