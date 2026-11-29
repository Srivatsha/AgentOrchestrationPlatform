// File: AgentContractsEndToEndTests.cs
// End-to-end proof of agent contracts (ADR 0002) on the accounts-payable (AP) shape, with nothing standing in for the behaviour under test except the model (no
// provider key exists here, so a scripted model calls submit_result):
//   * the real Agent Catalog (extractor and validator agents with input and output schemas, created and published by two users);
//   * the real Workflow Registry promotion check over the real database: extractor, then a data.transform, then validator passes; a wrong field type is
//     AGENT_INPUT_MISMATCH and the version cannot be promoted;
//   * the real orchestration on a SQL-backed Durable Task store: the orchestrator resolves the transform's mapping and the validator's InputBindings from the
//     recorded extractor output, the executors run as activities, and the validator's model receives the mapped, validated input;
//   * REPLAY: a run in flight on pinned version N resumes (a fresh composition, as after a host restart) after version N+1, with different schemas, is published,
//     and the resumed node still enforces the schemas of the version it pinned.
// LEFT (queue step 16): this class builds a whole private tenant through AgentInvokeTestSupport.CreateWorldAsync (a throwaway tenant, author and approver; see the
// LEFT note in TestSupport/AgentInvokeTestSupport.cs for the reasons), so it cannot move onto the fixed test tenants yet.

namespace AgentPlatform.AgentRunner.Tests.Integration;

using System.Text.Json;
using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentRunner.Application.Models;
using AgentPlatform.AgentRunner.Infrastructure.DependencyInjection;
using AgentPlatform.AgentRunner.Infrastructure.NodeExecutors;
using AgentPlatform.AgentRunner.Tests.TestSupport;
using AgentPlatform.AgentToolkit.Application.Interfaces;
using AgentPlatform.WorkflowRegistry.Domain.Exceptions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using ISessionProvider = AgentPlatform.AgentRuntime.Application.Interfaces.ISessionProvider;
using static AgentPlatform.AgentRunner.Tests.TestSupport.AgentInvokeTestSupport;
using static AgentPlatform.AgentRunner.Tests.TestSupport.ControlFlowSeeding;
using static AgentPlatform.AgentRunner.Tests.TestSupport.ScriptedContractProvider;

/// <summary>AP extractor to transform to validator, promoted and run; and replay with pinned schemas.</summary>
public sealed class AgentContractsEndToEndTests
{
    private static readonly TimeSpan RunTimeout = TimeSpan.FromSeconds(120);

    private const string ValidatorVerdict = "{\"status\":\"succeeded\",\"summary\":\"Matches the purchase order.\",\"result\":{\"verdict\":\"pass\",\"findings\":[]}}";

    /// <summary>The scripted AP model: answers as the extractor or as the validator, depending on which result tool it was offered.</summary>
    private static ScriptedContractProvider ApModel() => new((request, _) =>
    {
        var submit = request.Tools?.FirstOrDefault(t => t.Name == "submit_result");
        if (submit is null)
        {
            return Say("no tool offered");
        }

        return submit.InputSchemaJson.Contains("vendorName", StringComparison.Ordinal)
            ? Submit(ApContractFixtures.Envelope(ApContractFixtures.ExtractorResultValid))
            : Submit(ValidatorVerdict);
    });

