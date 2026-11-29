// File: AgentContractsExecutorTests.cs
// Behavioural tests of agent contracts (ADR 0002) in the agent.invoke executor, against the REAL composition root: the real Agent Catalog over SQL Server (agents and
// tools created and published through the real writers by two users), the real Harness loop, the real LLM Gateway pipeline, and the real JSON Schema validator.
// The only double is the scripted model (ScriptedContractProvider), because no provider key exists here; it records everything the model was offered, so tests can
// prove what reached it (the submit_result tool, the typed input, nothing at all when the input was invalid). Covers: the envelope exposed as node output, repair then
// success, repair then Validation failure with no retry, needs_review as a successful step, status failed, caps counting, input validation before any model call,
// schema-less backward compatibility, artifact reference checks, reserved tool name, and that a result is never logged.
// Queue step 16: runs in the fixed Test Main tenant (AgentInvokeTestSupport.CreateWorldAsync) as its fixed Maker and Checker; every name it creates carries the tst- prefix.

namespace AgentPlatform.AgentRunner.Tests.Integration;

using System.Text.Json;
using AgentPlatform.AgentCatalog.Application.Models;
using AgentPlatform.AgentHarness.Application.Interfaces;
using AgentPlatform.Observability.Application.Interfaces;
using AgentPlatform.AgentRunner.Application.Bindings;
using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentRunner.Application.Models;
using AgentPlatform.AgentRunner.Domain.Enums;
using AgentPlatform.AgentRunner.Infrastructure.DependencyInjection;
using AgentPlatform.AgentRunner.Infrastructure.AgentInvoke;
using AgentPlatform.AgentRunner.Infrastructure.NodeExecutors;
using AgentPlatform.AgentRunner.Tests.TestSupport;
using AgentPlatform.AgentToolkit.Application.Interfaces;
using AgentPlatform.Artifacts.Application.Interfaces;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;
using ISessionProvider = AgentPlatform.AgentRuntime.Application.Interfaces.ISessionProvider;
using static AgentPlatform.AgentRunner.Tests.TestSupport.AgentInvokeTestSupport;
using static AgentPlatform.AgentRunner.Tests.TestSupport.ScriptedContractProvider;

/// <summary>agent.invoke with input and output contracts.</summary>
public sealed class AgentContractsExecutorTests
{
    private const string GetConfig = "{\"method\":\"GET\",\"url\":\"https://api.github.com/search/repositories\"}";

    /// <summary>The pieces of one test.</summary>
    private sealed class Rig : IAsyncDisposable
    {
        public required World World { get; init; }

        public required AgentInvokeNodeExecutor Executor { get; init; }

        public required ScriptedContractProvider Llm { get; init; }

        public required RecordingConnectorRegistry Registry { get; init; }

        public required CollectingLoggerProvider Logs { get; init; }

        public required ServiceProvider Provider { get; init; }

        public ValueTask DisposeAsync() => Provider.DisposeAsync();
    }

    /// <summary>Builds the real composition with the scripted model and recording tool doubles.</summary>
    private static async Task<Rig> BuildAsync(ScriptedContractProvider llm, Dictionary<string, string?>? settings = null, World? existingWorld = null)
    {
        var world = existingWorld ?? await CreateWorldAsync();
        var registry = new RecordingConnectorRegistry();
        var logs = new CollectingLoggerProvider();
        var configuration = new ConfigurationBuilder()
            .AddConfiguration(BuildConfiguration("http://localhost:1"))
            .AddInMemoryCollection(settings ?? new Dictionary<string, string?>())
            .Build();
        var services = new ServiceCollection();
        services.AddLogging(builder => builder.AddDebug().AddProvider(logs));
        services.AddTestHostEnvironment("Development"); // SE-D04: the Runner reads its environment from IHostEnvironment only
        services.AddAgentRunnerInfrastructureCore(configuration, "Development");
        ScriptedContractProvider.Replace(services, llm);
        services.AddSingleton<IConnectorRegistry>(registry);
        services.AddSingleton<ISessionProvider>(new RecordingSessionProvider());
        var provider = services.BuildServiceProvider();
        return new Rig
        {
            World = world,
            Executor = provider.GetServices<INodeExecutor>().OfType<AgentInvokeNodeExecutor>().Single(),
            Llm = llm,
            Registry = registry,
            Logs = logs,
            Provider = provider,
        };
    }

    /// <summary>Builds an agent.invoke node context.</summary>
    private static NodeContext Node(Guid runId, Guid tenantId, Guid agentId, Guid versionId, params (string Key, string Value)[] more) =>
        new(runId, tenantId, "extract", "agent.invoke",
            more.ToDictionary(p => p.Key, p => p.Value).Concat(new Dictionary<string, string> { ["AgentId"] = agentId.ToString(), ["AgentVersionId"] = versionId.ToString() }).ToDictionary(p => p.Key, p => p.Value),
            NodeVisitCount: 1, PreviousOutputPayloadJson: null, ExternalEventPayloadJson: null);

