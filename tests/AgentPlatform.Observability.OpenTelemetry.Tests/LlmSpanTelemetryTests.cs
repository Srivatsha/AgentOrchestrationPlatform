// File: LlmSpanTelemetryTests.cs
// Tests of the LLM span and metric content (build-opentelemetry), through the REAL Gateway publisher adapter and the REAL emitter and
// the REAL OpenTelemetry adapter with an in-memory exporter: the GenAI and OpenInference attributes, project and user attribution,
// that no secret and no prompt or response text leaves by default (spans, the record exporters, and metric tags), that content passes
// the redaction filter when it is switched on, and that metric tags are bounded (never run or node ids).

using System.Diagnostics;
using AgentPlatform.LlmGateway.Application.Dtos;
using AgentPlatform.LlmGateway.Domain.Enums;
using AgentPlatform.LlmGateway.Infrastructure.ExternalServices;
using AgentPlatform.Observability.Application.Interfaces;
using AgentPlatform.Observability.Application.Models;
using AgentPlatform.Observability.Application.Telemetry;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AgentPlatform.Observability.OpenTelemetry.Tests;

/// <summary>An exporter that keeps every record it receives.</summary>
public sealed class RecordingExporter : ITelemetryExporter
{
    private readonly List<TelemetrySpanRecord> _records = new();

    /// <summary>The records received.</summary>
    public IReadOnlyList<TelemetrySpanRecord> Records
    {
        get
        {
            lock (_records)
            {
                return _records.ToList();
            }
        }
    }

    /// <inheritdoc/>
    public Task ExportAsync(TelemetrySpanRecord span, CancellationToken cancellationToken = default)
    {
        lock (_records)
        {
            _records.Add(span);
        }

        return Task.CompletedTask;
    }
}

/// <summary>LLM span and metric content tests.</summary>
public sealed class LlmSpanTelemetryTests
{
    private const string SecretPrompt = "PROMPT-MARKER-ALPHA my password: hunter2hunter2 and Bearer abcdefghij0123456789";
    private const string SecretCompletion = "COMPLETION-MARKER-BETA";

    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid Project = Guid.NewGuid();
    private static readonly Guid User = Guid.NewGuid();
    private static readonly Guid Run = Guid.NewGuid();
    private static readonly Guid Node = Guid.NewGuid();
    private static readonly Guid KeyRef = Guid.NewGuid();

    /// <summary>Builds a harness whose LLM span exporter is the given recorder, with content capture and sampling ratio set by the caller.</summary>
    private static TelemetryHarness Harness(RecordingExporter exporter, bool captureContent = false, double ratio = 1.0) =>
        TelemetryHarness.Create(
            new Dictionary<string, string?>
            {
                ["Observability:CaptureContent"] = captureContent.ToString(),
                ["Observability:Otlp:SamplingRatio"] = ratio.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["Observability:GeneralTraceExporter"] = "Null",
                ["Observability:LlmSpanExporter"] = "Null",
            },
            services => services.AddKeyedSingleton<ITelemetryExporter>("llm", exporter));

    /// <summary>
    /// Publishes one LLM call (a secret prompt and completion) through the Gateway adapter and the real emitter.
    /// </summary>
    /// <remarks>
    /// Steps:
    /// 1. Build the adapter over the harness emitter.
    /// 2. Build the request with project and user, and a response with tokens and cost (an error when asked).
    /// 3. Publish.
    /// </remarks>
    private static void PublishCall(TelemetryHarness harness, bool isError = false)
    {
        var publisher = new ObservabilityLlmCallTelemetryPublisherAdapter(harness.Provider.GetRequiredService<ILlmSpanEmitter>());
        var request = new LlmRequest(Run, Tenant, Node, "default", new[] { new LlmMessage("user", SecretPrompt) }, ProjectId: Project, UserId: User);
        var response = new LlmResponse("anthropic", "claude-test", SecretCompletion, 120, 34, TimeSpan.FromMilliseconds(250), 0.0123m, BudgetStatus.Ok,
            IsError: isError, ErrorMessage: isError ? "provider said no" : null, ProviderKeyRef: KeyRef);
        publisher.Publish(request, response);
    }

