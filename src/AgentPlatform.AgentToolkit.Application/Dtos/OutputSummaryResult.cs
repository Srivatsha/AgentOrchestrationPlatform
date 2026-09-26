// File: OutputSummaryResult.cs
// Output shape for IOutputSummarizer.Summarize - kept as its own small record so a connector can
// read both the trimmed content and whether truncation happened without a tuple's positional
// ambiguity.

namespace AgentPlatform.AgentToolkit.Application.Dtos;

/// <summary>
/// The result of trimming a connector's raw captured output to a bounded size.
/// </summary>
/// <param name="Content">The (possibly trimmed) content, safe to include in a <c>ToolInvocationResult</c>.</param>
/// <param name="WasTruncated">Whether <paramref name="Content"/> is shorter than the original raw capture.</param>
/// <param name="OriginalLength">The original, untrimmed content's length in characters — kept even when not truncated, so callers can log/telemetry the real size regardless of outcome.</param>
public sealed record OutputSummaryResult(string Content, bool WasTruncated, int OriginalLength);