    private static JsonElement OutputOf(NodeResult result) => JsonDocument.Parse(result.OutputPayloadJson!).RootElement;

    /// <summary>Creates the AP document extractor: input and output schemas, no tools.</summary>
    private static async Task<(Guid AgentId, Guid VersionId, Guid RunId)> ExtractorAsync(Rig rig, string instructions = "Extract the invoice fields.") =>
        await WithRunAsync(rig, await CreateAgentAsync(rig.World, instructions, null, 5, 8000, Array.Empty<Guid>(), inputSchemaJson: ApContractFixtures.ExtractorInput, outputSchemaJson: ApContractFixtures.ExtractorOutput));

    private static async Task<(Guid AgentId, Guid VersionId, Guid RunId)> WithRunAsync(Rig rig, (Guid AgentId, Guid VersionId) agent) =>
        (agent.AgentId, agent.VersionId, await SeedRunAsync(rig.World.TenantId));

    private const string Input = "{\"text\":\"Invoice INV-10234 from Acme Industrial Supply, total 594 USD\"}";

    /// <summary>A valid submit_result ends the step; the envelope is exposed as output.status, result, summary, artifacts, evidence, issues and confidence, and typed bindings resolve against it.</summary>
    [Fact]
    public async Task ValidSubmission_ExposesTheEnvelope_AndTypedBindingsResolve()
    {
        await using var rig = await BuildAsync(new ScriptedContractProvider(Submit(ApContractFixtures.Envelope(ApContractFixtures.ExtractorResultValid))));
        var (agentId, versionId, runId) = await ExtractorAsync(rig);

        var result = await rig.Executor.ExecuteAsync(Node(runId, rig.World.TenantId, agentId, versionId, ("InputBindingsResolved", Input), ("InputBindings", Input)), default);

        Assert.Equal(NodeExecutionStatus.Succeeded, result.Status);
        var output = OutputOf(result);
        Assert.Equal("succeeded", output.GetProperty("status").GetString());
        Assert.Equal(594, output.GetProperty("result").GetProperty("total").GetInt32());
        Assert.Equal("Extracted the invoice.", output.GetProperty("summary").GetString());
        Assert.Equal(0, output.GetProperty("artifacts").GetArrayLength());
        Assert.Equal(0, output.GetProperty("evidence").GetArrayLength());
        Assert.Equal(0, output.GetProperty("issues").GetArrayLength());
        Assert.Equal(0.9, output.GetProperty("confidence").GetDouble());
        Assert.Equal("Extracted the invoice.", output.GetProperty("turnText").GetString());
        Assert.Equal(0, output.GetProperty("toolCallCount").GetInt32());
        Assert.Empty(output.GetProperty("toolCalls").EnumerateArray());
        Assert.Equal("Extracted the invoice.", result.OutputSummary);

        // The model was offered submit_result (last), whose schema is the envelope with the extractor's result schema nested (it uses $defs), and the validated input as the user message.
        var request = Assert.Single(rig.Llm.Received);
        var tool = request.Tools!.Last();
        Assert.Equal("submit_result", tool.Name);
        using var schema = JsonDocument.Parse(tool.InputSchemaJson);
        Assert.Equal("#/$defs/agentResult", schema.RootElement.GetProperty("properties").GetProperty("result").GetProperty("$ref").GetString());
        Assert.Contains(request.Messages, m => m.Role == "user" && m.Content == Input);
        Assert.Contains(request.Messages, m => m.Role == "system" && m.Content.Contains("Extract the invoice fields.", StringComparison.Ordinal) && m.Content.Contains("submit_result", StringComparison.Ordinal));

        // Typed bindings read the exposed envelope, the way the next node's mapping will.
        var scope = new BindingScope(null, new Dictionary<string, RetainedOutput> { ["extract"] = BindingResolver.Retain(result.OutputPayloadJson) }, new Dictionary<string, AssetBindingValue>(), null);
        Assert.True(BindingResolver.TryResolveJson("{{nodes.extract.output.result.total}}", scope, out var total, out var error), error);
        Assert.Equal("594", total);
        Assert.True(BindingResolver.TryResolveJson("{{nodes.extract.output.result.lines[0].amount}}", scope, out var amount, out error), error);
        Assert.Equal("502", amount);
        Assert.True(BindingResolver.TryResolveJson("{{nodes.extract.output.status}}", scope, out var status, out error), error);
        Assert.Equal("\"succeeded\"", status);
    }

