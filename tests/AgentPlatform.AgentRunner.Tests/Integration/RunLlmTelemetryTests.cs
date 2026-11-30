// File: RunLlmTelemetryTests.cs
// Real-pipeline proof (build-opentelemetry) of what the LLM Gateway puts on its span and metrics for a run's call: the real composed Runner
// container (AddAgentRunnerInfrastructureCore, which includes the real LLM Gateway, key resolution, SQL key store and cost ledger), the
// real OpenTelemetry adapter with an in-memory exporter, and a stubbed provider network. Seeded run rows give the call its project and
// starting user, exactly as RunLlmAttributionTests does for the ledger. Asserted: the single chat span carries the GenAI attributes
// and the run's project and user, the tenant and run, and cost; the project key and the default key never appear in any span tag,
// baggage item or metric tag; the prompt and the reply never appear by default; and the LLM metrics carry project and user but never a
// run or node id.

using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using AgentPlatform.AgentHarness.Application.Interfaces;
using AgentPlatform.AgentRunner.Tests.TestSupport;
using AgentPlatform.LlmGateway.Application.Interfaces;
using AgentPlatform.LlmGateway.Application.Models;
using AgentPlatform.LlmGateway.Infrastructure.ExternalServices;
using AgentPlatform.Observability.Application.Telemetry;
using AgentPlatform.Observability.OpenTelemetry;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry;
using OpenTelemetry.Trace;
using Xunit;
using HarnessModels = AgentPlatform.AgentHarness.Application.Models;

namespace AgentPlatform.AgentRunner.Tests.Integration;

/// <summary>The real LLM Gateway call emits attributed, secret-free GenAI telemetry.</summary>
public sealed class RunLlmTelemetryTests : IAsyncLifetime
{
    private const string ProjectKey = "sk-test-otel-project-0123456789";
    private const string DefaultKey = "sk-test-otel-default-0123456789";
    private const string Prompt = "PROMPT-MARKER-GAMMA please summarise";
    private const string Reply = "REPLY-MARKER-DELTA";
    private const string AnthropicReply = "{\"content\":[{\"type\":\"text\",\"text\":\"" + Reply + "\"}],\"usage\":{\"input_tokens\":10,\"output_tokens\":5}}";
    private static readonly Guid DevUserId = Guid.Parse("22222222-2222-2222-2222-222222222222");

    private readonly SynchronizedSpanSink _spans = new();
    private readonly List<(string Name, IReadOnlyDictionary<string, object?> Tags)> _measurements = new();
    private ServiceProvider _provider = null!;
    private MeterListener _meters = null!;
    private SqlTestSupport.RowSet? _rows; // holds the Test Settings lock (the test sets the tenant's provider keys); queue step 16

