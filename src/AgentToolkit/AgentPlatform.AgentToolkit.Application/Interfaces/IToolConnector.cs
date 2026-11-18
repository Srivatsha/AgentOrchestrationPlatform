// File: IToolConnector.cs
// The base lifecycle contract every connector implements, verbatim from
// component-technical-specification.md §10's Core contracts block. This file exists on its own,
// separate from ISupportsScreenshot.cs, because the two are independently versioned per the
// spec's own ISP rationale: a connector that never supports screenshots must not be forced to
// depend on (or stub out) screenshot-capture surface area.

using AgentPlatform.AgentToolkit.Application.Dtos;

namespace AgentPlatform.AgentToolkit.Application.Interfaces;

/// <summary>
/// Base lifecycle every connector implements, regardless of target technology. The Runner/
/// Harness manage any <see cref="IToolConnector"/> uniformly through this contract alone,
/// including timeout and retry wrapping around <see cref="InvokeAsync"/> — a connector never
/// needs to be special-cased by its concrete type.
/// </summary>
public interface IToolConnector
{
    /// <summary>The connector's unique type key (e.g. "HttpApi", "web.playwright", "mainframe.tn3270") — matches connectors.ConnectorRegistry.ConnectorType.</summary>
    string ConnectorType { get; }

    /// <summary>
    /// Attaches this connector instance to an already-open session for the current run.
    /// </summary>
    /// <param name="session">
    /// The session handle Agent Runtime already established for this run and target type. The
    /// connector rides this session rather than opening its own out-of-band connection — see
    /// this component's "Do not" list.
    /// </param>
    /// <param name="ct">Cancellation for the connect handshake.</param>
    /// <exception cref="Domain.Exceptions.ConnectorAlreadyConnectedException">Thrown if this instance is already connected to a session.</exception>
    /// <exception cref="Domain.Exceptions.SessionNotUsableException">Thrown if the session is inactive or does not carry the connection payload this connector type requires.</exception>
    /// <remarks>
    /// Steps:
    /// 1. Obtain the session handle for this run from Agent Runtime (never open a parallel
    ///    out-of-band connection with its own credentials).
    /// 2. Perform any connector-specific handshake — for the HTTP/API connector, this means
    ///    reading the session's <c>HttpConnectionInfo</c> payload (base address, any
    ///    already-checked-out authorization header) rather than acquiring credentials itself.
    /// </remarks>
    Task ConnectAsync(ISessionHandle session, CancellationToken ct);

    /// <summary>
    /// Performs one tool call against the connected target and returns a structured,
    /// already-trimmed result.
    /// </summary>
    /// <param name="request">The tool call's correlation identifiers and typed arguments (as JSON).</param>
    /// <param name="ct">Cancellation for the invocation.</param>
    /// <returns>
    /// A <see cref="ToolInvocationResult"/> that is always trimmed/summarized per this
    /// connector's output-size policy before it is returned — raw multi-KB payloads are never
    /// passed back verbatim (trim at the source, not in the Harness).
    /// </returns>
    /// <exception cref="Domain.Exceptions.ConnectorNotConnectedException">Thrown if called before <see cref="ConnectAsync"/> completes or after <see cref="DisconnectAsync"/> runs.</exception>
    /// <remarks>
    /// Steps:
    /// 1. Deserialize the tool call's typed arguments from <c>request.ArgumentsJson</c>.
    /// 2. Perform the action against the connected target.
    /// 3. Capture and return structured output, trimmed/summarized per the connector's
    ///    configured output-size policy.
    /// 4. On failure, classify the error (Transient / TargetRejected / Timeout) into
    ///    <c>ToolInvocationResult.ErrorCategory</c> so the orchestrator's retry policy can react
    ///    correctly — a raw, uncategorized exception never escapes this method.
    /// </remarks>
    Task<ToolInvocationResult> InvokeAsync(ToolInvocationRequest request, CancellationToken ct);

    /// <summary>
    /// Tears down this connector instance's attachment to its session. Does not close the
    /// session itself (Agent Runtime owns that) — only releases this connector's own
    /// connector-specific state (e.g. a pooled HttpClient reference).
    /// </summary>
    Task DisconnectAsync();
}