    /// <summary>needs_review is a SUCCESSFUL step with output.status = needs_review and its issues exposed: nothing routes it automatically.</summary>
    [Fact]
    public async Task NeedsReview_IsASuccessfulStep()
    {
        var envelope = "{\"status\":\"needs_review\",\"result\":" + ApContractFixtures.ExtractorResultValid
            + ",\"summary\":\"Total differs from the PO.\",\"issues\":[{\"code\":\"TOTAL_MISMATCH\",\"message\":\"Total differs.\",\"field\":\"total\"}],\"evidence\":[{\"kind\":\"source\",\"note\":\"page 1\"}],\"confidence\":0.4}";
        await using var rig = await BuildAsync(new ScriptedContractProvider(Submit(envelope)));
        var (agentId, versionId, runId) = await ExtractorAsync(rig);

        var result = await rig.Executor.ExecuteAsync(Node(runId, rig.World.TenantId, agentId, versionId, ("InputBindingsResolved", Input)), default);

        Assert.Equal(NodeExecutionStatus.Succeeded, result.Status);
        Assert.Equal(NodeOutcome.Succeeded, result.GetRoutingOutcome());
        var output = OutputOf(result);
        Assert.Equal("needs_review", output.GetProperty("status").GetString());
        Assert.Equal("TOTAL_MISMATCH", output.GetProperty("issues")[0].GetProperty("code").GetString());
        Assert.Equal("total", output.GetProperty("issues")[0].GetProperty("field").GetString());
        Assert.Equal("source", output.GetProperty("evidence")[0].GetProperty("kind").GetString());
    }

    /// <summary>An agent that reports status failed fails the node with the ToolFailure category, and the envelope is still in the output.</summary>
    [Fact]
    public async Task StatusFailed_MapsToToolFailure()
    {
        const string envelope = "{\"status\":\"failed\",\"summary\":\"The document was unreadable.\",\"issues\":[{\"code\":\"UNREADABLE\",\"message\":\"Scan too dark.\"}]}";
        await using var rig = await BuildAsync(new ScriptedContractProvider(Submit(envelope)));
        var (agentId, versionId, runId) = await ExtractorAsync(rig);

        var result = await rig.Executor.ExecuteAsync(Node(runId, rig.World.TenantId, agentId, versionId, ("InputBindingsResolved", Input)), default);

        Assert.Equal(NodeExecutionStatus.Failed, result.Status);
        Assert.Equal(NodeErrorCategory.ToolFailure, result.ErrorCategory);
        var output = OutputOf(result);
        Assert.Equal("failed", output.GetProperty("status").GetString());
        Assert.Equal("UNREADABLE", output.GetProperty("issues")[0].GetProperty("code").GetString());
        Assert.Equal(JsonValueKind.Null, output.GetProperty("result").ValueKind);
    }

    /// <summary>One invalid submission gets one repair attempt (the problems reach the model as a tool message), and a corrected one succeeds.</summary>
    [Fact]
    public async Task InvalidThenValid_RepairSucceeds()
    {
        await using var rig = await BuildAsync(new ScriptedContractProvider(
            Submit(ApContractFixtures.Envelope(ApContractFixtures.ExtractorResultInvalid)),
            Submit(ApContractFixtures.Envelope(ApContractFixtures.ExtractorResultValid))));
        var (agentId, versionId, runId) = await ExtractorAsync(rig);

        var result = await rig.Executor.ExecuteAsync(Node(runId, rig.World.TenantId, agentId, versionId, ("InputBindingsResolved", Input)), default);

        Assert.Equal(NodeExecutionStatus.Succeeded, result.Status);
        Assert.Equal(2, rig.Llm.CallCount);
        var repair = rig.Llm.Received[1].Messages.Single(m => m.Role == "tool");
        Assert.True(repair.IsToolError);
        Assert.Contains("$.result.total", repair.Content, StringComparison.Ordinal);
        Assert.Contains("$.result.currency", repair.Content, StringComparison.Ordinal);
        Assert.Equal(594, OutputOf(result).GetProperty("result").GetProperty("total").GetInt32());
    }

