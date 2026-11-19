// File: StarterAgentHarnessKit.cs
// Shared kit for the starter agent contract tests (build-starter-agents, revision 1). It composes the REAL Agent Harness (real prompt assembler, real
// tool-call parser, real in-memory context store) over a scripted model, and builds the submit_result contract exactly the way AgentInvokeNodeExecutor
// does: the submit tool schema is ResultEnvelopeSchema.BuildSubmitInputSchema(template output schema), it is the LAST tool offered, and every submission
// is validated with ResultEnvelopeSchema.Validate against the template's own output schema with one repair attempt. The only stand-ins are the model
// (scripted) and the tool binding (records the calls and returns a canned tool result), so a test proves what the template's instructions and
// schemas do inside the real loop without a database or a real model.

using System.Text.Json;
using AgentPlatform.AgentCatalog.Application.Templates;
using AgentPlatform.AgentContracts;
using AgentPlatform.AgentHarness.Application.Dtos;
using AgentPlatform.AgentHarness.Application.Interfaces;
using AgentPlatform.AgentHarness.Application.Models;
using AgentPlatform.AgentHarness.Application.Options;
using AgentPlatform.AgentHarness.Application.Services;
using AgentPlatform.AgentHarness.Domain.Entities;
using AgentPlatform.AgentHarness.Domain.ValueObjects;
using AgentPlatform.AgentHarness.Infrastructure.ContextManagement;
using AgentPlatform.AgentHarness.Infrastructure.PromptAssembly;
using AgentPlatform.AgentHarness.Infrastructure.ToolCallParsing;
using AgentPlatform.AgentHarness.Tests.Fakes;
using Microsoft.Extensions.Options;

namespace AgentPlatform.AgentCatalog.Tests.Contract;

/// <summary>Composes the real Harness over a scripted model for one template; see the file header.</summary>
internal static class StarterAgentHarnessKit
{
    /// <summary>One scripted tool call: a name and its arguments object as JSON text.</summary>
    /// <param name="Name">The tool name.</param>
    /// <param name="ArgumentsJson">The arguments object as JSON text.</param>
    public sealed record ScriptedCall(string Name, string ArgumentsJson);

    /// <summary>What one scripted run produced.</summary>
    /// <param name="Result">The Harness result.</param>
    /// <param name="Llm">The scripted model, holding every request it received.</param>
    /// <param name="Binding">The tool binding, holding every tool call that reached it.</param>
    /// <param name="Validations">How many submissions were validated.</param>
    public sealed record Run(HarnessResult Result, ScriptedLlmClient Llm, RecordingBinding Binding, int Validations);

    /// <summary>A tool binding that allows only the template's tool names, records every call and answers with one canned result.</summary>
    public sealed class RecordingBinding : IToolBinding
    {
        private readonly string _resultJson;

        /// <summary>Creates the binding.</summary>
        /// <param name="allowed">The tool names the template lists.</param>
        /// <param name="resultJson">The JSON every call returns.</param>
        public RecordingBinding(IReadOnlyCollection<string> allowed, string resultJson)
        {
            AllowedToolNames = allowed;
            _resultJson = resultJson;
        }

        /// <inheritdoc />
        public IReadOnlyCollection<string> AllowedToolNames { get; }

        /// <summary>Every call that reached the binding, in order.</summary>
        public List<ToolInvocationRequest> Calls { get; } = new();

        /// <summary>Records the call and returns the canned result.</summary>
        /// <param name="request">The call.</param>
        /// <param name="ct">Ignored.</param>
        /// <returns>A successful result carrying the canned JSON.</returns>
        public Task<ToolInvocationResult> InvokeAsync(ToolInvocationRequest request, CancellationToken ct)
        {
            Calls.Add(request);
            return Task.FromResult(new ToolInvocationResult(request.ToolCallId, true, _resultJson, ToolInvocationErrorKind.None));
        }
    }

    /// <summary>A compactor that never changes the context.</summary>
    private sealed class PassThroughCompactor : IContextCompactor
    {
        /// <inheritdoc />
        public Task<AgentContext> CompactAsync(AgentContext context, TokenBudget budget) => Task.FromResult(context);
    }

    /// <summary>Builds scripted model response number <paramref name="response"/> carrying the calls, with call ids unique across the script.</summary>
    /// <param name="response">The response index.</param>
    /// <param name="calls">The tool calls the model makes.</param>
    /// <returns>The scripted response.</returns>
    public static LlmResponse Calls(int response, params ScriptedCall[] calls) => new(
        null,
        JsonSerializer.Serialize(calls.Select((c, i) => new { id = $"r{response}c{i}", name = c.Name, argumentsJson = c.ArgumentsJson })),
        new TokenUsage(5, 5),
        false);