    /// <summary>Replaces the network to the provider.</summary>
    private sealed class StubNetwork : HttpMessageHandler
    {
        /// <summary>Answers every provider request with the canned Anthropic reply, never touching the network.</summary>
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(AnthropicReply, Encoding.UTF8, "application/json") });
    }

    /// <summary>Builds the real Runner container with the OpenTelemetry adapter and in-memory export.</summary>
    public Task InitializeAsync()
    {
        var configuration = new ConfigurationBuilder()
            .AddConfiguration(AgentRunnerTestHostFactory.BuildConfiguration($"llmotel-{Guid.NewGuid():N}", "http://localhost:1", "http://localhost:1"))
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["LlmGateway:ProviderKeys:KeyEncryptionKey"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
                ["LlmRouting:DefaultChainsByComplexityHint:default:0:ProviderId"] = "anthropic",
                ["LlmRouting:DefaultChainsByComplexityHint:default:0:ModelId"] = "claude-sonnet-5-5",
            })
            .Build();
        var services = new ServiceCollection();
        services.AddLogging();
        AgentPlatform.AgentRunner.Infrastructure.DependencyInjection.AgentRunnerInfrastructureServiceCollectionExtensions.AddAgentRunnerInfrastructureCore(services, configuration);
        services.AddPlatformTelemetry(configuration);
        services.AddOpenTelemetry().WithTracing(t => t.AddInMemoryExporter(_spans));
        services.AddHttpClient<AnthropicMessagesLlmProviderClient>().ConfigurePrimaryHttpMessageHandler(() => new StubNetwork());
        _provider = services.BuildServiceProvider();
        _ = _provider.GetRequiredService<TracerProvider>();

        _meters = new MeterListener();
        _meters.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Meter.Name == TelemetryNames.MeterName)
            {
                listener.EnableMeasurementEvents(instrument);
            }
        };
        _meters.SetMeasurementEventCallback<long>((i, _, tags, _) => Capture(i.Name, tags));
        _meters.SetMeasurementEventCallback<double>((i, _, tags, _) => Capture(i.Name, tags));
        _meters.Start();
        return Task.CompletedTask;
    }

    /// <summary>
    /// Records one metric measurement (name and a copy of its tags) for later assertions.
    /// </summary>
    /// <remarks>
    /// Steps:
    /// 1. Copy the tags, because the span of memory behind them is only valid during the callback.
    /// 2. Add the pair to the list under a lock (measurements arrive on any thread).
    /// </remarks>
    private void Capture(string name, ReadOnlySpan<KeyValuePair<string, object?>> tags)
    {
        var copy = tags.ToArray().ToDictionary(t => t.Key, t => t.Value);
        lock (_measurements)
        {
            _measurements.Add((name, copy));
        }
    }

    /// <inheritdoc/>
    public async Task DisposeAsync()
    {
        _meters.Dispose();
        _provider.Dispose();
        if (_rows is not null)
        {
            await ClearKeysAsync(FixedTestData.TestSettings);
            await _rows.DisposeAsync();
        }
    }

    /// <summary>Removes every provider key the test stored for a tenant (they are not part of the fixed-tenant reset), project keys first.</summary>
    /// <param name="tenantId">The locked fixed tenant.</param>
    /// <returns>A task that completes when the keys are gone.</returns>
    private static async Task ClearKeysAsync(Guid tenantId)
    {
        await ExecuteAsync("DELETE FROM llm.ProjectProviderKeys WHERE TenantId = @T; DELETE FROM llm.TenantProviderKeys WHERE TenantId = @T;", ("@T", tenantId));
    }

    /// <summary>
    /// Runs one non-query SQL statement with the given parameters against the test database.
    /// </summary>
    /// <remarks>
    /// Steps:
    /// 1. Open a connection.
    /// 2. Add each parameter, mapping null to DBNull.
    /// 3. Execute the statement.
    /// </remarks>
    private static async Task ExecuteAsync(string sql, params (string Name, object? Value)[] parameters)
    {
        await using var connection = new SqlConnection(SqlTestSupport.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        await command.ExecuteNonQueryAsync();
    }

    /// <summary>
    /// Seeds the project, workflow, version and run rows an LLM call needs in the fixed Test Settings tenant, with fresh ids.
    /// </summary>
    /// <remarks>
    /// Steps:
    /// 1. Take the Test Settings lock (reset to its fixed state) and generate the ids.
    /// 2. Insert the project, workflow, version and run rows in dependency order in one statement batch (the tenant and its quota already exist).
    /// 3. Return the tenant, project and run ids.
    /// </remarks>
    private async Task<(Guid TenantId, Guid ProjectId, Guid RunId)> SeedAsync()
    {
        _rows = await SqlTestSupport.RowSet.LockAsync(FixedTestData.TestSettings);
        var tenantId = FixedTestData.TestSettings;
        var projectId = Guid.NewGuid();
        var workflowId = Guid.NewGuid();
        var versionId = Guid.NewGuid();
        var runId = Guid.NewGuid();
        _rows.AddProject(projectId);
        _rows.AddWorkflow(workflowId);
        _rows.AddRun(runId);
        await ExecuteAsync(
            @"INSERT INTO projects.Projects (ProjectId, TenantId, Name, Description, StatusId, CreatedBy, CreatedAt) VALUES (@P, @T, @PN, 'otel', 1, @U, SYSUTCDATETIME());
              INSERT INTO registry.WorkflowDefinitions (WorkflowId, TenantId, Name, Description, CreatedBy, CreatedAt, ProjectId)
              VALUES (@W, @T, @WN, 'otel', @U, SYSUTCDATETIME(), @P);
              INSERT INTO registry.WorkflowVersions (WorkflowVersionId, WorkflowId, VersionNumber, GraphDocument, ContentHash, Status, AuthorId, CreatedAt)
              VALUES (@V, @W, 1, '{}', HASHBYTES('SHA2_256', '{}'), 'Draft', @U, SYSUTCDATETIME());
              INSERT INTO execution.RunHistory (RunId, TenantId, WorkflowVersionId, TriggerId, Status, DtfInstanceId, StartedAt, StartedByUserId)
              VALUES (@R, @T, @V, NULL, 'Running', @D, SYSUTCDATETIME(), @U);",
            ("@T", tenantId), ("@P", projectId), ("@PN", $"otel-{projectId:N}"), ("@U", DevUserId),
            ("@W", workflowId), ("@WN", $"otel-wf-{workflowId:N}"), ("@V", versionId), ("@R", runId), ("@D", $"otel-{runId:N}"));
        return (tenantId, projectId, runId);
    }

    /// <summary>One real gateway call: GenAI attributes, project and user present; no key, prompt or reply anywhere; metrics bounded.</summary>
    [Fact]
    public async Task RealGatewayCall_EmitsAttributedGenAiSpan_WithNoSecretOrContent()
    {
        var (tenantId, projectId, runId) = await SeedAsync();
        await using (var scope = _provider.CreateAsyncScope())
        {
            var keys = scope.ServiceProvider.GetRequiredService<IProviderKeyAdminService>();
            await keys.SetAsync(new ProviderKeyScope(tenantId, null), "anthropic", DefaultKey, DevUserId, CancellationToken.None);
            await keys.SetAsync(new ProviderKeyScope(tenantId, projectId), "anthropic", ProjectKey, DevUserId, CancellationToken.None);
        }

        var response = await _provider.GetRequiredService<ILlmClient>().CompleteAsync(
            new HarnessModels.LlmRequest(runId, "node1", tenantId, Prompt, Array.Empty<string>(), new Dictionary<string, string>()),
            CancellationToken.None);
        Assert.Null(response.ErrorMessage);

        _provider.GetRequiredService<TracerProvider>().ForceFlush(5000);
        var spans = _spans.Snapshot().Where(s => (string?)s.GetTagItem(TelemetryAttributeNames.PlatformRunId) == runId.ToString()).ToList();

        var chat = Assert.Single(spans, s => s.OperationName.StartsWith("chat ", StringComparison.Ordinal));
        Assert.Equal("chat", chat.GetTagItem(TelemetryAttributeNames.GenAiOperationName));
        Assert.Equal("claude-sonnet-5-5", chat.GetTagItem(TelemetryAttributeNames.GenAiRequestModel));
        Assert.Equal("claude-sonnet-5-5", chat.GetTagItem(TelemetryAttributeNames.GenAiResponseModel));
        Assert.Equal(10, chat.GetTagItem(TelemetryAttributeNames.GenAiUsageInputTokens));
        Assert.Equal(5, chat.GetTagItem(TelemetryAttributeNames.GenAiUsageOutputTokens));
        Assert.NotNull(chat.GetTagItem(TelemetryAttributeNames.GenAiSystem));
        Assert.Equal(projectId.ToString(), chat.GetTagItem(TelemetryAttributeNames.PlatformProjectId));
        Assert.Equal(DevUserId.ToString(), chat.GetTagItem(TelemetryAttributeNames.PlatformUserId));
        Assert.Equal(tenantId.ToString(), chat.GetTagItem(TelemetryAttributeNames.PlatformTenantId));
        Assert.NotNull(chat.GetTagItem(TelemetryAttributeNames.PlatformCostUsd));

        var everything = new StringBuilder();
        foreach (var span in _spans.Snapshot())
        {
            everything.AppendLine(span.DisplayName);
            foreach (var tag in span.TagObjects.ToList())
            {
                everything.AppendLine($"{tag.Key}={tag.Value}");
            }

            foreach (var item in span.Baggage.ToList())
            {
                everything.AppendLine($"{item.Key}={item.Value}");
            }
        }

        lock (_measurements)
        {
            foreach (var measurement in _measurements)
            {
                foreach (var tag in measurement.Tags)
                {
                    everything.AppendLine($"{tag.Key}={tag.Value}");
                }
            }
        }

        var text = everything.ToString();
        foreach (var forbidden in new[] { ProjectKey, DefaultKey, "PROMPT-MARKER", "REPLY-MARKER", "x-api-key", "Authorization" })
        {
            Assert.DoesNotContain(forbidden, text, StringComparison.OrdinalIgnoreCase);
        }

        lock (_measurements)
        {
            var tokenMeasurements = _measurements.Where(m => m.Name == TelemetryNames.MetricLlmTokens && (string?)m.Tags[TelemetryAttributeNames.PlatformProjectId] == projectId.ToString()).ToList();
            Assert.Equal(2, tokenMeasurements.Count);
            Assert.All(tokenMeasurements, m => Assert.Equal(DevUserId.ToString(), m.Tags[TelemetryAttributeNames.PlatformUserId]));
            foreach (var measurement in _measurements)
            {
                foreach (var forbiddenTag in TelemetryAttributeNames.NeverMetricTags)
                {
                    Assert.DoesNotContain(forbiddenTag, measurement.Tags.Keys);
                }
            }
        }
    }
}
