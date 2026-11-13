// File: tests for NormalizedJsonToolCallParser - proves the parser correctly distinguishes a
// final answer from a tool-call request, and that swapping to a different parser implementation
// (the OCP seam component-technical-specification.md §8 names explicitly) is exactly the kind of
// change these tests are scoped to, not something AgentHarnessService itself needs touched for.

using AgentPlatform.AgentHarness.Application.Models;
using AgentPlatform.AgentHarness.Infrastructure.ToolCallParsing;
using Xunit;

namespace AgentPlatform.AgentHarness.Tests;

/// <summary>Tests for <see cref="NormalizedJsonToolCallParser"/>.</summary>
public class ToolCallParserTests
{
    /// <summary>Proves a response with no tool-call payload is parsed as a final answer, carrying the assistant's text through unchanged.</summary>
    [Fact]
    public void Parse_WithNoToolCallPayload_ReturnsFinalAnswer()
    {
        var parser = new NormalizedJsonToolCallParser();
        var response = new LlmResponse("The answer is 42.", null, new TokenUsage(10, 5), false);

        var result = parser.Parse(response);

        Assert.True(result.IsFinalAnswer);
        Assert.Equal("The answer is 42.", result.FinalAnswerText);
        Assert.Empty(result.ToolCalls);
    }

    /// <summary>Proves a single-call payload is deserialized into exactly one <c>ParsedToolCall</c> with its id/name/arguments carried through correctly.</summary>
    [Fact]
    public void Parse_WithToolCallPayload_ReturnsNormalizedToolCalls()
    {
        var parser = new NormalizedJsonToolCallParser();
        var payload = "[{\"id\":\"call-1\",\"name\":\"lookup\",\"argumentsJson\":\"{\\\"q\\\":\\\"weather\\\"}\"}]";
        var response = new LlmResponse(null, payload, new TokenUsage(10, 5), false);

        var result = parser.Parse(response);

        Assert.False(result.IsFinalAnswer);
        var call = Assert.Single(result.ToolCalls);
        Assert.Equal("call-1", call.ToolCallId);
        Assert.Equal("lookup", call.ToolName);
        Assert.Equal("{\"q\":\"weather\"}", call.ArgumentsJson);
    }

    /// <summary>Proves a multi-call payload parses every call, preserving their original order.</summary>
    [Fact]
    public void Parse_WithMultipleToolCalls_ReturnsAllOfThemInOrder()
    {
        var parser = new NormalizedJsonToolCallParser();
        var payload = "[{\"id\":\"call-1\",\"name\":\"lookup\",\"argumentsJson\":\"{}\"}," +
                      "{\"id\":\"call-2\",\"name\":\"search\",\"argumentsJson\":\"{}\"}]";
        var response = new LlmResponse(null, payload, new TokenUsage(10, 5), false);

        var result = parser.Parse(response);

        Assert.Equal(2, result.ToolCalls.Count);
        Assert.Equal("call-1", result.ToolCalls[0].ToolCallId);
        Assert.Equal("call-2", result.ToolCalls[1].ToolCallId);
    }

    /// <summary>
    /// Guards against the exact case-sensitivity bug build-workflow-registry's own
    /// CronTriggerTests/WebhookTriggerTests already documented finding with System.Text.Json's
    /// default case-sensitive matching — a PascalCase payload must still parse correctly.
    /// </summary>
    [Fact]
    public void Parse_IsCaseInsensitiveToPayloadPropertyNames()
    {
        var parser = new NormalizedJsonToolCallParser();
        var payload = "[{\"Id\":\"call-1\",\"Name\":\"lookup\",\"ArgumentsJson\":\"{}\"}]";
        var response = new LlmResponse(null, payload, new TokenUsage(10, 5), false);

        var result = parser.Parse(response);

        var call = Assert.Single(result.ToolCalls);
        Assert.Equal("call-1", call.ToolCallId);
    }

    /// <summary>Proves the id filled in for a call that has none never equals an id the model supplied in the same response.</summary>
    [Fact]
    public void Parse_FilledIdForAMissingId_NeverCollidesWithAModelSuppliedId()
    {
        var parser = new NormalizedJsonToolCallParser();
        var payload = "[{\"name\":\"lookup\",\"argumentsJson\":\"{}\"},{\"id\":\"call-1\",\"name\":\"lookup\",\"argumentsJson\":\"{}\"}]";

        var result = parser.Parse(new LlmResponse(null, payload, new TokenUsage(1, 1), false));

        Assert.Equal(2, result.ToolCalls.Select(c => c.ToolCallId).Distinct().Count());
        Assert.Equal("call-1", result.ToolCalls[1].ToolCallId);
    }
}
