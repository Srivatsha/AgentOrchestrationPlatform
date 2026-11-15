// File: RedactionSharedCodeTests.cs
// Proves two things from component-technical-specification.md §13:
// (1) DefaultRedactionFilter actually redacts secret/PII-shaped content (Security
//     checklist: "LLM spans carry redacted content only"), and
// (2) OpenInferenceLlmSpanEmitter routes prompt/completion text through the exact
//     same IRedactionFilter type rather than a second, potentially-drifting
//     implementation of its own (Definition of Done: "verify this is actually shared
//     code, not a second implementation that can drift") - proven by injecting a
//     hand-written IRedactionFilter double and asserting the exported span's
//     attributes carry exactly what that double returns, not the raw input.

using AgentPlatform.Observability.Application.Dtos;
using AgentPlatform.Observability.Application.Interfaces;
using AgentPlatform.Observability.Application.Models;
using AgentPlatform.Observability.Application.Services;
using AgentPlatform.Observability.Domain.ValueObjects;
using AgentPlatform.Observability.Infrastructure.ExternalServices;
using AgentPlatform.Observability.Tests.Fakes;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AgentPlatform.Observability.Tests;

public class RedactionSharedCodeTests
{
    /// <summary>Asserts DefaultRedactionFilter strips email, secret-assignment, and credit-card-shaped substrings.</summary>
    [Fact]
    public void DefaultRedactionFilter_RedactsEmailsAndSecretsAndCardNumbers()
    {
        var filter = new DefaultRedactionFilter();

        var result = filter.Redact("contact me at alice@example.com, api_key: sk-abcdefgh12345678, card 4111 1111 1111 1111");

        Assert.DoesNotContain("alice@example.com", result);
        Assert.DoesNotContain("sk-abcdefgh12345678", result);
        Assert.DoesNotContain("4111 1111 1111 1111", result);
        Assert.Contains("[REDACTED_EMAIL]", result);
        Assert.Contains("[REDACTED_SECRET]", result);
        Assert.Contains("[REDACTED_NUMBER]", result);
    }

    /// <summary>
    /// A redaction double distinct enough from the real filter's output that "the span
    /// carries whatever this double returned" can only be true if the emitter actually
    /// called it, rather than applying its own inline redaction logic.
    /// </summary>
    private sealed class MarkerRedactionFilter : IRedactionFilter
    {
        /// <summary>One sentence: replaces content with a marker encoding only its length, so a test can distinguish "was redacted by this filter" from "was left as raw input."</summary>
        /// <param name="content">The text that would be redacted.</param>
        /// <returns>A marker string, never the original content.</returns>
        public string Redact(string content) => $"[MARKER-REDACTED:{content.Length}]";
    }

    /// <summary>
    /// Asserts EmitLlmCallSpan's exported span attributes carry the injected
    /// IRedactionFilter's output, not the raw prompt/completion text - proving the
    /// emitter actually calls the shared filter rather than redacting inline itself.
    /// </summary>
    [Fact]
    public async Task EmitLlmCallSpan_UsesInjectedRedactionFilter_NotRawContent()
    {
        var capturingExporter = new CapturingExporter();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IRedactionFilter, MarkerRedactionFilter>();
        // Prompt and response content is off by default (build-opentelemetry); this test is about what the
        // content looks like WHEN it is switched on, so switch it on.
        services.Configure<AgentPlatform.Observability.Infrastructure.DependencyInjection.ObservabilityOptions>(o => o.CaptureContent = true);
        services.AddKeyedSingleton<ITelemetryExporter>("llm", capturingExporter);
        services.AddSingleton<ILlmSpanEmitter, OpenInferenceLlmSpanEmitter>();
        await using var provider = services.BuildServiceProvider();

        var emitter = provider.GetRequiredService<ILlmSpanEmitter>();
        const string rawPrompt = "the secret prompt";
        const string rawCompletion = "the secret completion";

        emitter.EmitLlmCallSpan(new LlmCallTelemetry(
            NodeId: new NodeId("node-1"),
            ModelId: "test-model",
            Provider: "test-provider",
            PromptTokens: 1,
            CompletionTokens: 1,
            Latency: TimeSpan.FromMilliseconds(1),
            CostUsd: 0m,
            PromptText: rawPrompt,
            CompletionText: rawCompletion));

        var arrived = await capturingExporter.WaitForAnyAsync(TimeSpan.FromSeconds(3));
        Assert.True(arrived, "Expected the capturing exporter to receive the exported span within the timeout.");

        var span = Assert.Single(capturingExporter.Received);
        Assert.Equal($"[MARKER-REDACTED:{rawPrompt.Length}]", span.Attributes["input.value"]);
        Assert.Equal($"[MARKER-REDACTED:{rawCompletion.Length}]", span.Attributes["output.value"]);
        Assert.DoesNotContain(rawPrompt, span.Attributes["input.value"]);
        Assert.DoesNotContain(rawCompletion, span.Attributes["output.value"]);
    }
}
