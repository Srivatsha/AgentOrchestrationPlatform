// File: ResultSubmissionTests.cs
// Proof of the structured-result ending of an agent run (ADR 0002, agent contracts) in the REAL Harness loop (real parser, assembler and context store) with a
// scripted model and the REAL JSON Schema validator behind the submission delegate: a valid submit_result ends the turn; an invalid one gets exactly one
// repair attempt (the problems come back as a tool message) and then ends the run as ResultInvalid; a text-only answer uses the same single repair attempt;
// submit_result counts toward the per-response and per-node caps and the iteration ceiling, is never dispatched to the tool binding, and a run without a
// submission contract behaves exactly as before.

using System.Text.Json;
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
using Xunit;

namespace AgentPlatform.AgentHarness.Tests;

/// <summary>The submit_result ending, its single repair attempt, the caps and backward compatibility.</summary>
public class ResultSubmissionTests
{
    private const string OutputSchema = "{\"type\":\"object\",\"properties\":{\"total\":{\"type\":\"number\"}},\"required\":[\"total\"],\"additionalProperties\":false}";

    /// <summary>A binding that counts dispatches and allows only the names it was given.</summary>
    private sealed class CountingBinding : IToolBinding
    {
        /// <summary>Creates the binding.</summary>
        /// <param name="allowed">The allowed tool names.</param>
        public CountingBinding(params string[] allowed) => AllowedToolNames = allowed;

        /// <inheritdoc />
        public IReadOnlyCollection<string> AllowedToolNames { get; }

        /// <summary>How many calls reached the binding.</summary>
        public int Calls { get; private set; }

        /// <inheritdoc />
        public Task<ToolInvocationResult> InvokeAsync(ToolInvocationRequest request, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult(new ToolInvocationResult(request.ToolCallId, true, "{\"bound\":true}", ToolInvocationErrorKind.None));
        }
    }

    /// <summary>A compactor that never changes the context.</summary>
    private sealed class PassThroughCompactor : IContextCompactor
    {
        /// <inheritdoc />
        public Task<AgentContext> CompactAsync(AgentContext context, TokenBudget budget) => Task.FromResult(context);
    }

    /// <summary>One scripted call: a name and its arguments object as JSON text.</summary>
    private sealed record Call(string Name, string ArgumentsJson);

    /// <summary>Builds a response carrying the calls, with ids unique across the script.</summary>
    private static LlmResponse Calls(int response, params Call[] calls) => new(
        null,
        JsonSerializer.Serialize(calls.Select((c, i) => new { id = $"r{response}c{i}", name = c.Name, argumentsJson = c.ArgumentsJson })),
        new TokenUsage(5, 5),
        false);

    /// <summary>A submit_result call with the given envelope JSON.</summary>
    private static Call Submit(string envelopeJson) => new(ResultEnvelopeSchema.ToolName, envelopeJson);

    /// <summary>A good envelope for <see cref="OutputSchema"/>.</summary>
    private const string Good = "{\"status\":\"succeeded\",\"summary\":\"Done.\",\"result\":{\"total\":12.5}}";

    /// <summary>An envelope whose result breaks <see cref="OutputSchema"/> (total is text).</summary>
    private const string Bad = "{\"status\":\"succeeded\",\"summary\":\"Done.\",\"result\":{\"total\":\"twelve\"}}";

    /// <summary>A final-text response.</summary>
    private static LlmResponse Text(string text = "all done") => new(text, null, new TokenUsage(5, 5), false);

    /// <summary>Builds the real harness over the scripted model.</summary>
    private static AgentHarnessService Harness(ScriptedLlmClient llm) => new(
        new InMemoryContextStore(), new PassThroughCompactor(), new CacheFriendlyPromptAssembler(), llm,
        new NormalizedJsonToolCallParser(), new FakeToolInvoker(),
        Options.Create(new AgentHarnessOptions { MaxToolCallIterations = 50 }), new NullTestLogger<AgentHarnessService>());

