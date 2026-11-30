// File: ToolPlatformFaultEndToEndTests.cs
// Revision cycle 2 of build-browser-connection-wizard (QA-R01): the whole chain from a browser platform fault to a failed agent step, with NOTHING between the model and the engine runtime
// replaced except the model itself and the engine runtime:
//   scripted model -> REAL AgentHarnessService -> REAL AgentInvokeNodeExecutor -> REAL PinnedToolBinding -> REAL DefinitionToolRuntime browser path -> fake IBrowserToolRuntime.
// The agent, its tools and its published versions are real Agent Catalog rows in SQL Server; only the browser pin columns of the two tools (connector type, operation, definition version,
// connection) are laid over what the catalog returns by a reader decorator, because the BrowserAutomation operation rows and a Browser connection are not part of this test's world.
//   * Refuse(LowMemory) on the first of two calls in one response: the node is Failed and Transient with the plain message, the model was called once, the engine runtime once (the second
//     call never ran), the step output holds the failed open_browser call with its code, and no needs_review result exists anywhere (the scripted needs_review response is never reached);
//   * Refuse(Busy): the error goes back to the model, which is called again and submits its result, so the step finishes normally.
// Needs the SQL Server test database (AGENTPLATFORM_TEST_DATABASE=AgentPlatformOwnerTest).
// Queue step 16: runs in the fixed Test Main tenant (AgentInvokeTestSupport.CreateWorldAsync) as its fixed Maker and Checker; every name it creates carries the tst- prefix.

namespace AgentPlatform.AgentRunner.Tests.Integration;

using System.Text.Json;
using AgentPlatform.AgentCatalog.Application.Interfaces;
using AgentPlatform.AgentCatalog.Application.Models;
using AgentPlatform.AgentCatalog.Application.Services;
using AgentPlatform.AgentContracts;
using AgentPlatform.AgentHarness.Application.Interfaces;
using AgentPlatform.AgentHarness.Application.Models;
using AgentPlatform.AgentRunner.Application.Models;
using AgentPlatform.AgentRunner.Domain.Enums;
using AgentPlatform.AgentRunner.Infrastructure.NodeExecutors;
using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentToolkit.Application.Interfaces;
using AgentPlatform.BrowserEngine.Application.Execution;
using AgentPlatform.BrowserEngine.Domain;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using ISessionProvider = AgentPlatform.AgentRuntime.Application.Interfaces.ISessionProvider;
using AgentPlatform.AgentRunner.Tests.TestSupport;
using static AgentPlatform.AgentRunner.Tests.TestSupport.AgentInvokeTestSupport;

/// <summary>A browser platform fault, end to end through the real harness, executor and pinned browser binding.</summary>
public sealed class ToolPlatformFaultEndToEndTests
{
    private static readonly Guid DefinitionVersionId = Guid.NewGuid();
    private static readonly Guid ConnectionId = Guid.NewGuid();

    /// <summary>A fake engine runtime that answers every call with one fixed outcome and records the operation keys it received.</summary>
    private sealed class FakeBrowserRuntime : IBrowserToolRuntime
    {
        private readonly BrowserToolOutcome _outcome;

        /// <summary>Creates the fake.</summary>
        /// <param name="outcome">The outcome returned for every call.</param>
        public FakeBrowserRuntime(BrowserToolOutcome outcome) => _outcome = outcome;

        /// <summary>The operation keys of the calls received, in order.</summary>
        public List<string> Calls { get; } = new();

        /// <inheritdoc/>
        public Task<BrowserToolOutcome> RunAsync(BrowserToolCall call, CancellationToken cancellationToken)
        {
            Calls.Add(call.OperationKey);
            return Task.FromResult(_outcome);
        }
    }

    /// <summary>A scripted model: one response per call, the last repeated; counts its calls.</summary>
    private sealed class ScriptedModel : ILlmClient
    {
        private readonly IReadOnlyList<LlmResponse> _script;

        /// <summary>Creates the model.</summary>
        /// <param name="script">The responses, in call order.</param>
        public ScriptedModel(IReadOnlyList<LlmResponse> script) => _script = script;

        /// <summary>The logical tool names the script uses, mapped to the unique names the world gave the tools.</summary>
        public Dictionary<string, string> Names { get; } = new();

        /// <summary>How many times the model was called.</summary>
        public int CallCount { get; private set; }

        /// <inheritdoc/>
        public Task<LlmResponse> CompleteAsync(LlmRequest request, CancellationToken ct)
        {
            var index = Math.Min(CallCount, _script.Count - 1);
            CallCount++;
            var response = _script[index];
            if (response.RawToolCallPayload is { } payload)
            {
                // The test tools carry names unique to the world (tools are unique per tenant and the shared tenants keep them), so the scripted calls are renamed to them.
                foreach (var (logical, unique) in Names)
                {
                    payload = payload.Replace("\"name\":\"" + logical + "\"", "\"name\":\"" + unique + "\"", StringComparison.Ordinal);
                }

                response = response with { RawToolCallPayload = payload };
            }

            return Task.FromResult(response);
        }
    }

