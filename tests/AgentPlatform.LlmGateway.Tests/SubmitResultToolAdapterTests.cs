// File: SubmitResultToolAdapterTests.cs
// Agent contracts (ADR 0002): the built-in submit_result tool goes through BOTH real provider adapters as an ordinary LlmToolDefinition. The input schema is the shared
// envelope with the agent's output schema inside "result" (nested under $defs when it uses references). Each test feeds an adapter a recorded provider response (no live
// call, no key) and inspects the exact request body: the tool is offered in the provider's native shape with the whole composed schema intact, and the model's
// submit_result call comes back as a normalized tool call whose arguments text is the envelope the Harness validates.
// HONEST SCOPE: like the other adapter tests, this proves the request and response shapes the public API documentation describes, not behaviour against the live services.

using System.Net;
using System.Text.Json;

using AgentPlatform.AgentContracts;
using AgentPlatform.LlmGateway.Application.Dtos;
using AgentPlatform.LlmGateway.Infrastructure.ExternalServices;
using AgentPlatform.LlmGateway.Tests.Fakes;

using Microsoft.Extensions.Logging.Abstractions;

using Xunit;

namespace AgentPlatform.LlmGateway.Tests;

/// <summary>submit_result through the Anthropic and OpenAI adapters.</summary>
public sealed class SubmitResultToolAdapterTests
{
    private const string OutputSchema = """
        {"type":"object","properties":{"lines":{"type":"array","items":{"$ref":"#/$defs/line"}},"total":{"type":"number"}},"required":["lines","total"],
         "$defs":{"line":{"type":"object","properties":{"amount":{"type":"number"}},"required":["amount"]}}}
        """;

    private static LlmToolDefinition SubmitTool() =>
        new(ResultEnvelopeSchema.ToolName, ResultEnvelopeSchema.ToolDescription, ResultEnvelopeSchema.BuildSubmitInputSchema(OutputSchema));

    private static LlmRequest Request() =>
        new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "deep-reasoning", new[] { new LlmMessage("system", "You are an extractor."), new LlmMessage("user", "{\"text\":\"Invoice 7\"}") })
        { Tools = new[] { SubmitTool() } };

    private static FakeHttpMessageHandler Responding(string body) =>
        new(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json") });

    private const string Envelope = "{\"status\":\"succeeded\",\"summary\":\"Done.\",\"result\":{\"lines\":[{\"amount\":5}],\"total\":5}}";

    /// <summary>The composed tool name is accepted by every provider, and its schema is a valid schema this platform can enforce.</summary>
    [Fact]
    public void ToolDefinition_IsProviderSafe_AndItsSchemaIsEnforceable()
    {
        var tool = SubmitTool();
        Assert.True(LlmToolDefinition.IsValidName(tool.Name));
        Assert.Empty(JsonSchemaValidator.Default.ValidateSchemaDocument(tool.InputSchemaJson));
        Assert.Empty(JsonSchemaValidator.Default.Validate(tool.InputSchemaJson, Envelope));
        Assert.NotEmpty(JsonSchemaValidator.Default.Validate(tool.InputSchemaJson, "{\"status\":\"succeeded\",\"summary\":\"x\",\"result\":{\"lines\":[{\"amount\":\"five\"}],\"total\":5}}"));
    }

    /// <summary>Anthropic: submit_result goes out as tools[].input_schema with the envelope and the nested result schema intact, and a tool_use of it comes back as a normalized call.</summary>
    [Fact]
    public async Task Anthropic_OffersSubmitResult_AndParsesItsCall()
    {
        var handler = Responding("{\"content\":[{\"type\":\"tool_use\",\"id\":\"toolu_9\",\"name\":\"submit_result\",\"input\":" + Envelope + "}],\"stop_reason\":\"tool_use\",\"usage\":{\"input_tokens\":30,\"output_tokens\":12}}");
        var client = new AnthropicMessagesLlmProviderClient(new HttpClient(handler) { BaseAddress = new Uri("https://api.anthropic.com") }, NullLogger<AnthropicMessagesLlmProviderClient>.Instance);

        var response = await client.CompleteAsync(Request(), default);

        var tool = JsonDocument.Parse(handler.LastRequestBody!).RootElement.GetProperty("tools")[0];
        Assert.Equal("submit_result", tool.GetProperty("name").GetString());
        var schema = tool.GetProperty("input_schema");
        Assert.Equal("object", schema.GetProperty("type").GetString());
        Assert.Equal("#/$defs/agentResult", schema.GetProperty("properties").GetProperty("result").GetProperty("$ref").GetString());
        Assert.Equal("#/$defs/agentResult/$defs/line", schema.GetProperty("$defs").GetProperty("agentResult").GetProperty("properties").GetProperty("lines").GetProperty("items").GetProperty("$ref").GetString());
        Assert.Contains("status", schema.GetProperty("required").EnumerateArray().Select(r => r.GetString()));

        var calls = JsonDocument.Parse(response.ToolCallsJson!).RootElement;
        Assert.Equal("submit_result", calls[0].GetProperty("name").GetString());
        Assert.Empty(JsonSchemaValidator.Default.Validate(SubmitTool().InputSchemaJson, calls[0].GetProperty("argumentsJson").GetString()!));
    }

    /// <summary>OpenAI: submit_result goes out as tools[].function.parameters, and a tool call of it comes back as a normalized call whose arguments text validates.</summary>
    [Fact]
    public async Task OpenAi_OffersSubmitResult_AndParsesItsCall()
    {
        var arguments = JsonSerializer.Serialize(Envelope);
        var handler = Responding("{\"choices\":[{\"message\":{\"role\":\"assistant\",\"content\":null,\"tool_calls\":[{\"id\":\"call_9\",\"type\":\"function\",\"function\":{\"name\":\"submit_result\",\"arguments\":" + arguments + "}}]},\"finish_reason\":\"tool_calls\"}],\"usage\":{\"prompt_tokens\":30,\"completion_tokens\":12}}");
        var client = new OpenAiChatCompletionsLlmProviderClient(new HttpClient(handler) { BaseAddress = new Uri("https://api.openai.com") }, NullLogger<OpenAiChatCompletionsLlmProviderClient>.Instance);

        var response = await client.CompleteAsync(Request(), default);

        var tool = JsonDocument.Parse(handler.LastRequestBody!).RootElement.GetProperty("tools")[0];
        Assert.Equal("function", tool.GetProperty("type").GetString());
        Assert.Equal("submit_result", tool.GetProperty("function").GetProperty("name").GetString());
        var parameters = tool.GetProperty("function").GetProperty("parameters");
        Assert.Equal("#/$defs/agentResult", parameters.GetProperty("properties").GetProperty("result").GetProperty("$ref").GetString());
        Assert.Equal("number", parameters.GetProperty("$defs").GetProperty("agentResult").GetProperty("properties").GetProperty("total").GetProperty("type").GetString());

        var calls = JsonDocument.Parse(response.ToolCallsJson!).RootElement;
        Assert.Equal("submit_result", calls[0].GetProperty("name").GetString());
        Assert.Empty(JsonSchemaValidator.Default.Validate(SubmitTool().InputSchemaJson, calls[0].GetProperty("argumentsJson").GetString()!));
    }
}