    /// <summary>Counts validations and uses the real envelope validator.</summary>
    private sealed class Probe
    {
        /// <summary>How many submissions were validated.</summary>
        public int Validations { get; private set; }

        /// <summary>The submission contract over the real validator.</summary>
        public HarnessResultSubmission Contract(int maxRepairs = 1) => new(
            ResultEnvelopeSchema.ToolName,
            (json, _) =>
            {
                Validations++;
                return Task.FromResult(ResultEnvelopeSchema.ToLines(ResultEnvelopeSchema.Validate(JsonSchemaValidator.Default, OutputSchema, json)));
            },
            maxRepairs);
    }

    /// <summary>Builds an agent request (with or without the submission contract).</summary>
    private static HarnessRequest Request(IToolBinding binding, HarnessResultSubmission? submission, int perResponse = 8, int perNode = 32, int iterations = 10) => new(
        Guid.NewGuid(), "node-1", Guid.NewGuid(), "You are an agent.", "Do it.",
        new[] { "{\"name\":\"lookup\"}", "{\"name\":\"submit_result\"}" },
        TokenBudget.Create(100_000, 1000), new HarnessAgentOptions(binding, null, iterations, perResponse, perNode, submission));

    /// <summary>A valid submission ends the turn at once, is recorded, and is never dispatched to the binding.</summary>
    [Fact]
    public async Task ValidSubmission_EndsTheTurn_AndIsNotDispatched()
    {
        var llm = new ScriptedLlmClient(new[] { Calls(0, Submit(Good)) });
        var binding = new CountingBinding("lookup");
        var probe = new Probe();

        var result = await Harness(llm).RunTurnAsync(Request(binding, probe.Contract()), default);

        Assert.Equal(HarnessOutcome.ResultSubmitted, result.Outcome);
        Assert.Equal(Good, result.SubmittedResultJson);
        Assert.Equal(1, result.IterationsUsed);
        Assert.Equal(1, llm.CallCount);
        Assert.Equal(0, binding.Calls);
        var record = Assert.Single(result.ToolCalls!);
        Assert.Equal("submit_result", record.ToolName);
        Assert.True(record.Succeeded);
    }

    /// <summary>One invalid submission gets one repair attempt: the problems reach the model as a tool message, and a corrected submission then succeeds.</summary>
    [Fact]
    public async Task InvalidThenValid_RepairAttemptSucceeds()
    {
        var llm = new ScriptedLlmClient(new[] { Calls(0, Submit(Bad)), Calls(1, Submit(Good)) });
        var probe = new Probe();

        var result = await Harness(llm).RunTurnAsync(Request(new CountingBinding("lookup"), probe.Contract()), default);

        Assert.Equal(HarnessOutcome.ResultSubmitted, result.Outcome);
        Assert.Equal(Good, result.SubmittedResultJson);
        Assert.Equal(2, llm.CallCount);
        Assert.Equal(2, probe.Validations);
        var toolMessage = Assert.Single(llm.ReceivedRequests[1].Messages!, m => m.Role == PromptMessageRole.Tool);
        Assert.Contains("invalid_result", toolMessage.Content);
        Assert.Contains("$.result.total", toolMessage.Content);
        Assert.True(toolMessage.IsToolError);
        Assert.False(result.ToolCalls![0].Succeeded);
        Assert.True(result.ToolCalls![1].Succeeded);
    }

    /// <summary>Invalid twice: the run ends ResultInvalid after exactly one repair attempt (two model calls), with the last problems.</summary>
    [Fact]
    public async Task InvalidTwice_EndsResultInvalid_AfterExactlyOneRepair()
    {
        var llm = new ScriptedLlmClient(new[] { Calls(0, Submit(Bad)), Calls(1, Submit(Bad)), Calls(2, Submit(Good)) });
        var probe = new Probe();

        var result = await Harness(llm).RunTurnAsync(Request(new CountingBinding("lookup"), probe.Contract()), default);

        Assert.Equal(HarnessOutcome.ResultInvalid, result.Outcome);
        Assert.Equal(2, llm.CallCount);
        Assert.Equal(2, probe.Validations);
        Assert.Null(result.SubmittedResultJson);
        Assert.Contains(result.ResultErrors!, e => e.StartsWith("$.result.total", StringComparison.Ordinal));
    }