    /// <summary>Invalid twice: the step fails with Validation (never retried by the policy), after exactly one repair attempt, and the output lists the problems (paths, not values).</summary>
    [Fact]
    public async Task InvalidTwice_FailsValidation_AfterOneRepair()
    {
        await using var rig = await BuildAsync(new ScriptedContractProvider(
            Submit(ApContractFixtures.Envelope(ApContractFixtures.ExtractorResultInvalid)),
            Submit(ApContractFixtures.Envelope(ApContractFixtures.ExtractorResultInvalid)),
            Submit(ApContractFixtures.Envelope(ApContractFixtures.ExtractorResultValid))));
        var (agentId, versionId, runId) = await ExtractorAsync(rig);

        var result = await rig.Executor.ExecuteAsync(Node(runId, rig.World.TenantId, agentId, versionId, ("InputBindingsResolved", Input)), default);

        Assert.Equal(NodeExecutionStatus.Failed, result.Status);
        Assert.Equal(NodeErrorCategory.Validation, result.ErrorCategory);
        Assert.Contains("not retried", result.ErrorMessage, StringComparison.Ordinal);
        Assert.Equal(2, rig.Llm.CallCount);
        var errors = OutputOf(result).GetProperty("validationErrors").EnumerateArray().Select(e => e.GetString()!).ToList();
        Assert.Contains(errors, e => e.StartsWith("$.result.total", StringComparison.Ordinal));
        Assert.DoesNotContain(errors, e => e.Contains("594", StringComparison.Ordinal));
    }

    /// <summary>Security review probe: a submitted result with a DUPLICATE key must not crash the executor (an unhandled exception here would fail the activity and could be retried and billed again).</summary>
    [Fact]
    public async Task DuplicateKeyInResult_DoesNotCrashTheExecutor()
    {
        var withDuplicate = "{\"total\":1," + ApContractFixtures.ExtractorResultValid.Substring(1);
        await using var rig = await BuildAsync(new ScriptedContractProvider(Submit(ApContractFixtures.Envelope(withDuplicate))));
        var (agentId, versionId, runId) = await ExtractorAsync(rig);

        var result = await rig.Executor.ExecuteAsync(Node(runId, rig.World.TenantId, agentId, versionId, ("InputBindingsResolved", Input)), default);

        Assert.Equal(NodeExecutionStatus.Succeeded, result.Status);
    }

    /// <summary>Plain text instead of submit_result uses the same single repair attempt, and a second text answer fails Validation.</summary>
    [Fact]
    public async Task TextInsteadOfSubmit_IsRepairedOnce_ThenFails()
    {
        await using var rig = await BuildAsync(new ScriptedContractProvider(Say("It is 594."), Say("Still 594.")));
        var (agentId, versionId, runId) = await ExtractorAsync(rig);

        var result = await rig.Executor.ExecuteAsync(Node(runId, rig.World.TenantId, agentId, versionId, ("InputBindingsResolved", Input)), default);

        Assert.Equal(NodeErrorCategory.Validation, result.ErrorCategory);
        Assert.Equal(2, rig.Llm.CallCount);
        Assert.Contains(rig.Llm.Received[1].Messages, m => m.Role == "user" && m.Content.Contains("must finish by calling the submit_result tool", StringComparison.Ordinal));
    }

    /// <summary>An input that does not satisfy the input schema fails with Validation BEFORE any model call (zero calls), whatever the way it is wrong; the failure names fields, not values.</summary>
    [Theory]
    [InlineData("{}")]
    [InlineData("{\"text\":5}")]
    [InlineData("{\"text\":\"Invoice\",\"extra\":1}")]
    [InlineData("{\"documentRef\":\"https://example.com/x.pdf\"}")]
    public async Task InvalidInput_FailsBeforeAnyModelCall(string inputJson)
    {
        await using var rig = await BuildAsync(new ScriptedContractProvider(Submit(ApContractFixtures.Envelope(ApContractFixtures.ExtractorResultValid))));
        var (agentId, versionId, runId) = await ExtractorAsync(rig);

        var result = await rig.Executor.ExecuteAsync(Node(runId, rig.World.TenantId, agentId, versionId, ("InputBindingsResolved", inputJson), ("InputBindings", inputJson)), default);

        Assert.Equal(NodeExecutionStatus.Failed, result.Status);
        Assert.Equal(NodeErrorCategory.Validation, result.ErrorCategory);
        Assert.Contains("input schema", result.ErrorMessage, StringComparison.Ordinal);
        Assert.Equal(0, rig.Llm.CallCount);
    }