    /// <summary>An LLM call is exported with the OpenInference keys, the GenAI keys, and project, user, tenant, run, node and cost.</summary>
    [Fact]
    public void LlmSpan_CarriesGenAiAndOpenInferenceAttributes_WithProjectAndUser()
    {
        using var harness = Harness(new RecordingExporter());
        PublishCall(harness);

        var span = Assert.Single(harness.ExportedSpans(), s => s.OperationName.StartsWith("chat ", StringComparison.Ordinal));
        Assert.Equal("chat claude-test", span.OperationName);
        Assert.Equal(ActivityKind.Client, span.Kind);
        Assert.Equal("chat", span.GetTagItem(TelemetryAttributeNames.GenAiOperationName));
        Assert.Equal("anthropic", span.GetTagItem(TelemetryAttributeNames.GenAiSystem));
        Assert.Equal("claude-test", span.GetTagItem(TelemetryAttributeNames.GenAiRequestModel));
        Assert.Equal("claude-test", span.GetTagItem(TelemetryAttributeNames.GenAiResponseModel));
        Assert.Equal(120, span.GetTagItem(TelemetryAttributeNames.GenAiUsageInputTokens));
        Assert.Equal(34, span.GetTagItem(TelemetryAttributeNames.GenAiUsageOutputTokens));
        Assert.Equal("LLM", span.GetTagItem(TelemetryAttributeNames.OpenInferenceSpanKind));
        Assert.Equal("claude-test", span.GetTagItem(TelemetryAttributeNames.OpenInferenceModelName));
        Assert.Equal("anthropic", span.GetTagItem(TelemetryAttributeNames.OpenInferenceProvider));
        Assert.Equal(154, span.GetTagItem(TelemetryAttributeNames.OpenInferenceTotalTokens));
        Assert.Equal(Project.ToString(), span.GetTagItem(TelemetryAttributeNames.PlatformProjectId));
        Assert.Equal(User.ToString(), span.GetTagItem(TelemetryAttributeNames.PlatformUserId));
        Assert.Equal(Tenant.ToString(), span.GetTagItem(TelemetryAttributeNames.PlatformTenantId));
        Assert.Equal(Run.ToString(), span.GetTagItem(TelemetryAttributeNames.PlatformRunId));
        Assert.Equal(Node.ToString(), span.GetTagItem(TelemetryAttributeNames.PlatformNodeId));
        Assert.Equal(0.0123, (double)span.GetTagItem(TelemetryAttributeNames.PlatformCostUsd)!, 6);
    }

    /// <summary>By default no prompt or response text appears on any span, record or metric, and no key reference or secret either.</summary>
    [Fact]
    public async Task ByDefault_NoPromptResponseOrSecretLeavesAnywhere()
    {
        var exporter = new RecordingExporter();
        using var harness = Harness(exporter);
        PublishCall(harness);
        await Task.Delay(200);

        var everything = new List<string>();
        foreach (var span in harness.ExportedSpans())
        {
            everything.Add(span.DisplayName);
            everything.AddRange(span.TagObjects.Select(t => $"{t.Key}={t.Value}"));
            everything.AddRange(span.Baggage.Select(b => $"{b.Key}={b.Value}"));
        }

        foreach (var record in exporter.Records)
        {
            everything.AddRange(record.Attributes.Select(a => $"{a.Key}={a.Value}"));
        }

        foreach (var sample in harness.Samples)
        {
            everything.AddRange(sample.Tags.Select(t => $"{t.Key}={t.Value}"));
        }

        Assert.NotEmpty(everything);
        var text = string.Join('\n', everything);
        foreach (var forbidden in new[] { "PROMPT-MARKER", "COMPLETION-MARKER", "hunter2", "abcdefghij0123456789", KeyRef.ToString(), "Authorization", "api_key", "apikey" })
        {
            Assert.DoesNotContain(forbidden, text, StringComparison.OrdinalIgnoreCase);
        }

        Assert.DoesNotContain(everything, e => e.StartsWith("input.value", StringComparison.Ordinal) || e.StartsWith("output.value", StringComparison.Ordinal));
    }