    /// <summary>Builds the real composition with the scripted model and no-op tool doubles.</summary>
    private static ServiceProvider Compose(ScriptedContractProvider model)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddTestHostEnvironment("Development"); // SE-D04: the Runner reads its environment from IHostEnvironment only
        services.AddAgentRunnerInfrastructureCore(BuildConfiguration("http://localhost:1"), "Development");
        ScriptedContractProvider.Replace(services, model);
        services.AddSingleton<IConnectorRegistry>(new RecordingConnectorRegistry());
        services.AddSingleton<ISessionProvider>(new RecordingSessionProvider());
        return services.BuildServiceProvider();
    }

    private static readonly Dictionary<string, string> TransformProperties = new()
    {
        ["Mapping"] = ApContractFixtures.TransformMapping,
        ["OutputSchemaJson"] = ApContractFixtures.TransformOutputSchema,
    };

    /// <summary>The AP graph: extract (agent), map (data.transform), validate (agent), end.</summary>
    private static (IReadOnlyList<(string Id, string Type, Dictionary<string, string> Properties)> Nodes, IReadOnlyList<(string From, string To)> Edges) ApGraph(
        (Guid Agent, Guid Version) extractor, (Guid Agent, Guid Version) validator, string? mapOutputSchema = null, string? validatorBindings = null) =>
        (new (string, string, Dictionary<string, string>)[]
        {
            ("extract", "agent.invoke", new() { ["AgentId"] = extractor.Agent.ToString(), ["AgentVersionId"] = extractor.Version.ToString(), ["InputBindings"] = "{\"text\":\"{{input.invoiceText}}\"}" }),
            ("map", "data.transform", new(TransformProperties) { ["OutputSchemaJson"] = mapOutputSchema ?? ApContractFixtures.TransformOutputSchema }),
            ("validate", "agent.invoke", new()
            {
                ["AgentId"] = validator.Agent.ToString(),
                ["AgentVersionId"] = validator.Version.ToString(),
                ["InputBindings"] = validatorBindings ?? "{\"subject\":\"{{nodes.map.output.subject}}\",\"rules\":\"{{nodes.map.output.rules}}\"}",
            }),
            ("end", "terminal", new()),
        },
        new[] { ("extract", "map"), ("map", "validate"), ("validate", "end") });

    /// <summary>Publishes the AP extractor and validator agents.</summary>
    private static async Task<((Guid Agent, Guid Version) Extractor, (Guid Agent, Guid Version) Validator)> PublishApAgentsAsync(World world)
    {
        var extractor = await CreateAgentAsync(world, "Extract the invoice fields.", null, 5, 8000, Array.Empty<Guid>(), inputSchemaJson: ApContractFixtures.ExtractorInput, outputSchemaJson: ApContractFixtures.ExtractorOutput);
        var validator = await CreateAgentAsync(world, "Validate the invoice.", null, 5, 8000, Array.Empty<Guid>(), inputSchemaJson: ApContractFixtures.ValidatorInput, outputSchemaJson: ApContractFixtures.ValidatorOutput);
        return ((extractor.AgentId, extractor.AgentVersionId), (validator.AgentId, validator.AgentVersionId));
    }

    /// <summary>The promotion check passes for the correctly wired AP chain and promotion succeeds; a wrong type is AGENT_INPUT_MISMATCH (node and field) and promotion is refused.</summary>
    [Fact]
    public async Task Promotion_PassesTheWiredChain_AndRefusesAWrongType()
    {
        var world = await CreateWorldAsync();
        var (extractor, validator) = await PublishApAgentsAsync(world);
        await using var registry = new RegistryPromotionKit(world.TenantId);

        var good = ApGraph(extractor, validator);
        var (goodWorkflow, goodVersion) = await registry.SaveGraphWorkflowAsync(world.Author.UserId, "extract", good.Nodes, good.Edges);
        Assert.Empty((await registry.GetCheckAsync(goodWorkflow, goodVersion)).Issues);
        await registry.PromoteAsync(goodVersion, world.Approver.UserId);

        // The transform now declares 'subject' as text, but the validator's input needs an object.
        var wrongSchema = "{\"type\":\"object\",\"properties\":{\"subject\":{\"type\":\"string\"},\"rules\":{\"type\":\"array\",\"items\":{\"type\":\"string\"}}},\"required\":[\"subject\",\"rules\"]}";
        var bad = ApGraph(extractor, validator, mapOutputSchema: wrongSchema);
        var (badWorkflow, badVersion) = await registry.SaveGraphWorkflowAsync(world.Author.UserId, "extract", bad.Nodes, bad.Edges);
        var check = await registry.GetCheckAsync(badWorkflow, badVersion);
        var issue = Assert.Single(check.Issues);
        Assert.Equal("AGENT_INPUT_MISMATCH", issue.Code);
        Assert.Equal("validate", issue.NodeId);
        Assert.Equal("subject", issue.Field);
        var refused = await Assert.ThrowsAsync<WorkflowVersionNotPromotableException>(() => registry.PromoteAsync(badVersion, world.Approver.UserId));
        Assert.Contains(refused.Issues, i => i.Code == "AGENT_INPUT_MISMATCH");

        // A pinned version whose schema differs from what the node was wired against is caught the same way: a new validator version that needs another field.
        var changed = await PublishNextVersionAsync(world, validator.Agent, "Validate the invoice.", Array.Empty<Guid>(),
            inputSchemaJson: "{\"type\":\"object\",\"properties\":{\"subject\":{\"type\":\"object\"},\"ticketId\":{\"type\":\"string\"}},\"required\":[\"subject\",\"ticketId\"]}",
            outputSchemaJson: ApContractFixtures.ValidatorOutput);
        var repinned = ApGraph(extractor, (validator.Agent, changed));
        var (repinnedWorkflow, repinnedVersion) = await registry.SaveGraphWorkflowAsync(world.Author.UserId, "extract", repinned.Nodes, repinned.Edges);
        var repinnedCheck = await registry.GetCheckAsync(repinnedWorkflow, repinnedVersion);
        Assert.Contains(repinnedCheck.Issues, i => i.Code == "AGENT_INPUT_MISMATCH" && i.Field == "ticketId");
    }

    /// <summary>The promoted AP chain runs on the real engine: the mapping and the typed input are resolved from recorded outputs, the validator's model receives the validated mapped object, and its verdict is the run's result.</summary>
    [Fact]
    public async Task ApChain_RunsOnTheRealEngine_WithMappedValidatedInput()
    {
        var world = await CreateWorldAsync();
        var (extractor, validator) = await PublishApAgentsAsync(world);
        await using var registry = new RegistryPromotionKit(world.TenantId);
        var graph = ApGraph(extractor, validator);
        var (workflowId, versionId) = await registry.SaveGraphWorkflowAsync(world.Author.UserId, "extract", graph.Nodes, graph.Edges);
        Assert.Empty((await registry.GetCheckAsync(workflowId, versionId)).Issues);
        await registry.PromoteAsync(versionId, world.Approver.UserId);

        var runId = Guid.NewGuid();
        await using (var connection = await SqlTestSupport.OpenConnectionAsync())
        {
            await SqlTestSupport.SeedRunHistoryAsync(connection, runId, world.TenantId, versionId);
        }

        var model = ApModel();
        await using var provider = Compose(model);
        await using var host = await InProcessDtfHost.StartAsync(new INodeExecutor[]
        {
            provider.GetServices<INodeExecutor>().OfType<AgentInvokeNodeExecutor>().Single(),
            provider.GetServices<INodeExecutor>().OfType<DataTransformNodeExecutor>().Single(),
        });

        var outcome = await host.RunAsync(runId, versionId, "{\"invoiceText\":\"Invoice INV-10234 from Acme Industrial Supply\"}", RunTimeout);

        Assert.True(outcome.Output!.Succeeded, outcome.RawOutput);
        Assert.Equal(2, model.CallCount);

        // The extractor was given the bound text, as typed input.
        var extractorRequest = model.Received.First(r => r.Tools!.Any(t => t.Name == "submit_result" && t.InputSchemaJson.Contains("vendorName", StringComparison.Ordinal)));
        Assert.Contains(extractorRequest.Messages, m => m.Role == "user" && m.Content == "{\"text\":\"Invoice INV-10234 from Acme Industrial Supply\"}");

        // The validator was given the mapped object built from the extractor's recorded result: typed numbers, nested object, literal rules.
        var validatorRequest = model.Received.Single(r => r.Tools!.Any(t => t.Name == "submit_result" && t.InputSchemaJson.Contains("verdict", StringComparison.Ordinal)));
        var given = JsonDocument.Parse(validatorRequest.Messages.Single(m => m.Role == "user").Content).RootElement;
        Assert.Equal("Acme Industrial Supply", given.GetProperty("subject").GetProperty("vendorName").GetString());
        Assert.Equal(JsonValueKind.Number, given.GetProperty("subject").GetProperty("total").ValueKind);
        Assert.Equal(594, given.GetProperty("subject").GetProperty("total").GetInt32());
        Assert.Equal(502, given.GetProperty("subject").GetProperty("firstLineAmount").GetInt32());
        Assert.Equal(2, given.GetProperty("rules").GetArrayLength());

        // The recorded history holds both envelopes (and the mapped object), not model internals.
        var history = await host.GetHistoryJsonAsync(runId);
        Assert.Contains("verdict", history, StringComparison.Ordinal);
        Assert.Contains("firstLineAmount", history, StringComparison.Ordinal);
    }

    /// <summary>A mapping whose path is missing fails the transform node with Validation before the validator's model is ever called.</summary>
    [Fact]
    public async Task ApChain_MissingMappedPath_FailsBeforeTheValidatorRuns()
    {
        var world = await CreateWorldAsync();
        var (extractor, validator) = await PublishApAgentsAsync(world);
        var versionId = Guid.Empty;
        await using (var connection = await SqlTestSupport.OpenConnectionAsync())
        {
            var graph = ApGraph(extractor, validator);
            var nodes = graph.Nodes.Select(n => n.Id == "map"
                ? N("map", "data.transform", ("Mapping", "{\"subject\":{\"vendorName\":\"{{nodes.extract.output.result.noSuchField}}\"},\"rules\":[\"x\"]}"))
                : N(n.Id, n.Type, n.Properties.Select(p => (p.Key, p.Value)).ToArray())).ToArray();
            (_, versionId) = await SeedWorkflowAsync(connection, world.TenantId, Guid.NewGuid(), "extract", nodes, graph.Edges.Select(e => E(e.From, e.To, "OnSuccess")).ToArray());
        }

        var runId = Guid.NewGuid();
        await using (var connection = await SqlTestSupport.OpenConnectionAsync())
        {
            await SqlTestSupport.SeedRunHistoryAsync(connection, runId, world.TenantId, versionId);
        }

        var model = ApModel();
        await using var provider = Compose(model);
        await using var host = await InProcessDtfHost.StartAsync(new INodeExecutor[]
        {
            provider.GetServices<INodeExecutor>().OfType<AgentInvokeNodeExecutor>().Single(),
            provider.GetServices<INodeExecutor>().OfType<DataTransformNodeExecutor>().Single(),
        });

        var outcome = await host.RunAsync(runId, versionId, "{\"invoiceText\":\"x\"}", RunTimeout);

        Assert.False(outcome.Output!.Succeeded);
        Assert.Equal(1, model.CallCount);
        var history = await host.GetHistoryJsonAsync(runId);
        Assert.Contains("noSuchField", history, StringComparison.Ordinal);
    }

    /// <summary>A runner executor that forwards to a replaceable inner executor, to model a host restart (a fresh composition with no in-memory state).</summary>
    private sealed class SwappableExecutor : INodeExecutor
    {
        /// <summary>The executor currently receiving calls.</summary>
        public INodeExecutor? Inner { get; set; }

        /// <inheritdoc/>
        public bool CanHandle(string nodeType) => nodeType == "agent.invoke";

        /// <inheritdoc/>
        public Task<NodeResult> ExecuteAsync(NodeContext context, CancellationToken cancellationToken) => Inner!.ExecuteAsync(context, cancellationToken);
    }

    /// <summary>A node that blocks until released, so a run can be held in flight.</summary>
    private sealed class HoldExecutor : INodeExecutor
    {
        /// <summary>Completed when the node has started.</summary>
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Complete this to let the node finish.</summary>
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <inheritdoc/>
        public bool CanHandle(string nodeType) => nodeType == "test.hold";

        /// <inheritdoc/>
        public async Task<NodeResult> ExecuteAsync(NodeContext context, CancellationToken cancellationToken)
        {
            Entered.TrySetResult();
            await Release.Task.WaitAsync(cancellationToken);
            return NodeResult.Succeeded(context.NodeId, "{}", "released");
        }
    }

    /// <summary>
    /// Replay: a run in flight on pinned version 1 resumes (fresh composition, as after a host restart) after version 2 with DIFFERENT schemas is published, and the
    /// resumed agent node still enforces version 1's schemas: its model is offered version 1's result schema and an envelope valid for version 1 (and invalid for
    /// version 2) is accepted.
    /// </summary>
    /// <remarks>
    /// Steps:
    /// 1. Publish version 1 (input: text; output: total as a number) and a seeded workflow: a hold node, then the agent node pinned to version 1.
    /// 2. Start the run; it blocks at the hold node.
    /// 3. Publish version 2 (a different input field, and an output that requires grandTotal as text).
    /// 4. Swap in a brand-new composition and release the hold; DTF resumes the orchestration from history.
    /// 5. Assert the resumed node validated against version 1: the offered tool schema has total and not grandTotal, the run succeeded with version 1's result.
    /// </remarks>
    [Fact]
    public async Task Replay_ResumedRun_KeepsThePinnedVersionsSchemas()
    {
        var world = await CreateWorldAsync();
        const string input1 = "{\"type\":\"object\",\"properties\":{\"text\":{\"type\":\"string\"}},\"required\":[\"text\"],\"additionalProperties\":false}";
        const string output1 = "{\"type\":\"object\",\"properties\":{\"total\":{\"type\":\"number\"}},\"required\":[\"total\"],\"additionalProperties\":false}";
        const string input2 = "{\"type\":\"object\",\"properties\":{\"document\":{\"type\":\"string\"}},\"required\":[\"document\"],\"additionalProperties\":false}";
        const string output2 = "{\"type\":\"object\",\"properties\":{\"grandTotal\":{\"type\":\"string\"}},\"required\":[\"grandTotal\"],\"additionalProperties\":false}";
        var (agentId, version1) = await CreateAgentAsync(world, "INSTRUCTIONS-V1", null, 5, 8000, Array.Empty<Guid>(), inputSchemaJson: input1, outputSchemaJson: output1);

        Guid workflowVersionId;
        await using (var connection = await SqlTestSupport.OpenConnectionAsync())
        {
            (_, workflowVersionId) = await SeedWorkflowAsync(
                connection, world.TenantId, Guid.NewGuid(), "hold",
                new[]
                {
                    N("hold", "test.hold"),
                    N("agent1", "agent.invoke", ("AgentId", agentId.ToString()), ("AgentVersionId", version1.ToString()), ("InputBindings", "{\"text\":\"Go.\"}")),
                    N("end", "terminal"),
                },
                new[] { E("hold", "agent1"), E("agent1", "end") });
        }

        var runId = Guid.NewGuid();
        await using (var connection = await SqlTestSupport.OpenConnectionAsync())
        {
            await SqlTestSupport.SeedRunHistoryAsync(connection, runId, world.TenantId, workflowVersionId);
        }

        var firstModel = new ScriptedContractProvider(Say("the first composition must never run the node"));
        await using var first = Compose(firstModel);
        var swappable = new SwappableExecutor { Inner = first.GetServices<INodeExecutor>().OfType<AgentInvokeNodeExecutor>().Single() };
        var hold = new HoldExecutor();
        await using var host = await InProcessDtfHost.StartAsync(new INodeExecutor[] { hold, swappable });

        await host.StartAsync(runId, workflowVersionId, "{}");
        await hold.Entered.Task.WaitAsync(TimeSpan.FromSeconds(60));

        // A newer published version with different schemas appears while the run is in flight.
        var version2 = await PublishNextVersionAsync(world, agentId, "INSTRUCTIONS-V2", Array.Empty<Guid>(), inputSchemaJson: input2, outputSchemaJson: output2);
        Assert.NotEqual(version1, version2);

        var secondModel = new ScriptedContractProvider(Submit("{\"status\":\"succeeded\",\"summary\":\"Total found.\",\"result\":{\"total\":12.5}}"));
        await using var second = Compose(secondModel);
        swappable.Inner = second.GetServices<INodeExecutor>().OfType<AgentInvokeNodeExecutor>().Single();
        hold.Release.TrySetResult();

        var outcome = await host.WaitAsync(runId, RunTimeout);

        Assert.True(outcome.Output!.Succeeded, outcome.RawOutput);
        Assert.Equal(0, firstModel.CallCount);
        var request = Assert.Single(secondModel.Received);
        var submit = request.Tools!.Single(t => t.Name == "submit_result");
        Assert.Contains("\"total\"", submit.InputSchemaJson, StringComparison.Ordinal);
        Assert.DoesNotContain("grandTotal", submit.InputSchemaJson, StringComparison.Ordinal);
        Assert.Contains(request.Messages, m => m.Role == "system" && m.Content.Contains("INSTRUCTIONS-V1", StringComparison.Ordinal));
        Assert.Contains(request.Messages, m => m.Role == "user" && m.Content == "{\"text\":\"Go.\"}");
        var history = await host.GetHistoryJsonAsync(runId);
        Assert.Contains("12.5", history, StringComparison.Ordinal);
    }
}