    /// <summary>No InputBindings and no usable TaskInput is a Validation failure with no model call; a TaskInput that is a JSON object is accepted as the input; literal InputBindings run.</summary>
    [Fact]
    public async Task InputSources_AreInputBindingsOrAJsonObjectTaskInput()
    {
        await using var rig = await BuildAsync(new ScriptedContractProvider(Submit(ApContractFixtures.Envelope(ApContractFixtures.ExtractorResultValid))));
        var (agentId, versionId, runId) = await ExtractorAsync(rig);

        var none = await rig.Executor.ExecuteAsync(Node(runId, rig.World.TenantId, agentId, versionId, ("TaskInput", "just some words")), default);
        Assert.Equal(NodeErrorCategory.Validation, none.ErrorCategory);
        Assert.Equal(0, rig.Llm.CallCount);

        var unresolved = await rig.Executor.ExecuteAsync(Node(runId, rig.World.TenantId, agentId, versionId, ("InputBindings", "{\"text\":\"{{input.x}}\"}")), default);
        Assert.Equal(NodeErrorCategory.Validation, unresolved.ErrorCategory);
        Assert.Equal(0, rig.Llm.CallCount);

        var viaTask = await rig.Executor.ExecuteAsync(Node(runId, rig.World.TenantId, agentId, versionId, ("TaskInput", Input)), default);
        Assert.Equal(NodeExecutionStatus.Succeeded, viaTask.Status);

        var literal = await rig.Executor.ExecuteAsync(Node(runId, rig.World.TenantId, agentId, versionId, ("InputBindings", "{\"text\":\"Invoice\"}")), default);
        Assert.Equal(NodeExecutionStatus.Succeeded, literal.Status);
        Assert.Equal(2, rig.Llm.CallCount);
        Assert.Contains(rig.Llm.Received[1].Messages, m => m.Role == "user" && m.Content == "{\"text\":\"Invoice\"}");
    }

    /// <summary>InputBindings on an agent version with no input schema is refused (it would be silently ignored otherwise), with no model call.</summary>
    [Fact]
    public async Task InputBindings_OnASchemaLessAgent_AreRefused()
    {
        await using var rig = await BuildAsync(new ScriptedContractProvider(Say("hi")));
        var (agentId, versionId) = await CreateAgentAsync(rig.World, "Plain.", null, 5, 8000, Array.Empty<Guid>());
        var runId = await SeedRunAsync(rig.World.TenantId);

        var result = await rig.Executor.ExecuteAsync(Node(runId, rig.World.TenantId, agentId, versionId, ("InputBindings", "{\"a\":1}")), default);

        Assert.Equal(NodeErrorCategory.Validation, result.ErrorCategory);
        Assert.Equal(0, rig.Llm.CallCount);
    }

    /// <summary>A schema-less agent keeps today's behaviour exactly (free-text ending, no submit_result offered, instructions and input unchanged) and its output only GAINS fields.</summary>
    [Fact]
    public async Task SchemaLessAgent_IsBackwardCompatible_AndOutputOnlyGainsFields()
    {
        await using var rig = await BuildAsync(new ScriptedContractProvider(Say("plain answer")));
        var (agentId, versionId) = await CreateAgentAsync(rig.World, "You are plain.", null, 5, 8000, Array.Empty<Guid>());
        var runId = await SeedRunAsync(rig.World.TenantId);

        var result = await rig.Executor.ExecuteAsync(Node(runId, rig.World.TenantId, agentId, versionId, ("TaskInput", "Say something.")), default);

        Assert.Equal(NodeExecutionStatus.Succeeded, result.Status);
        var request = Assert.Single(rig.Llm.Received);
        Assert.True(request.Tools is null || request.Tools.Count == 0);
        Assert.Contains(request.Messages, m => m.Role == "system" && m.Content == "You are plain.");
        Assert.Contains(request.Messages, m => m.Role == "user" && m.Content == "Say something.");

        var output = OutputOf(result);
        foreach (var name in new[] { "agentId", "agentVersionId", "agentName", "versionNumber", "turnText", "iterationsUsed", "toolCallCount", "refusedToolCalls", "toolCalls" })
        {
            Assert.True(output.TryGetProperty(name, out _), name);
        }

        Assert.Equal("plain answer", output.GetProperty("turnText").GetString());
        Assert.Equal("plain answer", result.OutputSummary);
        Assert.Equal("plain answer", output.GetProperty("text").GetString());
        Assert.Equal("succeeded", output.GetProperty("status").GetString());
        Assert.Equal("plain answer", output.GetProperty("result").GetProperty("text").GetString());
    }

