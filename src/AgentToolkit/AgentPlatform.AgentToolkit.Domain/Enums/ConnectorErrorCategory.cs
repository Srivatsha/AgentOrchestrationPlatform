// File: ConnectorErrorCategory.cs
// The three-way error classification every IToolConnector.InvokeAsync implementation must
// produce on failure (component-technical-specification.md §10). This is its own file rather
// than a nested type because the orchestrator's retry policy (build-agent-runner-executor,
// not yet built) will reference this enum directly by name as its retry-decision key.

namespace AgentPlatform.AgentToolkit.Domain.Enums;

/// <summary>
/// Classifies why a connector invocation failed, so a caller (ultimately the workflow
/// orchestrator's retry policy) can decide whether to retry, escalate, or fail the run.
/// </summary>
public enum ConnectorErrorCategory
{
    /// <summary>
    /// A transient failure likely to succeed on retry without any change to the request
    /// (e.g. a network blip, a 5xx response, a connection reset). Safe to retry with backoff.
    /// </summary>
    Transient = 0,

    /// <summary>
    /// The target explicitly rejected the request as invalid or unauthorized for the request's
    /// own content (e.g. a 4xx response, a malformed argument). Retrying the identical request
    /// will not succeed — the caller (or a human) must change something first.
    /// </summary>
    TargetRejected = 1,

    /// <summary>
    /// The invocation did not complete within its configured time budget. Distinct from
    /// <see cref="Transient"/> because a timeout may indicate the target is overloaded rather
    /// than momentarily unavailable, which can warrant a longer backoff than a plain transient
    /// failure.
    /// </summary>
    Timeout = 2
}
