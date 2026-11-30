// File: OpenTelemetryRunTraceTests.cs
// End-to-end proof (build-opentelemetry) that ONE RUN IS ONE TRACE across the Platform API side and the Runner, over a real SQL-backed
// Durable Task hub, with the real OpenTelemetry adapter and an in-memory exporter:
//   1. A real ASP.NET Core host (Kestrel on a 86xx port, the real ASP.NET Core instrumentation from AddPlatformTelemetry) exposes one
//      route that calls the REAL Gateway run dispatcher (DurableTaskWorkflowRunDispatcher), exactly as the Platform API's run start does.
//      This stands in for the whole Platform API host: the request span, the run-start span and the trace-context capture are the real
//      code; authentication, tenancy and the workflow registry are not part of what is being proved.
//   2. The REAL WorkflowOrchestration, REAL NodeExecutionActivity / RecordRunEndActivity and the real run span tracker execute the run
//      in-process. One node ("test.llm") publishes an LLM call through the REAL Gateway publisher adapter and the REAL span emitter, as
//      the LLM Gateway does for any node that calls a model.
// Asserted: the request span, the run-start span, the run span, every node span and the LLM span share one TraceId and nest as
// request > run.start > run > node > chat; run and node spans carry run and tenant; the run metrics were recorded; and an older-style
// input with no trace context still runs (its spans simply start a new trace).

using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Net;
using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentRunner.Application.Models;
using AgentPlatform.AgentRunner.Tests.TestSupport;
using AgentPlatform.LlmGateway.Application.Dtos;
using AgentPlatform.LlmGateway.Domain.Enums;
using AgentPlatform.LlmGateway.Infrastructure.ExternalServices;
using AgentPlatform.Observability.Application.Services;
using AgentPlatform.Observability.Application.Telemetry;
using AgentPlatform.Observability.Infrastructure.ExternalServices;
using AgentPlatform.Observability.OpenTelemetry;
using AgentPlatform.WebApiGateway.Domain.ValueObjects;
using AgentPlatform.WebApiGateway.Infrastructure.ExternalServices;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using DurableTask.Core;
using DurableTask.Core.Serializing;
using DurableTask.SqlServer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Newtonsoft.Json;
using OpenTelemetry;
using OpenTelemetry.Trace;
using Xunit;
using static AgentPlatform.AgentRunner.Tests.TestSupport.ControlFlowSeeding;

namespace AgentPlatform.AgentRunner.Tests.Integration;

/// <summary>One run is one trace across the Platform API run start and the Runner.</summary>
public sealed class OpenTelemetryRunTraceTests : IAsyncLifetime
{
    private const string BaseAddress = "http://127.0.0.1:8611";
    private static readonly TimeSpan RunTimeout = TimeSpan.FromSeconds(90);

    private readonly SynchronizedSpanSink _spans = new();
    private readonly ExecutionLog _log = new();
    private readonly SqlTestSupport.RowSet _rows = new(); // the workflows and runs this class seeds in the fixed Test Main tenant (queue step 16)
    private InProcessDtfHost _host = null!;
    private WebApplication _app = null!;
    private HttpClient _http = null!;
    private Guid _tenantId;

    /// <summary>A node that makes one LLM call through the real Gateway publisher adapter and emitter.</summary>
    private sealed class LlmNodeExecutor : INodeExecutor
    {
        private readonly ObservabilityLlmCallTelemetryPublisherAdapter _publisher = new(
            new OpenInferenceLlmSpanEmitter(new DefaultRedactionFilter(), new[] { new NullTelemetryExporter() }, NullLogger<OpenInferenceLlmSpanEmitter>.Instance));

        /// <summary>Claims only the test.llm node type.</summary>
        public bool CanHandle(string nodeType) => nodeType == "test.llm";