    /// <summary>A text-only answer uses the one repair attempt: the model is reminded with a user turn, and a valid submission then succeeds.</summary>
    [Fact]
    public async Task TextAnswer_ThenValid_Succeeds_AndTheReminderReachedTheModel()
    {
        var llm = new ScriptedLlmClient(new[] { Text(), Calls(1, Submit(Good)) });

        var result = await Harness(llm).RunTurnAsync(Request(new CountingBinding("lookup"), new Probe().Contract()), default);

        Assert.Equal(HarnessOutcome.ResultSubmitted, result.Outcome);
        Assert.Equal(2, llm.CallCount);
        var second = llm.ReceivedRequests[1].Messages!;
        Assert.Contains(second, m => m.Role == PromptMessageRole.User && m.Content.Contains("must finish by calling the submit_result tool", StringComparison.Ordinal));
    }

    /// <summary>Text twice, or text then an invalid submission, ends ResultInvalid: the single repair attempt is shared.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TextThenFailure_EndsResultInvalid(bool secondIsInvalidSubmission)
    {
        var llm = new ScriptedLlmClient(new[] { Text(), secondIsInvalidSubmission ? Calls(1, Submit(Bad)) : Text("still text"), Calls(2, Submit(Good)) });

        var result = await Harness(llm).RunTurnAsync(Request(new CountingBinding("lookup"), new Probe().Contract()), default);

        Assert.Equal(HarnessOutcome.ResultInvalid, result.Outcome);
        Assert.Equal(2, llm.CallCount);
        Assert.NotEmpty(result.ResultErrors!);
    }

    /// <summary>Calls made before the submission in the same response still run; the submission then ends the turn.</summary>
    [Fact]
    public async Task ToolCallThenSubmit_InOneResponse_RunsTheToolThenEnds()
    {
        var llm = new ScriptedLlmClient(new[] { Calls(0, new Call("lookup", "{}"), Submit(Good)) });
        var binding = new CountingBinding("lookup");

        var result = await Harness(llm).RunTurnAsync(Request(binding, new Probe().Contract()), default);

        Assert.Equal(HarnessOutcome.ResultSubmitted, result.Outcome);
        Assert.Equal(1, binding.Calls);
        Assert.Equal(2, result.ToolCalls!.Count);
    }

    /// <summary>submit_result counts toward the per-node cap: with a cap of 1 spent on a lookup, the submission is refused as over the cap and the run ends at the iteration ceiling.</summary>
    [Fact]
    public async Task SubmitCountsTowardThePerNodeCap()
    {
        var llm = new ScriptedLlmClient(new[] { Calls(0, new Call("lookup", "{}")), Calls(1, Submit(Good)), Calls(2, Submit(Good)) });
        var binding = new CountingBinding("lookup");
        var probe = new Probe();

        var result = await Harness(llm).RunTurnAsync(Request(binding, probe.Contract(), perResponse: 1, perNode: 1, iterations: 4), default);

        Assert.Equal(HarnessOutcome.MaxIterationsExceeded, result.Outcome);
        Assert.Equal(1, binding.Calls);
        Assert.Equal(0, probe.Validations);
        Assert.All(result.ToolCalls!.Skip(1), c => Assert.True(c.Refused && c.ResultJson.Contains("tool_limit_exceeded", StringComparison.Ordinal)));
    }

    /// <summary>submit_result counts toward the per-response cap: the third call of a response with a cap of 2 is refused even when it is the submission.</summary>
    [Fact]
    public async Task SubmitCountsTowardThePerResponseCap()
    {
        var llm = new ScriptedLlmClient(new[]
        {
            Calls(0, new Call("lookup", "{}"), new Call("lookup", "{}"), Submit(Good)),
            Calls(1, Submit(Good))
        });
        var probe = new Probe();

        var result = await Harness(llm).RunTurnAsync(Request(new CountingBinding("lookup"), probe.Contract(), perResponse: 2, perNode: 50), default);

        Assert.Equal(HarnessOutcome.ResultSubmitted, result.Outcome);
        Assert.Equal(2, llm.CallCount);
        Assert.Equal(1, probe.Validations);
        Assert.Contains(result.ToolCalls!, c => c.Refused && c.ToolName == "submit_result");
    }