    /// <summary>submit_result counts toward the tool-call caps: with a per-node cap of 1 spent on a lookup the submission is refused (the run ends on its iteration limit); with a cap of 2 it succeeds.</summary>
    [Fact]
    public async Task SubmitResult_CountsTowardTheToolCallCaps()
    {
        var toolName = string.Empty; // the unique name of the lookup tool, known once the tool exists
        await using var rig = await BuildAsync(new ScriptedContractProvider((request, _) => request.Messages.Any(m => m.Role == "tool")
            ? Submit(ApContractFixtures.Envelope(ApContractFixtures.ExtractorResultValid))
            : Call(toolName, "{\"q\":\"x\"}")));
        var (toolId, tool) = await CreateToolAsync(rig.World, "lookup_items", GetConfig, QuerySchema);
        toolName = NameOf(toolId);
        var tight = await CreateAgentAsync(rig.World, "Look up then answer.", null, 4, 8000, new[] { tool }, caps: new AgentToolCallLimits(1, 1), inputSchemaJson: ApContractFixtures.ExtractorInput, outputSchemaJson: ApContractFixtures.ExtractorOutput);
        var runId = await SeedRunAsync(rig.World.TenantId);

        var refused = await rig.Executor.ExecuteAsync(Node(runId, rig.World.TenantId, tight.AgentId, tight.AgentVersionId, ("InputBindingsResolved", Input)), default);

        Assert.Equal(NodeExecutionStatus.Failed, refused.Status);
        Assert.Equal(NodeErrorCategory.Validation, refused.ErrorCategory);
        Assert.Contains("iteration limit", refused.ErrorMessage, StringComparison.Ordinal);
        Assert.Equal(1, rig.Registry.Connector.Invocations.Count);
        var refusedOutput = OutputOf(refused);
        Assert.Equal(1, refusedOutput.GetProperty("toolCallCount").GetInt32() - refusedOutput.GetProperty("refusedToolCalls").GetInt32());
        Assert.All(refusedOutput.GetProperty("toolCalls").EnumerateArray().Skip(1), c => Assert.Contains("tool_limit_exceeded", c.GetProperty("result").GetString(), StringComparison.Ordinal));

        var roomy = await CreateAgentAsync(rig.World, "Look up then answer.", null, 4, 8000, new[] { tool }, caps: new AgentToolCallLimits(2, 2), inputSchemaJson: ApContractFixtures.ExtractorInput, outputSchemaJson: ApContractFixtures.ExtractorOutput);
        var ok = await rig.Executor.ExecuteAsync(Node(runId, rig.World.TenantId, roomy.AgentId, roomy.AgentVersionId, ("InputBindingsResolved", Input)), default);
        Assert.Equal(NodeExecutionStatus.Succeeded, ok.Status);
        var okOutput = OutputOf(ok);
        Assert.Equal(1, okOutput.GetProperty("toolCallCount").GetInt32());
        Assert.Equal(toolName, okOutput.GetProperty("toolCalls")[0].GetProperty("toolName").GetString());
    }

    /// <summary>
    /// A pinned tool may not be named submit_result: the catalog refuses it at draft save (S9) and at publish. The run-time refusal in the executor stays as a second layer for legacy
    /// data, but SQL triggers (published versions are immutable) make that path unreachable in a test.
    /// </summary>
    [Fact]
    public async Task ReservedToolName_IsRefusedForAnAgentWithAnOutputSchema()
    {
        // Tool names are unique per tenant and a published tool cannot be deleted, so the literal reserved name is taken only while the version is saved and published, by
        // renaming a tst- tool row (the tool row is not immutable; the version keeps the name it was saved under, and the cleanup script finds the tool by its tst- name), in Test
        // Isolation under its lock so that no other process can hold the same name at the same time.
        await using var isolation = await SqlTestSupport.RowSet.LockAsync(FixedTestData.TestIsolation);
        await using var rig = await BuildAsync(new ScriptedContractProvider(Say("x")), existingWorld: await CreateLockedWorldAsync(isolation));
        var toolId = await rig.World.Author.Tools.CreateToolAsync(new AgentPlatform.AgentCatalog.Application.Models.CreateToolRequest(null, rig.World.ToolName("submit_result"), "A tool with the reserved name."), default);
        Guid savedTool;
        await DefinitionRig.ExecAsync("UPDATE agents.Tools SET Name = N'submit_result' WHERE ToolId = @T", ("@T", toolId));
        try
        {
            savedTool = await rig.World.Author.Tools.SaveDraftVersionAsync(
                toolId, new AgentPlatform.AgentCatalog.Application.Models.ToolDraft("HttpApi", GetConfig, QuerySchema, AgentPlatform.AgentCatalog.Domain.Enums.ToolSideEffect.ReadOnly, "HttpApi", "invoke"), default);
            var rowVersion = (await rig.World.Approver.ToolReader.GetVersionsAsync(rig.World.TenantId, new[] { savedTool }, default)).Single().RowVersion;
            await rig.World.Approver.Tools.PublishToolVersionAsync(savedTool, rowVersion);
        }
        finally
        {
            await DefinitionRig.ExecAsync("UPDATE agents.Tools SET Name = @N WHERE ToolId = @T", ("@N", rig.World.ToolName("submit_result")), ("@T", toolId));
        }

        var refusedAtSave = await Assert.ThrowsAsync<AgentPlatform.AgentCatalog.Domain.Exceptions.AgentCatalogValidationException>(
            () => CreateAgentAsync(rig.World, "x", null, 4, 8000, new[] { savedTool }, outputSchemaJson: ApContractFixtures.ExtractorOutput));
        Assert.Equal("TOOL_NAME_RESERVED", refusedAtSave.Code);

        Assert.Equal(0, rig.Llm.CallCount);
    }