        /// <summary>
        /// Publishes one LLM call through the real Gateway adapter and emitter, then reports success.
        /// </summary>
        /// <remarks>
        /// Steps:
        /// 1. Build a request for the running run and tenant, and a canned response with token counts and cost.
        /// 2. Publish both through the publisher, which emits the LLM span as a child of the node span.
        /// 3. Return a Succeeded result.
        /// </remarks>
        public Task<NodeResult> ExecuteAsync(NodeContext context, CancellationToken cancellationToken)
        {
            _publisher.Publish(
                new LlmRequest(context.RunId, context.TenantId, Guid.NewGuid(), "default", new[] { new LlmMessage("user", "hello") }, ProjectId: Guid.NewGuid(), UserId: Guid.NewGuid()),
                new LlmResponse("test-provider", "test-model", "hi", 11, 7, TimeSpan.FromMilliseconds(30), 0.002m, BudgetStatus.Ok));
            return Task.FromResult(NodeResult.Succeeded(context.NodeId, outputPayloadJson: null, outputSummary: "llm"));
        }
    }

    /// <summary>Starts the Runner host, the stand-in Platform API host with real instrumentation, and the in-memory exporter.</summary>
    public async Task InitializeAsync()
    {
        await using (var connection = await SqlTestSupport.OpenConnectionAsync())
        {
            _tenantId = await SqlTestSupport.SeedTenantAsync(connection, "Test Main");
        }

        _host = await InProcessDtfHost.StartAsync(new INodeExecutor[] { new EchoExecutor(_log), new LlmNodeExecutor() });

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls(BaseAddress);
        builder.Logging.ClearProviders();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["Observability:Exporter"] = "Null" });
        builder.Services.AddPlatformTelemetry(builder.Configuration);
        builder.Services.AddOpenTelemetry().WithTracing(t => t.AddInMemoryExporter(_spans));
        builder.Services.AddSingleton(sp => new DurableTaskWorkflowRunDispatcher(new TaskHubClient(
            new SqlOrchestrationService(new SqlOrchestrationServiceSettings(SqlTestSupport.ConnectionString, _host.Schema, _host.Schema)),
            new JsonDataConverter(new JsonSerializerSettings { TypeNameHandling = TypeNameHandling.None }))));
        _app = builder.Build();

        // The trace edge, registered exactly where src/PlatformApi/AgentPlatform.PlatformApi/Program.cs registers it: first in the pipeline, before
        // everything else, with a predicate that decides whether an /internal/v1 caller is a platform service. This stand-in host has no
        // authentication and no /internal/v1 route, so its predicate trusts nobody; /runs is a public route and is always re-rooted.
        _app.UsePublicTraceEdge(_ => Task.FromResult(false));
        _app.MapPost("/runs", async (Guid runId, Guid versionId, DurableTaskWorkflowRunDispatcher dispatcher) =>
        {
            await dispatcher.DispatchAsync(new RunId(runId), new WorkflowVersionId(versionId), "{}");
            return Results.Accepted();
        });
        await _app.StartAsync();
        _http = new HttpClient { BaseAddress = new Uri(BaseAddress) };
    }

    /// <summary>Stops the hosts.</summary>
    public async Task DisposeAsync()
    {
        _http.Dispose();
        await _app.DisposeAsync();
        await _host.DisposeAsync();
        await _rows.DisposeAsync();
    }

    /// <summary>
    /// Seeds a three-node workflow (echo, LLM, terminal) and a run history row for it.
    /// </summary>
    /// <remarks>
    /// Steps:
    /// 1. Seed the workflow version with the nodes and edges.
    /// 2. Seed the run history row for a new run id.
    /// 3. Return the run and version ids.
    /// </remarks>
    private async Task<(Guid RunId, Guid VersionId)> SeedRunAsync()
    {
        await using var connection = await SqlTestSupport.OpenConnectionAsync();
        var (_, version) = await SeedWorkflowAsync(connection, _tenantId, Guid.NewGuid(), "echo1",
            new[] { N("echo1", "test.echo"), N("llm", "test.llm"), N("end", "terminal") },
            new[] { E("echo1", "llm"), E("llm", "end") }, rows: _rows);
        var runId = Guid.NewGuid();
        await SqlTestSupport.SeedRunHistoryAsync(connection, runId, _tenantId, version, _rows);
        return (runId, version);
    }

    /// <summary>
    /// Flushes the tracer provider and returns every span exported so far.
    /// </summary>
    /// <remarks>
    /// Steps:
    /// 1. Force a flush so batched spans reach the in-memory exporter.
    /// 2. Return a snapshot of the sink.
    /// </remarks>
    private IReadOnlyList<Activity> Flush()
    {
        _app.Services.GetRequiredService<TracerProvider>().ForceFlush(5000);
        return _spans.Snapshot();
    }

    /// <summary>The request, run-start, run, node and LLM spans of one run share one trace and nest correctly.</summary>
    [Fact]
    public async Task OneRun_IsOneTrace_AcrossPlatformApiRunStartAndRunner()
    {
        var (runId, versionId) = await SeedRunAsync();
        var runMeasurements = new List<(string Name, double Value, string? Outcome)>();
        using var meters = new MeterListener();
        meters.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Meter.Name == TelemetryNames.MeterName)
            {
                listener.EnableMeasurementEvents(instrument);
            }
        };
        meters.SetMeasurementEventCallback<long>((i, v, tags, _) => { lock (runMeasurements) { runMeasurements.Add((i.Name, v, TagValue(tags))); } });
        meters.SetMeasurementEventCallback<double>((i, v, tags, _) => { lock (runMeasurements) { runMeasurements.Add((i.Name, v, TagValue(tags))); } });
        meters.Start();

        var response = await _http.PostAsync($"/runs?runId={runId}&versionId={versionId}", null);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var outcome = await _host.WaitAsync(runId, RunTimeout);
        Assert.True(outcome.Output!.Succeeded);

        var spans = Flush();
        var request = Assert.Single(spans, s => s.Kind == ActivityKind.Server && s.DisplayName.Contains("runs", StringComparison.Ordinal));
        var runStart = Assert.Single(spans, s => s.OperationName == TelemetryNames.RunStartActivity && s.TraceId == request.TraceId);
        var run = Assert.Single(spans, s => s.OperationName == TelemetryNames.RunActivity && s.TraceId == request.TraceId);
        var nodes = spans.Where(s => s.OperationName == TelemetryNames.NodeActivity && s.TraceId == request.TraceId).ToList();
        var chat = Assert.Single(spans, s => s.OperationName == "chat test-model" && s.TraceId == request.TraceId);

        Assert.Equal(3, nodes.Count);
        Assert.Equal(request.SpanId, runStart.ParentSpanId);
        Assert.Equal(runStart.SpanId, run.ParentSpanId);
        Assert.All(nodes, n => Assert.Equal(run.SpanId, n.ParentSpanId));
        var llmNode = Assert.Single(nodes, n => (string?)n.GetTagItem(TelemetryAttributeNames.PlatformNodeId) == "llm");
        Assert.Equal(llmNode.SpanId, chat.ParentSpanId);
        Assert.Equal(runId.ToString(), run.GetTagItem(TelemetryAttributeNames.PlatformRunId));
        Assert.Equal(_tenantId.ToString(), run.GetTagItem(TelemetryAttributeNames.PlatformTenantId));
        Assert.Equal("succeeded", run.GetTagItem(TelemetryAttributeNames.PlatformOutcome));
        Assert.All(nodes, n => Assert.Equal(runId.ToString(), n.GetTagItem(TelemetryAttributeNames.PlatformRunId)));
        Assert.Equal(runId.ToString(), chat.GetTagItem(TelemetryAttributeNames.PlatformRunId));
        Assert.NotNull(chat.GetTagItem(TelemetryAttributeNames.PlatformProjectId));
        Assert.NotNull(chat.GetTagItem(TelemetryAttributeNames.PlatformUserId));

        lock (runMeasurements)
        {
            Assert.Contains(runMeasurements, m => m.Name == TelemetryNames.MetricRunCount && m.Outcome == "succeeded");
            Assert.Contains(runMeasurements, m => m.Name == TelemetryNames.MetricRunDuration && m.Outcome == "succeeded");
        }
    }

    /// <summary>
    /// A run started by a public caller that sends its own traceparent is a trace of the platform's own: the run-start span nests under the
    /// public-edge root, the run, node and chat spans share the root's trace id (not the caller's), and the root links to the caller's context.
    /// </summary>
    /// <remarks>
    /// Steps:
    /// 1. POST the run start with a foreign sampled traceparent header.
    /// 2. Wait for the run to succeed, flush the exporter.
    /// 3. Find the public-edge root, then assert run.start is its child, run/node/chat share its trace id, that id differs from the
    ///    foreign one, no span of the foreign trace was exported, and the root carries a link to the foreign context.
    /// </remarks>
    [Fact]
    public async Task PublicRunStart_WithForeignTraceparent_ReRootsTheRunTrace_AndLinksTheCaller()
    {
        var (runId, versionId) = await SeedRunAsync();
        var foreignTrace = ActivityTraceId.CreateRandom();
        var foreignSpan = ActivitySpanId.CreateRandom();

        using var message = new HttpRequestMessage(HttpMethod.Post, $"/runs?runId={runId}&versionId={versionId}");
        message.Headers.Add("traceparent", $"00-{foreignTrace}-{foreignSpan}-01");
        using var response = await _http.SendAsync(message);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var outcome = await _host.WaitAsync(runId, RunTimeout);
        Assert.True(outcome.Output!.Succeeded);

        var spans = Flush();
        var root = Assert.Single(spans, s => s.OperationName == TelemetryNames.PublicRequestActivity);
        var runStart = Assert.Single(spans, s => s.OperationName == TelemetryNames.RunStartActivity && s.TraceId == root.TraceId);
        var run = Assert.Single(spans, s => s.OperationName == TelemetryNames.RunActivity && s.TraceId == root.TraceId);
        var nodes = spans.Where(s => s.OperationName == TelemetryNames.NodeActivity && s.TraceId == root.TraceId).ToList();
        var chat = Assert.Single(spans, s => s.OperationName == "chat test-model" && s.TraceId == root.TraceId);

        Assert.Equal(default, root.ParentSpanId);
        Assert.NotEqual(foreignTrace, root.TraceId);
        Assert.Equal(root.SpanId, runStart.ParentSpanId);
        Assert.Equal(runStart.SpanId, run.ParentSpanId);
        Assert.Equal(3, nodes.Count);
        Assert.All(nodes, n => Assert.Equal(run.SpanId, n.ParentSpanId));
        Assert.Equal(runId.ToString(), run.GetTagItem(TelemetryAttributeNames.PlatformRunId));
        Assert.NotEqual(default, chat.ParentSpanId);
        var link = Assert.Single(root.Links);
        Assert.Equal(foreignTrace, link.Context.TraceId);
        Assert.Equal(foreignSpan, link.Context.SpanId);
        Assert.DoesNotContain(spans, s => s.TraceId == foreignTrace);
    }

    /// <summary>A run dispatched with no trace context (an in-flight run from before this build) still runs, with its spans in a trace of their own.</summary>
    [Fact]
    public async Task RunWithoutTraceContext_StillRuns_AndStartsItsOwnTrace()
    {
        var (runId, versionId) = await SeedRunAsync();

        await _host.StartAsync(runId, versionId, "{}");
        var outcome = await _host.WaitAsync(runId, RunTimeout);
        Assert.True(outcome.Output!.Succeeded);

        var spans = Flush();
        var run = Assert.Single(spans, s => s.OperationName == TelemetryNames.RunActivity && (string?)s.GetTagItem(TelemetryAttributeNames.PlatformRunId) == runId.ToString());
        Assert.Equal(default, run.ParentSpanId);
        Assert.Equal(3, spans.Count(s => s.OperationName == TelemetryNames.NodeActivity && s.TraceId == run.TraceId));
    }

    /// <summary>
    /// Returns the platform outcome tag from a tag list, or null when absent.
    /// </summary>
    /// <remarks>
    /// Steps:
    /// 1. Walk the tags.
    /// 2. Return the string value of the outcome tag, else null.
    /// </remarks>
    private static string? TagValue(ReadOnlySpan<KeyValuePair<string, object?>> tags)
    {
        foreach (var tag in tags)
        {
            if (tag.Key == TelemetryAttributeNames.PlatformOutcome)
            {
                return tag.Value as string;
            }
        }

        return null;
    }
}
