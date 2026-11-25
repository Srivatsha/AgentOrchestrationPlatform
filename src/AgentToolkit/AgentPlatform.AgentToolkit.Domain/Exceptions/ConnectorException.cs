// File: ConnectorException.cs
// Base and specific exception types for the Agent Toolkit's connector lifecycle. Grouped in one
// file (rather than one file per type) because they are small, closely related lifecycle-state
// violations that are easiest for a future maintainer to see side by side.

using AgentPlatform.AgentToolkit.Domain.Enums;

namespace AgentPlatform.AgentToolkit.Domain.Exceptions;

/// <summary>
/// Base type for every exception this component raises. Lets a caller catch
/// "something about the connector abstraction itself went wrong" separately from a
/// <see cref="ConnectorInvocationFailedException"/>, which carries a classified,
/// retry-relevant failure produced by a real target call.
/// </summary>
public abstract class ConnectorException : Exception
{
    /// <summary>Initializes the exception with a human-readable message.</summary>
    /// <param name="message">What went wrong, safe to surface in logs (never raw credentials or payload content).</param>
    protected ConnectorException(string message) : base(message)
    {
    }

    /// <summary>Initializes the exception with a message and an inner cause.</summary>
    /// <param name="message">What went wrong, safe to surface in logs.</param>
    /// <param name="innerException">The underlying exception that triggered this one.</param>
    protected ConnectorException(string message, Exception innerException) : base(message, innerException)
    {
    }
}

/// <summary>
/// Thrown when <c>InvokeAsync</c> (or a capability method like <c>CaptureScreenshotAsync</c>) is
/// called before <c>ConnectAsync</c> has completed successfully, or after <c>DisconnectAsync</c>
/// has already run. This is a lifecycle-contract violation by the caller, not a target failure.
/// </summary>
public sealed class ConnectorNotConnectedException : ConnectorException
{
    /// <summary>Initializes the exception, naming the connector type that was called out of order.</summary>
    /// <param name="connectorType">The <c>ConnectorType</c> of the connector instance that was misused.</param>
    public ConnectorNotConnectedException(string connectorType)
        : base($"Connector '{connectorType}' was invoked before ConnectAsync completed (or after DisconnectAsync ran). Call ConnectAsync first.")
    {
    }
}

/// <summary>
/// Thrown when <c>ConnectAsync</c> is called on a connector instance that is already connected.
/// Every connector instance rides exactly one session for exactly one run — reconnecting to a
/// second session on the same instance would silently orphan the first session's resources.
/// </summary>
public sealed class ConnectorAlreadyConnectedException : ConnectorException
{
    /// <summary>Initializes the exception, naming the connector type that received a duplicate connect call.</summary>
    /// <param name="connectorType">The <c>ConnectorType</c> of the connector instance that was misused.</param>
    public ConnectorAlreadyConnectedException(string connectorType)
        : base($"Connector '{connectorType}' is already connected to a session. Call DisconnectAsync before reconnecting, or use a fresh connector instance per run.")
    {
    }
}

/// <summary>
/// Thrown when the <c>ISessionHandle</c> passed to <c>ConnectAsync</c> is not usable — it
/// reports <c>IsActive == false</c>, or does not carry the connection payload this connector
/// type requires. A connector never falls back to opening its own out-of-band connection when
/// this happens; it fails the connect step outright (see this chunk's "Do not" list).
/// </summary>
public sealed class SessionNotUsableException : ConnectorException
{
    /// <summary>Initializes the exception with the specific reason the session handle was rejected.</summary>
    /// <param name="reason">Why the session could not be used (never includes credential material).</param>
    public SessionNotUsableException(string reason) : base(reason)
    {
    }
}

/// <summary>Why the outbound policy refused a target (S7): consumers map on this, never on message text.</summary>
public enum TargetRejectionReason
{
    /// <summary>The scheme, userinfo or host is not allowed (a fixed protection refused it; there is no host list).</summary>
    HostNotAllowed,

    /// <summary>The host did not resolve.</summary>
    DnsFailed,

    /// <summary>The target is refused by a fixed protection: a cloud metadata or link-local address, loopback outside Development, or one of the platform's own endpoints (private and intranet addresses are allowed).</summary>
    PrivateAddress,

    /// <summary>
    /// build-connection-wizard (W10): a credential is attached to the request but the socket's destination is not the host the credential was bound to (the binding decision was
    /// made for another host). Raised by the connect callback before any DNS resolution, so no socket is opened.
    /// </summary>
    HostBindingMismatch,
}

/// <summary>
/// Thrown by the outbound-target validation step (SSRF defense) when a requested target URL is
/// not on the configured allowlist, resolves to a disallowed (private/loopback/link-local) IP
/// address, or uses a disallowed URI scheme. This is a <see cref="ConnectorErrorCategory.TargetRejected"/>-
/// classified condition — retrying the identical request will never succeed.
/// </summary>
public sealed class UnauthorizedTargetException : ConnectorException
{
    /// <summary>
    /// The rejected target, as a sanitized identifier (a bare host) — never a full URL. This
    /// exception's message is surfaced to callers (e.g. as <c>ToolInvocationResult.ErrorMessage</c>,
    /// which may reach a run's stored error detail or a UI), so every caller constructing this
    /// exception must pass a sanitized value, never <c>Uri.ToString()</c> or anything else that
    /// could embed userinfo credentials or query-string secrets from the original request.
    /// </summary>
    public string RequestedUrl { get; }

    /// <summary>The structured reason (S7); the message text is for logs only.</summary>
    public TargetRejectionReason Reason { get; }

    /// <summary>Initializes the exception with the rejected target and the specific policy reason.</summary>
    /// <param name="requestedUrl">A sanitized target identifier (the bare host) — never a full URL with userinfo/query content; see <see cref="RequestedUrl"/>.</param>
    /// <param name="reason">Which allowlist/IP-range rule rejected it, safe to log.</param>
    /// <param name="kind">The structured reason; defaults to HostNotAllowed.</param>
    public UnauthorizedTargetException(string requestedUrl, string reason, TargetRejectionReason kind = TargetRejectionReason.HostNotAllowed)
        : base($"Target '{requestedUrl}' is not an authorized outbound destination: {reason}")
    {
        RequestedUrl = requestedUrl;
        Reason = kind;
    }
}

/// <summary>
/// Carries a classified failure from a real invocation attempt against a target system, so
/// callers that want the raw category without parsing exception types can use
/// <see cref="Category"/> directly. Application code generally prefers reading
/// <c>ToolInvocationResult.ErrorCategory</c> over catching this — it is used at the boundary
/// where a connector implementation needs to signal "the call went out, and this is how it
/// failed" up through the base lifecycle steps that wrap it (retry/circuit-breaker policy).
/// </summary>
public sealed class ConnectorInvocationFailedException : ConnectorException
{
    /// <summary>The classification the orchestrator's retry policy should act on.</summary>
    public ConnectorErrorCategory Category { get; }

    /// <summary>Initializes the exception with its classification and a cause.</summary>
    /// <param name="category">Why this counts as Transient, TargetRejected, or Timeout.</param>
    /// <param name="message">A human-readable summary, safe to log (no raw payload content).</param>
    /// <param name="innerException">The underlying exception (e.g. an <see cref="HttpRequestException"/>), if any.</param>
    public ConnectorInvocationFailedException(ConnectorErrorCategory category, string message, Exception? innerException = null)
        : base(message, innerException ?? new InvalidOperationException(message))
    {
        Category = category;
    }
}
