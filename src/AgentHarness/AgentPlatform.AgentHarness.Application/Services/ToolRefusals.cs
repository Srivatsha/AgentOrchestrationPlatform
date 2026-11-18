// File: ToolRefusals.cs
// Builds the structured "tool not allowed" body the Harness feeds back to the model, as data, when
// it requested a tool outside the pinned allow-list. Kept in one place so the Harness and the
// pinned-tool binding word refusals identically.

using System.Text.Json;

namespace AgentPlatform.AgentHarness.Application.Services;

/// <summary>Helpers that build structured refusal bodies for tool calls that never reached a connector.</summary>
public static class ToolRefusals
{
    private const int MaxEchoedNameLength = 100;

    /// <summary>
    /// Builds the JSON body for a tool name that is not on the allow-list.
    /// </summary>
    /// <param name="requestedName">The name the model asked for; echoed back truncated, as text only.</param>
    /// <param name="allowedNames">The names that are allowed, listed so the model can correct itself.</param>
    /// <returns>A compact JSON object <c>{"error":"tool_not_allowed",...}</c>.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Truncate the echoed name so a huge model-chosen string cannot bloat the context or the node output.
    /// 2. Serialize the error code, a fixed message, the truncated name and the allowed names.
    /// </remarks>
    public static string NotAllowedJson(string requestedName, IEnumerable<string> allowedNames)
    {
        var echoed = requestedName.Length > MaxEchoedNameLength ? requestedName[..MaxEchoedNameLength] : requestedName;
        return JsonSerializer.Serialize(new
        {
            error = "tool_not_allowed",
            message = "This tool is not available to this agent. Use only the tools listed in allowedTools.",
            tool = echoed,
            allowedTools = allowedNames.ToArray()
        });
    }

    /// <summary>
    /// Builds the JSON body for a tool call refused because the provider adapter flagged it malformed.
    /// </summary>
    /// <param name="requestedName">The tool the model asked for (may be empty); echoed back truncated, as text only.</param>
    /// <param name="reason">The adapter's reason code, such as <c>arguments_not_json</c>.</param>
    /// <returns>A compact JSON object <c>{"error":"tool_call_malformed",...}</c>.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Truncate the echoed name like <see cref="NotAllowedJson"/> does.
    /// 2. Serialize the error code, a fixed message and the reason code (a short fixed vocabulary, never model text).
    /// </remarks>
    public static string MalformedJson(string requestedName, string reason)
    {
        var echoed = requestedName.Length > MaxEchoedNameLength ? requestedName[..MaxEchoedNameLength] : requestedName;
        return JsonSerializer.Serialize(new
        {
            error = "tool_call_malformed",
            message = "The tool call was malformed (it needs an id, a tool name and arguments that are a JSON object); it was not executed.",
            tool = echoed,
            reason = reason.Length > 40 ? reason[..40] : reason
        });
    }

    /// <summary>
    /// Builds the JSON body for a tool call refused because a per-response or per-run cap was reached.
    /// </summary>
    /// <param name="requestedName">The tool the model asked for; echoed back truncated, as text only.</param>
    /// <param name="scope">Which cap was hit: <c>response</c> or <c>run</c>.</param>
    /// <param name="limit">The cap's value.</param>
    /// <returns>A compact JSON object <c>{"error":"tool_limit_exceeded",...}</c>.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Truncate the echoed name like <see cref="NotAllowedJson"/> does.
    /// 2. Serialize the error code, a fixed message, the scope and the limit.
    /// </remarks>
    public static string LimitExceededJson(string requestedName, string scope, int limit)
    {
        var echoed = requestedName.Length > MaxEchoedNameLength ? requestedName[..MaxEchoedNameLength] : requestedName;
        return JsonSerializer.Serialize(new
        {
            error = "tool_limit_exceeded",
            message = "Too many tool calls; this call was not executed.",
            tool = echoed,
            scope,
            limit
        });
    }
}