    /// <summary>The tool catalog reader the executor uses, with the browser pin laid over the two test tools; everything else is delegated unchanged.</summary>
    private sealed class BrowserPinReader : IToolCatalogReader
    {
        private readonly IToolCatalogReader _inner;

        /// <summary>Creates the decorator.</summary>
        /// <param name="inner">The real reader.</param>
        public BrowserPinReader(IToolCatalogReader inner) => _inner = inner;

        /// <inheritdoc/>
        public async Task<IReadOnlyList<ToolVersionDefinition>> GetVersionsAsync(Guid tenantId, IReadOnlyCollection<Guid> toolVersionIds, CancellationToken cancellationToken)
        {
            var real = await _inner.GetVersionsAsync(tenantId, toolVersionIds, cancellationToken).ConfigureAwait(false);
            return real.Select(Pin).ToList();
        }

        /// <summary>Lays the browser pin over a tool named open_browser or click_page.</summary>
        private static ToolVersionDefinition Pin(ToolVersionDefinition tool)
        {
            var operation = tool.ToolName.StartsWith("tst-open-browser-", StringComparison.Ordinal) ? "open_browser" : "click";
            return tool with
            {
                ConnectorType = "BrowserAutomation",
                ConnectorOperationKey = operation,
                DefinitionOperationKey = operation,
                OperationStatus = "Available",
                ConnectorHasAvailableOperation = true,
                ConnectorDefinitionVersionId = DefinitionVersionId,
                ConnectionId = ConnectionId,
                CredentialTargetType = null,
                CredentialScopeName = null,
            };
        }

        /// <inheritdoc/>
        public Task<IReadOnlyList<ToolSummary>> ListAsync(Guid tenantId, Guid? projectId, CancellationToken cancellationToken) => _inner.ListAsync(tenantId, projectId, cancellationToken);

        /// <inheritdoc/>
        public Task<ToolDetail?> GetToolAsync(Guid tenantId, Guid toolId, CancellationToken cancellationToken) => _inner.GetToolAsync(tenantId, toolId, cancellationToken);

        /// <inheritdoc/>
        public Task<IReadOnlyList<ToolSummary>> ListAsync(Guid tenantId, Guid? projectId, bool includeArchived, CancellationToken cancellationToken) => _inner.ListAsync(tenantId, projectId, includeArchived, cancellationToken);

        /// <inheritdoc/>
        public Task<CatalogPage<ToolSummary>> ListPageAsync(Guid tenantId, Guid? projectId, bool includeArchived, int page, int pageSize, CancellationToken cancellationToken) =>
            _inner.ListPageAsync(tenantId, projectId, includeArchived, page, pageSize, cancellationToken);

        /// <inheritdoc/>
        public Task<IReadOnlyList<AgentToolPinUsage>> FindAgentVersionsPinningToolAsync(Guid tenantId, Guid toolId, CancellationToken cancellationToken) =>
            _inner.FindAgentVersionsPinningToolAsync(tenantId, toolId, cancellationToken);
    }

    /// <summary>A model response asking for the named tools (one call each, arguments {}).</summary>
    private static LlmResponse Calls(params string[] names) => new(
        null,
        "[" + string.Join(",", names.Select((n, i) => $"{{\"id\":\"c{i}\",\"name\":\"{n}\",\"argumentsJson\":\"{{}}\"}}")) + "]",
        new TokenUsage(5, 5),
        false);

    /// <summary>A submit_result response with status needs_review.</summary>
    private static LlmResponse NeedsReview() => new(
        null,
        "[{\"id\":\"s1\",\"name\":\"submit_result\",\"argumentsJson\":\"{\\\"status\\\":\\\"needs_review\\\",\\\"result\\\":{\\\"text\\\":\\\"could not open\\\"},\\\"summary\\\":\\\"The page could not be opened.\\\"}\"}]",
        new TokenUsage(5, 5),
        false);