    /// <summary>The iteration ceiling still bounds the run: with a ceiling of 1, an invalid submission cannot be repaired.</summary>
    [Fact]
    public async Task IterationCeiling_BoundsTheRepair()
    {
        var llm = new ScriptedLlmClient(new[] { Calls(0, Submit(Bad)), Calls(1, Submit(Good)) });

        var result = await Harness(llm).RunTurnAsync(Request(new CountingBinding("lookup"), new Probe().Contract(), iterations: 1), default);

        Assert.Equal(HarnessOutcome.MaxIterationsExceeded, result.Outcome);
        Assert.Equal(1, llm.CallCount);
    }

    /// <summary>A malformed submit_result call is refused as malformed (not validated) like any malformed call.</summary>
    [Fact]
    public async Task MalformedSubmission_IsRefusedWithoutValidation()
    {
        var malformed = new LlmResponse(
            null,
            "[{\"id\":\"m1\",\"name\":\"submit_result\",\"argumentsJson\":\"nope\",\"malformed\":\"arguments_not_object\"}]",
            new TokenUsage(5, 5),
            false);
        var llm = new ScriptedLlmClient(new[] { malformed, Calls(1, Submit(Good)) });
        var probe = new Probe();

        var result = await Harness(llm).RunTurnAsync(Request(new CountingBinding("lookup"), probe.Contract()), default);

        Assert.Equal(HarnessOutcome.ResultSubmitted, result.Outcome);
        Assert.Equal(1, probe.Validations);
        Assert.True(result.ToolCalls![0].Refused);
    }

    /// <summary>Without a submission contract nothing changes: a final text answer is the answer, and submit_result is just an unknown tool name.</summary>
    [Fact]
    public async Task WithoutContract_FreeTextEndingIsUnchanged()
    {
        var textLlm = new ScriptedLlmClient(new[] { Text("plain answer") });
        var plain = await Harness(textLlm).RunTurnAsync(Request(new CountingBinding("lookup"), null), default);
        Assert.Equal(HarnessOutcome.FinalAnswer, plain.Outcome);
        Assert.Equal("plain answer", plain.FinalAnswerText);

        var llm = new ScriptedLlmClient(new[] { Calls(0, Submit(Good)), Text("then text") });
        var unknown = await Harness(llm).RunTurnAsync(Request(new CountingBinding("lookup"), null), default);
        Assert.Equal(HarnessOutcome.FinalAnswer, unknown.Outcome);
        Assert.True(unknown.ToolCalls![0].Refused);
        Assert.Contains("tool_not_allowed", unknown.ToolCalls[0].ResultJson, StringComparison.Ordinal);
    }

    /// <summary>The rejection sent back to the model never repeats the submitted value, so a secret placed in a rejected result is not echoed into the transcript.</summary>
    [Fact]
    public async Task RejectionMessage_DoesNotEchoTheSubmittedValue()
    {
        const string secret = "sk-live-NEVER-ECHO-THIS";
        var leaking = "{\"status\":\"succeeded\",\"summary\":\"Done.\",\"result\":{\"total\":\"" + secret + "\"}}";
        var llm = new ScriptedLlmClient(new[] { Calls(0, Submit(leaking)), Calls(1, Submit(Good)) });

        await Harness(llm).RunTurnAsync(Request(new CountingBinding("lookup"), new Probe().Contract()), default);

        var toolMessage = Assert.Single(llm.ReceivedRequests[1].Messages!, m => m.Role == PromptMessageRole.Tool);
        Assert.DoesNotContain(secret, toolMessage.Content, StringComparison.Ordinal);
    }
}
