// File: the Harness-side mirror of component-technical-specification.md §10's
// ToolInvocationResult, including the three-way error classification (Transient /
// TargetRejected / Timeout) §10's InvokeAsync Steps require ("classify the error... so the
// orchestrator's retry policy can react correctly"). See ToolInvocationRequest.cs's header for
// why this is a local mirror rather than a direct reference to the Toolkit's own assembly.

namespace AgentPlatform.AgentHarness.Application.Models;

/// <summary>
/// How a failed tool invocation should be treated by any retry policy above it — mirrors
/// component-technical-specification.md §10's classification requirement.
/// </summary>
public enum ToolInvocationErrorKind
{
    /// <summary>No error — <see cref="ToolInvocationResult.Succeeded"/> is <c>true</c>.</summary>
    None,

    /// <summary>A transient failure (network blip, momentary target unavailability) — safe to retry.</summary>
    Transient,

    /// <summary>The target explicitly rejected the action (e.g. validation failure) — retrying will not help.</summary>
    TargetRejected,

    /// <summary>The invocation exceeded its allotted time — may or may not be safe to retry, per the connector's own policy.</summary>
    Timeout,

    /// <summary>Refused before dispatch (not allowed, or malformed arguments); nothing was sent to any connector.</summary>
    Refused,

    /// <summary>The platform could not provide what the tool needs (for example no browser could be started): the agent run ends with <see cref="Dtos.HarnessOutcome.ToolPlatformFault"/> and the model never sees the error.</summary>
    PlatformFault,

    /// <summary>
    /// build-project-connections D4: the run's project has no usable link to the tool's connection (not linked, the operation is not allowed by a Selected link, or the login was replaced): like
    /// <see cref="PlatformFault"/> the call is recorded and the agent loop stops without telling the model, but the caller fails the node as Validation (never retried): neither the model nor a retry can fix a missing link.
    /// </summary>
    LinkRefused
}

/// <summary>
/// The result of one tool invocation through <see cref="Interfaces.IToolInvoker"/>, mirroring
/// component-technical-specification.md §10's <c>ToolInvocationResult</c> shape.
/// </summary>
/// <param name="ToolCallId">Matches the originating <see cref="Domain.ValueObjects.ParsedToolCall.ToolCallId"/>.</param>
/// <param name="Succeeded">Whether the invocation completed without error.</param>
/// <param name="ResultJson">
/// The tool's output, already trimmed/summarized at the connector per §10 — empty on failure.
/// </param>
/// <param name="ErrorKind">
/// The failure classification when <paramref name="Succeeded"/> is <c>false</c>; otherwise <see cref="ToolInvocationErrorKind.None"/>.
/// </param>
/// <param name="ErrorCode">
/// Optional typed signal: the stable machine code of the failure (for example LOGIN_REFUSED), set by the binding that produced the result so a caller (the delegated-call adapter) can tell the real cause
/// without parsing <paramref name="ResultJson"/>. Never a message, name or secret. Null when the binding sets none.
/// </param>
public sealed record ToolInvocationResult(string ToolCallId, bool Succeeded, string ResultJson, ToolInvocationErrorKind ErrorKind, string? ErrorCode = null);