    /// <summary>With content capture switched on the text is present but has passed the shared redaction filter.</summary>
    [Fact]
    public void WithContentCapture_TextIsPresentButRedacted()
    {
        using var harness = Harness(new RecordingExporter(), captureContent: true);
        PublishCall(harness);

        var span = Assert.Single(harness.ExportedSpans(), s => s.OperationName.StartsWith("chat ", StringComparison.Ordinal));
        var input = (string)span.GetTagItem(TelemetryAttributeNames.OpenInferenceInputValue)!;
        Assert.Contains("PROMPT-MARKER-ALPHA", input);
        Assert.DoesNotContain("hunter2hunter2", input);
        Assert.DoesNotContain("abcdefghij0123456789", input);
        Assert.Contains("COMPLETION-MARKER-BETA", (string)span.GetTagItem(TelemetryAttributeNames.OpenInferenceOutputValue)!);
    }

    /// <summary>Metrics carry tenant, project, user and model, and never a run id, node id or other unbounded label.</summary>
    [Fact]
    public void Metrics_CarryBoundedLabels_NeverRunOrNodeIds()
    {
        using var harness = Harness(new RecordingExporter());
        PublishCall(harness);

        var tokens = harness.Samples.Where(s => s.Instrument == TelemetryNames.MetricLlmTokens).ToList();
        Assert.Equal(2, tokens.Count);
        Assert.Contains(tokens, s => (string?)s.Tags[TelemetryAttributeNames.TokenDirection] == "input" && s.Value == 120);
        Assert.Contains(tokens, s => (string?)s.Tags[TelemetryAttributeNames.TokenDirection] == "output" && s.Value == 34);
        var first = tokens[0].Tags;
        Assert.Equal(Tenant.ToString(), first[TelemetryAttributeNames.PlatformTenantId]);
        Assert.Equal(Project.ToString(), first[TelemetryAttributeNames.PlatformProjectId]);
        Assert.Equal(User.ToString(), first[TelemetryAttributeNames.PlatformUserId]);
        Assert.Equal("claude-test", first[TelemetryAttributeNames.MetricModel]);
        Assert.Contains(harness.Samples, s => s.Instrument == TelemetryNames.MetricLlmCost && Math.Abs(s.Value - 0.0123) < 1e-9);
        Assert.Contains(harness.Samples, s => s.Instrument == TelemetryNames.MetricLlmDuration && Math.Abs(s.Value - 0.25) < 1e-6);

        foreach (var sample in harness.Samples)
        {
            foreach (var forbidden in TelemetryAttributeNames.NeverMetricTags)
            {
                Assert.DoesNotContain(forbidden, sample.Tags.Keys);
            }
        }
    }

    /// <summary>A failed call is an Error span and is exported even when the sampling ratio is zero.</summary>
    [Fact]
    public void ErrorLlmSpan_IsExported_EvenAtSampleRatioZero()
    {
        using var harness = Harness(new RecordingExporter(), ratio: 0.0);
        PublishCall(harness, isError: true);
        PublishCall(harness, isError: false);

        var chats = harness.ExportedSpans().Where(s => s.OperationName.StartsWith("chat ", StringComparison.Ordinal)).ToList();
        var exported = Assert.Single(chats);
        Assert.Equal(ActivityStatusCode.Error, exported.Status);
    }

    /// <summary>The record-based exporters (File or a fake) receive the same GenAI and project attributes, with no content.</summary>
    [Fact]
    public async Task RecordExporter_ReceivesGenAiAndProjectAttributes()
    {
        var exporter = new RecordingExporter();
        using var harness = Harness(exporter);
        PublishCall(harness);
        await Task.Delay(200);

        var record = Assert.Single(exporter.Records);
        Assert.Equal("claude-test", record.Attributes[TelemetryAttributeNames.GenAiRequestModel]);
        Assert.Equal(Project.ToString(), record.Attributes[TelemetryAttributeNames.PlatformProjectId]);
        Assert.Equal(User.ToString(), record.Attributes[TelemetryAttributeNames.PlatformUserId]);
    }
}
