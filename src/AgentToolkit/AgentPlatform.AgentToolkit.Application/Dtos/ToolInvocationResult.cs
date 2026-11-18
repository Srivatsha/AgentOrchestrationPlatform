// File: ToolInvocationResult.cs
// Use-case output shape for IToolConnector.InvokeAsync. Carries the classified error category
// directly on the result (rather than only as a thrown exception) so a caller that just wants to
// branch on outcome - e.g. the future orchestrator's retry policy - never needs to catch/parse
// an exception type to get the one field it actually needs.

using AgentPlatform.AgentToolkit.Domain.Enums;

namespace AgentPlatform.AgentToolkit.Application.Dtos;

/// <summary>
/// The outcome of one <see cref="Interfaces.IToolConnector.InvokeAsync"/> call: either a
/// successful, already-trimmed output, or a classified failure.
/// </summary>
public sealed record ToolInvocationResult
{
    /// <summary>Whether the invocation succeeded.</summary>
    public required bool Success { get; init; }

    /// <summary>The (possibly trimmed) structured output, as JSON. Null on failure.</summary>
    public string? OutputJson { get; init; }

    /// <summary>Whether <see cref="OutputJson"/> was truncated from a larger raw capture.</summary>
    public bool WasTruncated { get; init; }

    /// <summary>Why the invocation failed, for the orchestrator's retry policy. Null on success.</summary>
    public ConnectorErrorCategory? ErrorCategory { get; init; }

    /// <summary>A human-readable failure summary, safe to log (never raw credentials or full payload content). Null on success.</summary>
    public string? ErrorMessage { get; init; }

    /// <summary>Builds a successful result.</summary>
    /// <param name="outputJson">The trimmed, structured output as JSON.</param>
    /// <param name="wasTruncated">Whether the underlying raw content had to be truncated to produce <paramref name="outputJson"/>.</param>
    /// <returns>A <see cref="ToolInvocationResult"/> with <see cref="Success"/> set to <c>true</c>.</returns>
    public static ToolInvocationResult Ok(string outputJson, bool wasTruncated) =>
        new() { Success = true, OutputJson = outputJson, WasTruncated = wasTruncated };

    /// <summary>Builds a failed result.</summary>
    /// <param name="category">The classification the orchestrator's retry policy should act on.</param>
    /// <param name="errorMessage">A human-readable summary, safe to log.</param>
    /// <returns>A <see cref="ToolInvocationResult"/> with <see cref="Success"/> set to <c>false</c>.</returns>
    public static ToolInvocationResult Failure(ConnectorErrorCategory category, string errorMessage) =>
        new() { Success = false, ErrorCategory = category, ErrorMessage = errorMessage };
}