    /// <summary>Builds the real composition with the scripted model and the fake engine runtime, and an agent pinning the two tools.</summary>
    private static async Task<(ServiceProvider Provider, AgentInvokeNodeExecutor Executor, World World, Guid AgentId, Guid VersionId)> BuildAsync(ScriptedModel model, FakeBrowserRuntime runtime)
    {
        var world = await CreateWorldAsync();
        var provider = BuildProvider(
            BuildConfiguration("http://localhost:1"),
            services =>
            {
                services.AddSingleton<IConnectorRegistry>(new RecordingConnectorRegistry());
                services.AddSingleton<ISessionProvider>(new RecordingSessionProvider());
                services.AddSingleton<ILlmClient>(model);
                services.AddSingleton<IBrowserToolRuntime>(runtime);
                // build-project-connections D4: this test is about a browser platform fault, and its pins name no real connection; the link gate (tested in ProjectLinkRunnerTests) lets every call through here.
                services.AddSingleton<IProjectConnectionLinkGate>(AllowAllLinkGate.Instance);
                services.AddScoped<IToolCatalogReader>(sp => new BrowserPinReader(ActivatorUtilities.CreateInstance<ToolCatalogReader>(sp)));
            });
        var executor = provider.GetServices<INodeExecutor>().OfType<AgentInvokeNodeExecutor>().Single();
        const string schema = "{\"type\":\"object\",\"properties\":{}}";
        model.Names["open_browser"] = world.ToolName("open_browser");
        model.Names["click_page"] = world.ToolName("click_page");
        var (_, openVersion) = await CreateToolAsync(world, "open_browser", "{\"url\":\"https://example.test/api\"}", schema, scope: null);
        var (_, clickVersion) = await CreateToolAsync(world, "click_page", "{\"url\":\"https://example.test/api\"}", schema, scope: null);
        var (agentId, versionId) = await CreateAgentAsync(world, "You drive a browser.", null, 6, 8000, new[] { openVersion, clickVersion }, outputSchemaJson: ResultEnvelopeSchema.TextResultSchemaJson);
        return (provider, executor, world, agentId, versionId);
    }

    /// <summary>
    /// Refuse(LowMemory) on the first of two calls: the node fails Transient with the plain message, the model and the engine runtime are each called once, the failed call and its code are in the
    /// step output, and no needs_review result exists.
    /// </summary>
    /// <remarks>
    /// Steps:
    /// 1. Script the model: one response with two tool calls (open_browser, click_page), then a submit_result needs_review response that must never be requested.
    /// 2. Compose the real harness, executor and pinned browser binding over a fake runtime that refuses every call with LowMemory.
    /// 3. Run the node and assert Failed, Transient and the plain message.
    /// 4. Assert one model call, one runtime call (open_browser only), the failed open_browser call in the output with its code, and no needs_review text in the output.
    /// </remarks>
    [Fact]
    public async Task LowMemory_FailsTheNode_ModelAndRuntimeCalledOnce_NoNeedsReviewAnywhere()
    {
        var model = new ScriptedModel(new[] { Calls("open_browser", "click_page"), NeedsReview() });
        var runtime = new FakeBrowserRuntime(BrowserToolOutcome.Refuse(BrowserErrorCodes.LowMemory));
        var (provider, executor, world, agentId, versionId) = await BuildAsync(model, runtime);
        await using var providerScope = provider;
        var runId = await SeedRunAsync(world.TenantId);

        var result = await executor.ExecuteAsync(Context(runId, world.TenantId, agentId, versionId, "Open the portal."), CancellationToken.None);

        Assert.Equal(NodeExecutionStatus.Failed, result.Status);
        Assert.Equal(NodeErrorCategory.Transient, result.ErrorCategory);
        Assert.Equal("The browser could not be started: the Runner is low on memory (BROWSER_LOW_MEMORY). The step failed; retry it later or free memory on the Runner.", result.ErrorMessage);
        Assert.Equal(1, model.CallCount);
        Assert.Equal(new[] { "open_browser" }, runtime.Calls.ToArray());
        var call = JsonDocument.Parse(result.OutputPayloadJson!).RootElement.GetProperty("toolCalls").EnumerateArray().Single();
        Assert.Equal(world.ToolName("open_browser"), call.GetProperty("toolName").GetString());
        Assert.Equal("failed", call.GetProperty("outcome").GetString());
        Assert.Contains("BROWSER_LOW_MEMORY", result.OutputPayloadJson, StringComparison.Ordinal);
        Assert.DoesNotContain("needs_review", result.OutputPayloadJson, StringComparison.Ordinal);
        Assert.DoesNotContain("needs_review", result.ErrorMessage, StringComparison.Ordinal);
    }

    /// <summary>
    /// Refuse(Busy) is not a platform fault: both calls reach the model as errors, the model is called again, submits its result and the step finishes.
    /// </summary>
    /// <remarks>
    /// Steps:
    /// 1. Script the same two-call response followed by a submit_result response, over a runtime that refuses every call with Busy.
    /// 2. Run the node.
    /// 3. Assert the node did not fail, the model was called twice, and the runtime saw both calls.
    /// </remarks>
    [Fact]
    public async Task Busy_GoesBackToTheModel_TheStepCanFinish()
    {
        var model = new ScriptedModel(new[] { Calls("open_browser", "click_page"), NeedsReview() });
        var runtime = new FakeBrowserRuntime(BrowserToolOutcome.Refuse(BrowserErrorCodes.Busy));
        var (provider, executor, world, agentId, versionId) = await BuildAsync(model, runtime);
        await using var providerScope = provider;
        var runId = await SeedRunAsync(world.TenantId);

        var result = await executor.ExecuteAsync(Context(runId, world.TenantId, agentId, versionId, "Open the portal."), CancellationToken.None);

        Assert.NotEqual(NodeExecutionStatus.Failed, result.Status);
        Assert.Equal(2, model.CallCount);
        Assert.Equal(new[] { "open_browser", "click" }, runtime.Calls.ToArray());
    }
}