    /// <summary>An output-only schema gives a free-text input and a typed output; an input-only schema validates the input and ends in free text.</summary>
    [Fact]
    public async Task OutputOnlyAndInputOnly_ContractsWorkIndependently()
    {
        var outputOnly = "{\"type\":\"object\",\"properties\":{\"label\":{\"type\":\"string\"}},\"required\":[\"label\"],\"additionalProperties\":false}";
        await using var rig = await BuildAsync(new ScriptedContractProvider((request, _) => request.Tools?.Any(t => t.Name == "submit_result") == true
            ? Submit("{\"status\":\"succeeded\",\"summary\":\"Labelled.\",\"result\":{\"label\":\"invoice\"}}")
            : Say("free text")));
        var outAgent = await CreateAgentAsync(rig.World, "Classify.", null, 4, 8000, Array.Empty<Guid>(), outputSchemaJson: outputOnly);
        var inAgent = await CreateAgentAsync(rig.World, "Echo.", null, 4, 8000, Array.Empty<Guid>(), inputSchemaJson: ApContractFixtures.ExtractorInput);
        var runId = await SeedRunAsync(rig.World.TenantId);

        var typedOut = await rig.Executor.ExecuteAsync(Node(runId, rig.World.TenantId, outAgent.AgentId, outAgent.AgentVersionId, ("TaskInput", "Is this an invoice?")), default);
        Assert.Equal("invoice", OutputOf(typedOut).GetProperty("result").GetProperty("label").GetString());
        Assert.Contains(rig.Llm.Received[0].Messages, m => m.Role == "user" && m.Content == "Is this an invoice?");

        var typedIn = await rig.Executor.ExecuteAsync(Node(runId, rig.World.TenantId, inAgent.AgentId, inAgent.AgentVersionId, ("InputBindingsResolved", Input)), default);
        Assert.Equal(NodeExecutionStatus.Succeeded, typedIn.Status);
        Assert.Equal("free text", OutputOf(typedIn).GetProperty("turnText").GetString());
        Assert.Equal("free text", OutputOf(typedIn).GetProperty("result").GetProperty("text").GetString());
        Assert.True(rig.Llm.Received[1].Tools is null || rig.Llm.Received[1].Tools!.All(t => t.Name != "submit_result"));
    }

    /// <summary>A result is never logged: a distinctive value in a submitted result (accepted or rejected) appears in no log line.</summary>
    [Fact]
    public async Task ResultContent_IsNeverLogged()
    {
        const string marker = "SECRET-VENDOR-MARKER-9f3a21";
        var accepted = ApContractFixtures.ExtractorResultValid.Replace("Acme Industrial Supply", marker, StringComparison.Ordinal);
        var rejected = ApContractFixtures.ExtractorResultInvalid.Replace("Acme Industrial Supply", marker, StringComparison.Ordinal);
        await using var rig = await BuildAsync(new ScriptedContractProvider(
            Submit(ApContractFixtures.Envelope(rejected)), Submit(ApContractFixtures.Envelope(rejected)),
            Submit(ApContractFixtures.Envelope(accepted))));
        var (agentId, versionId, runId) = await ExtractorAsync(rig);

        var failed = await rig.Executor.ExecuteAsync(Node(runId, rig.World.TenantId, agentId, versionId, ("InputBindingsResolved", Input)), default);
        Assert.Equal(NodeExecutionStatus.Failed, failed.Status);
        var ok = await rig.Executor.ExecuteAsync(Node(runId, rig.World.TenantId, agentId, versionId, ("InputBindingsResolved", Input)), default);
        Assert.Equal(NodeExecutionStatus.Succeeded, ok.Status);

        Assert.NotEmpty(rig.Logs.Lines);
        Assert.DoesNotContain(rig.Logs.Lines, line => line.Contains(marker, StringComparison.Ordinal));
        Assert.DoesNotContain(marker, failed.ErrorMessage, StringComparison.Ordinal);
    }

