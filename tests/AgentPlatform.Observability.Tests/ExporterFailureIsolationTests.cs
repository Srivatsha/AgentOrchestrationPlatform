// File: ExporterFailureIsolationTests.cs
// Proves component-technical-specification.md §13's fire-and-forget requirement for
// real: "an exporter failure must never propagate as an exception to the caller."
// Exercises both ITraceEnricher.EnrichCurrentTrace and ILlmSpanEmitter.EmitLlmCallSpan
// against a fake exporter that always throws, covering both the synchronous-throw
// shape (the easy-to-get-wrong case - see SyncThrowingExporter's own header) and the
// asynchronous-fault shape.

using AgentPlatform.Observability.Application.Dtos;
using AgentPlatform.Observability.Application.Interfaces;
using AgentPlatform.Observability.Application.Services;
using AgentPlatform.Observability.Domain.ValueObjects;
using AgentPlatform.Observability.Infrastructure.ExternalServices;
using AgentPlatform.Observability.Tests.Fakes;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AgentPlatform.Observability.Tests;

public class ExporterFailureIsolationTests
{
    /// <summary>
    /// One sentence: builds a minimal container with a single always-throwing
    /// exporter registered under both the "general" and "llm" keys.
    /// </summary>
    /// <param name="throwingExporter">The fake exporter to register under both keys.</param>
    /// <returns>A built <see cref="ServiceProvider"/>.</returns>
    private static ServiceProvider BuildProvider(ITelemetryExporter throwingExporter)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IRedactionFilter, DefaultRedactionFilter>();
        services.AddKeyedSingleton("general", throwingExporter);
        services.AddKeyedSingleton("llm", throwingExporter);
        services.AddSingleton<ITraceEnricher, ActivityTraceEnricher>();
        services.AddSingleton<ILlmSpanEmitter, OpenInferenceLlmSpanEmitter>();
        return services.BuildServiceProvider();
    }

    /// <summary>One sentence: a minimal, valid LlmCallTelemetry for tests that don't care about its specific values.</summary>
    /// <returns>A sample telemetry record.</returns>
    private static LlmCallTelemetry SampleTelemetry() => new(
        NodeId: new NodeId("node-under-test"),
        ModelId: "test-model",
        Provider: "test-provider",
        PromptTokens: 10,
        CompletionTokens: 5,
        Latency: TimeSpan.FromMilliseconds(50),
        CostUsd: 0.001m,
        PromptText: "prompt text",
        CompletionText: "completion text");

    /// <summary>
    /// Asserts that ITraceEnricher.EnrichCurrentTrace does not throw when every
    /// registered "general" exporter fails, whether it fails synchronously or
    /// asynchronously.
    /// </summary>
    /// <param name="exporterType">The fake exporter type to register, supplied by the [Theory] data.</param>
    [Theory]
    [InlineData(typeof(SyncThrowingExporter))]
    [InlineData(typeof(AsyncThrowingExporter))]
    public void EnrichCurrentTrace_WithThrowingExporter_DoesNotThrow(Type exporterType)
    {
        var exporter = (ITelemetryExporter)Activator.CreateInstance(exporterType)!;
        using var provider = BuildProvider(exporter);
        var enricher = provider.GetRequiredService<ITraceEnricher>();

        var exception = Record.Exception(() =>
            enricher.EnrichCurrentTrace(new RunId(Guid.NewGuid()), new TenantId(Guid.NewGuid()), new WorkflowVersionId(Guid.NewGuid())));

        Assert.Null(exception);
    }

    /// <summary>
    /// Asserts that ILlmSpanEmitter.EmitLlmCallSpan does not throw when every
    /// registered "llm" exporter fails, whether it fails synchronously or
    /// asynchronously.
    /// </summary>
    /// <param name="exporterType">The fake exporter type to register, supplied by the [Theory] data.</param>
    [Theory]
    [InlineData(typeof(SyncThrowingExporter))]
    [InlineData(typeof(AsyncThrowingExporter))]
    public void EmitLlmCallSpan_WithThrowingExporter_DoesNotThrow(Type exporterType)
    {
        var exporter = (ITelemetryExporter)Activator.CreateInstance(exporterType)!;
        using var provider = BuildProvider(exporter);
        var emitter = provider.GetRequiredService<ILlmSpanEmitter>();

        var exception = Record.Exception(() => emitter.EmitLlmCallSpan(SampleTelemetry()));

        Assert.Null(exception);
    }
}