    /// <summary>Builds scripted model response number <paramref name="response"/> as one submit_result call.</summary>
    /// <param name="response">The response index.</param>
    /// <param name="envelopeJson">The envelope JSON the model submits.</param>
    /// <returns>The scripted response.</returns>
    public static LlmResponse Submit(int response, string envelopeJson) => Calls(response, new ScriptedCall(ResultEnvelopeSchema.ToolName, envelopeJson));

    /// <summary>Builds a submit_result envelope.</summary>
    /// <param name="status">The envelope status (succeeded, needs_review or failed).</param>
    /// <param name="resultJson">The result JSON, or null to leave the result out (allowed only for failed).</param>
    /// <param name="issuesJson">The issues array JSON, or null for none.</param>
    /// <returns>The envelope JSON.</returns>
    public static string Envelope(string status, string? resultJson, string? issuesJson = null) =>
        "{\"status\":" + JsonSerializer.Serialize(status) + ",\"summary\":\"Done.\""
        + (resultJson is null ? string.Empty : ",\"result\":" + resultJson)
        + (issuesJson is null ? string.Empty : ",\"issues\":" + issuesJson) + "}";

    /// <summary>Runs the real Harness for a template with a scripted model.</summary>
    /// <param name="template">The shipped template (its instructions, tools and output schema are used as a real agent version would).</param>
    /// <param name="taskInput">The task input text.</param>
    /// <param name="script">The scripted model responses, in call order.</param>
    /// <param name="toolResultJson">What the template's tool returns when called (default an empty object).</param>
    /// <returns>The run, with the model's requests, the tool calls and the validation count.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Offer the template's tools as schemas, then the submit_result tool last (built from the template output schema), and add the same output-contract
    ///    paragraph the node executor adds to the instructions.
    /// 2. Compose the real Harness and a submission contract whose validation is the real envelope validator against the template output schema (one repair).
    /// 3. Run one turn and return everything the test may assert on.
    /// </remarks>
    public static async Task<Run> RunAsync(AgentTemplate template, string taskInput, IReadOnlyList<LlmResponse> script, string? toolResultJson = null)
    {
        var schemas = new List<string>();
        foreach (var tool in template.MinimumTools)
        {
            using var inputSchema = JsonDocument.Parse(tool.InputSchemaJson);
            schemas.Add(JsonSerializer.Serialize(new { name = tool.ToolName, description = tool.Description, input_schema = inputSchema.RootElement }));
        }

        using var submitSchema = JsonDocument.Parse(ResultEnvelopeSchema.BuildSubmitInputSchema(template.OutputSchemaJson));
        schemas.Add(JsonSerializer.Serialize(new { name = ResultEnvelopeSchema.ToolName, description = ResultEnvelopeSchema.ToolDescription, input_schema = submitSchema.RootElement }));
        var instructions = template.Instructions + "\n\nOutput contract: when you have finished, call the " + ResultEnvelopeSchema.ToolName
            + " tool exactly once with your result, and never answer in plain text.";

        var llm = new ScriptedLlmClient(script);
        var harness = new AgentHarnessService(
            new InMemoryContextStore(), new PassThroughCompactor(), new CacheFriendlyPromptAssembler(), llm,
            new NormalizedJsonToolCallParser(), new FakeToolInvoker(),
            Options.Create(new AgentHarnessOptions { MaxToolCallIterations = 50 }), new NullTestLogger<AgentHarnessService>());
        var binding = new RecordingBinding(template.MinimumTools.Select(t => t.ToolName).ToArray(), toolResultJson ?? "{}");
        var validations = 0;
        var submission = new HarnessResultSubmission(
            ResultEnvelopeSchema.ToolName,
            (json, _) =>
            {
                validations++;
                return Task.FromResult(ResultEnvelopeSchema.ToLines(ResultEnvelopeSchema.Validate(JsonSchemaValidator.Default, template.OutputSchemaJson, json)));
            });
        var request = new HarnessRequest(
            Guid.NewGuid(), "node-1", Guid.NewGuid(), instructions, taskInput, schemas,
            TokenBudget.Create(100_000, 1000),
            new HarnessAgentOptions(binding, null, template.Limits.MaxIterations, template.Limits.MaxToolCallsPerResponse, template.Limits.MaxToolCallsPerNode, submission));

        var result = await harness.RunTurnAsync(request, default);
        return new Run(result, llm, binding, validations);
    }
}
