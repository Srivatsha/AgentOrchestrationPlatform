// File: CorrelationTests.cs
// The real, end-to-end correlation test this chunk's Definition of Done names
// explicitly: "a fake end-to-end call produces the same RunId in a log line, a
// general trace span, and an LLM span." This wires the library up through
// AddObservability exactly as a real host would (in-memory configuration standing in
// for appsettings.json, NLog wired via NLog.Extensions.Logging exactly per the
// solution-wide Logging convention - no Console.WriteLine, no AddConsole()), then:
// 1. calls ITraceEnricher.EnrichCurrentTrace (the run's true entry point),
// 2. logs a line through plain ILogger<T> (nothing observability-specific about the
//    call site - this is what any other component's code already does today), and
// 3. calls ILlmSpanEmitter.EmitLlmCallSpan (standing in for the Gateway),
// then reads back the real NLog output file and the two real exporter output files
// and asserts the same RunId string appears in all three - proving the correlation
// chain end to end, not by construction/inspection of the code.

using System.Text.Json;
using AgentPlatform.Observability.Application.Dtos;
using AgentPlatform.Observability.Application.Interfaces;
using AgentPlatform.Observability.Domain.ValueObjects;
using AgentPlatform.Observability.Infrastructure.DependencyInjection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NLog.Extensions.Logging;
using Xunit;

namespace AgentPlatform.Observability.Tests;

public class CorrelationTests
{
    /// <summary>
    /// Runs a fake end-to-end call (enrich, log, emit) through a real DI container
    /// wired exactly as a consuming host would, and asserts the same RunId shows up
    /// in the real NLog output file, the real general-trace exporter's file, and the
    /// real LLM-span exporter's file - this chunk's Definition of Done correlation test.
    /// </summary>
    [Fact]
    public async Task EndToEndRun_ProducesSameRunId_InLogLine_GeneralTraceSpan_AndLlmSpan()
    {
        var runId = new RunId(Guid.NewGuid());
        var tenantId = new TenantId(Guid.NewGuid());
        var versionId = new WorkflowVersionId(Guid.NewGuid());

        var testRoot = Path.Combine(AppContext.BaseDirectory, "correlation-test-output", Guid.NewGuid().ToString("N"));
        var generalTracePath = Path.Combine(testRoot, "traces.jsonl");
        var llmSpanPath = Path.Combine(testRoot, "llm-spans.jsonl");

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Observability:SampleRate"] = "1.0",
                ["Observability:GeneralTraceExporter"] = "File",
                ["Observability:LlmSpanExporter"] = "File",
                ["Observability:GeneralTraceFilePath"] = generalTracePath,
                ["Observability:LlmSpanFilePath"] = llmSpanPath,
            })
            .Build();

        var services = new ServiceCollection();

        // Same NLog wiring the platform-wide Logging convention requires of every real
        // host's Program.cs: ClearProviders() + AddNLog(), never AddConsole().
        services.AddLogging(builder =>
        {
            builder.ClearProviders();
            builder.AddNLog();
        });

        services.AddObservability(configuration);

        await using var provider = services.BuildServiceProvider();

        var enricher = provider.GetRequiredService<ITraceEnricher>();
        var emitter = provider.GetRequiredService<ILlmSpanEmitter>();
        var logger = provider.GetRequiredService<ILogger<CorrelationTests>>();

        // 1. The run's true entry point.
        enricher.EnrichCurrentTrace(runId, tenantId, versionId);

        // 2. An ordinary log call - no observability-specific code at the call site.
        logger.LogInformation("Run dispatched for workflow version {WorkflowVersionId}.", versionId.Value);

        // 3. Standing in for the Gateway's one LLM call.
        emitter.EmitLlmCallSpan(new LlmCallTelemetry(
            NodeId: new NodeId("llm-node-1"),
            ModelId: "claude-sonnet-5",
            Provider: "anthropic",
            PromptTokens: 120,
            CompletionTokens: 64,
            Latency: TimeSpan.FromMilliseconds(430),
            CostUsd: 0.0123m,
            PromptText: "Summarize the run.",
            CompletionText: "The run completed successfully."));

        // Exports are fire-and-forget; give the background tasks a real, bounded
        // window to land before reading their files back.
        var generalSpanContent = await WaitForFileContentContainingAsync(generalTracePath, runId.ToString(), TimeSpan.FromSeconds(5));
        var llmSpanContent = await WaitForFileContentContainingAsync(llmSpanPath, runId.ToString(), TimeSpan.FromSeconds(5));

        NLog.LogManager.Flush();
        var logFilePath = Path.Combine(AppContext.BaseDirectory, "observability-logs", $"test-{DateTime.Now:yyyy-MM-dd}.log");
        var logContent = await WaitForFileContentContainingAsync(logFilePath, runId.ToString(), TimeSpan.FromSeconds(5));

        // The same RunId, verified across three independent, real output surfaces.
        Assert.Contains(runId.ToString(), logContent);
        Assert.Contains(runId.ToString(), generalSpanContent);
        Assert.Contains(runId.ToString(), llmSpanContent);

        // Extra structural sanity: the general span is the "run.start" one, and the
        // LLM span really is the OpenInference-shaped "llm.call" span carrying the
        // node ID from this specific call.
        using var generalDoc = JsonDocument.Parse(generalSpanContent.TrimEnd('\n', '\r'));
        Assert.Equal("run.start", generalDoc.RootElement.GetProperty("SpanName").GetString());

        using var llmDoc = JsonDocument.Parse(llmSpanContent.TrimEnd('\n', '\r'));
        Assert.Equal("llm.call", llmDoc.RootElement.GetProperty("SpanName").GetString());
        Assert.Equal("llm-node-1", llmDoc.RootElement.GetProperty("Attributes").GetProperty("node.id").GetString());
    }

    /// <summary>
    /// One sentence: polls <paramref name="filePath"/> until it exists and contains
    /// <paramref name="expectedSubstring"/>, or the timeout elapses.
    /// </summary>
    /// <param name="filePath">The file to poll.</param>
    /// <param name="expectedSubstring">The substring to wait for.</param>
    /// <param name="timeout">How long to keep polling before failing.</param>
    /// <returns>The file's content once the substring is found.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Loop, re-reading the file every 50ms, until it both exists and contains
    ///    the expected substring - this is what makes the test real rather than
    ///    racy: the exporters and NLog's own file target both write asynchronously
    ///    off the calling thread.
    /// 2. Fail with a descriptive assertion once the timeout elapses without a match,
    ///    rather than hanging indefinitely.
    /// </remarks>
    private static async Task<string> WaitForFileContentContainingAsync(string filePath, string expectedSubstring, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (File.Exists(filePath))
            {
                string content;
                try
                {
                    content = await File.ReadAllTextAsync(filePath);
                }
                catch (IOException)
                {
                    // Another writer has the file locked mid-write; retry.
                    await Task.Delay(50);
                    continue;
                }

                if (content.Contains(expectedSubstring, StringComparison.Ordinal))
                {
                    return content;
                }
            }

            await Task.Delay(50);
        }

        Assert.Fail($"Timed out waiting for '{filePath}' to contain '{expectedSubstring}'.");
        return string.Empty; // unreachable
    }
}
