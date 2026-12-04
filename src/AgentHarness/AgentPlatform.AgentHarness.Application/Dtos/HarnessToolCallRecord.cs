// File: HarnessToolCallRecord.cs
// One tool call the model requested during an agent run, as the Harness saw and handled it. Carried
// on HarnessResult so the caller can record it (after capping and redaction) in the node's output.

namespace AgentPlatform.AgentHarness.Application.Dtos;

/// <summary>What happened to one requested tool call.</summary>
/// <param name="Iteration">The 1-based iteration (LLM call) that requested it.</param>
/// <param name="ToolCallId">The model's id for the call.</param>
/// <param name="ToolName">The tool name the model asked for (untrusted text).</param>
/// <param name="ArgumentsJson">The raw arguments the model sent (untrusted; the caller must cap and redact before recording).</param>
/// <param name="Succeeded">Whether the call ran and succeeded.</param>
/// <param name="Refused">True when the call was refused before dispatch: not on the allow-list, or malformed arguments.</param>
/// <param name="ResultJson">The structured result fed back to the model (the tool output, or the refusal/error body).</param>
/// <param name="ErrorCode">The typed failure code the binding reported (see ToolInvocationResult.ErrorCode), or null. Lets the Runner classify a failed delegated call without parsing JSON.</param>
public sealed record HarnessToolCallRecord(
    int Iteration,
    string ToolCallId,
    string ToolName,
    string ArgumentsJson,
    bool Succeeded,
    bool Refused,
    string ResultJson,
    string? ErrorCode = null);