    /// <summary>
    /// An artifact reference in a result must name an artifact of THIS run (references only, never contents): a guessed or foreign id is rejected with a repair message,
    /// the model's second attempt with the run's own artifact is accepted, and no artifact content ever reaches the model.
    /// </summary>
    [Fact]
    public async Task ArtifactReferences_MustNameThisRunsArtifacts()
    {
        var artifactRoot = Path.Combine(Path.GetTempPath(), "contracts-artifacts-" + Guid.NewGuid().ToString("N"));
        var settings = new Dictionary<string, string?>
        {
            ["Artifacts:Backend"] = "Local",
            ["Artifacts:Local:Root"] = artifactRoot,
            ["Artifacts:Encryption:KeyEncryptionKeys:rig"] = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)),
            ["Artifacts:Encryption:ActiveKeyEncryptionKeyId"] = "rig",
        };
        Guid ownArtifact = Guid.Empty;
        var llm = new ScriptedContractProvider((_, i) => i == 0
            ? Submit(WithArtifact(Guid.NewGuid()))
            : Submit(WithArtifact(ownArtifact)));
        await using var rig = await BuildAsync(llm, settings);
        var (projectId, runId) = await DefinitionRig.SeedRunAsync(rig.World, projectId: null);
        const string secretRow = "{\"columns\":[],\"records\":[{\"v\":\"ROW-CONTENT-MARKER\"}],\"truncated\":false}";
        var writer = rig.Provider.GetRequiredService<IArtifactWriter>();
        ownArtifact = (await writer.WriteAsync(new ArtifactWriteRequest(rig.World.TenantId, projectId, runId, Guid.NewGuid(), null, 1, System.Text.Encoding.UTF8.GetBytes(secretRow)), default)).ArtifactId!.Value;
        var agent = await CreateAgentAsync(rig.World, "Extract.", null, 5, 8000, Array.Empty<Guid>(), inputSchemaJson: ApContractFixtures.ExtractorInput, outputSchemaJson: ApContractFixtures.ExtractorOutput);

        var result = await rig.Executor.ExecuteAsync(Node(runId, rig.World.TenantId, agent.AgentId, agent.AgentVersionId, ("InputBindingsResolved", Input)), default);

        Assert.Equal(NodeExecutionStatus.Succeeded, result.Status);
        Assert.Equal(2, llm.CallCount);
        var repair = llm.Received[1].Messages.Single(m => m.Role == "tool");
        Assert.Contains("$.artifacts[0].ref", repair.Content, StringComparison.Ordinal);
        var artifact = OutputOf(result).GetProperty("artifacts")[0];
        Assert.Equal("artifact://" + ownArtifact, artifact.GetProperty("ref").GetString());
        Assert.True(ArtifactRefResolver.TryReadId("{\"artifactRef\":\"" + artifact.GetProperty("ref").GetString() + "\"}", out var readBack) && readBack == ownArtifact);
        Assert.All(llm.Received, r => Assert.DoesNotContain(r.Messages, m => m.Content.Contains("ROW-CONTENT-MARKER", StringComparison.Ordinal)));

        string WithArtifact(Guid id) =>
            "{\"status\":\"succeeded\",\"result\":" + ApContractFixtures.ExtractorResultValid + ",\"summary\":\"Done.\",\"artifacts\":[{\"name\":\"table.json\",\"ref\":\"artifact://" + id + "\",\"rows\":1,\"format\":\"json\"}]}";
    }

    /// <summary>S6: an artifact reference is refused (fail closed) when the artifact store is disabled, and when the executor has no artifact reader or run attribution at all.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ArtifactReference_FailsClosed_WhenTheStoreIsDisabledOrTheDependenciesAreMissing(bool withoutDependencies)
    {
        string Envelope() => "{\"status\":\"succeeded\",\"result\":" + ApContractFixtures.ExtractorResultValid + ",\"summary\":\"Done.\",\"artifacts\":[{\"name\":\"t.json\",\"ref\":\"artifact://" + Guid.NewGuid() + "\",\"rows\":1,\"format\":\"json\"}]}";
        await using var rig = await BuildAsync(new ScriptedContractProvider(Submit(Envelope()), Submit(Envelope())));
        var executor = rig.Executor;
        if (withoutDependencies)
        {
            executor = new AgentInvokeNodeExecutor(
                rig.Provider.GetRequiredService<PinnedAgentLoader>(),
                rig.Provider.GetRequiredService<IAgentHarness>(),
                rig.Provider.GetRequiredService<IConnectorRegistry>(),
                rig.Provider.GetRequiredService<ISessionProvider>(),
                rig.Provider.GetRequiredService<IRedactionFilter>(),
                rig.Provider.GetRequiredService<ILogger<AgentInvokeNodeExecutor>>());
        }

        var (agentId, versionId, runId) = await ExtractorAsync(rig);
        var result = await executor.ExecuteAsync(Node(runId, rig.World.TenantId, agentId, versionId, ("InputBindingsResolved", Input)), default);

        Assert.Equal(NodeExecutionStatus.Failed, result.Status);
        Assert.Equal(NodeErrorCategory.Validation, result.ErrorCategory);
        Assert.Contains(OutputOf(result).GetProperty("validationErrors").EnumerateArray().Select(e => e.GetString()!), e => e.StartsWith("$.artifacts[0].ref", StringComparison.Ordinal));
    }
}
