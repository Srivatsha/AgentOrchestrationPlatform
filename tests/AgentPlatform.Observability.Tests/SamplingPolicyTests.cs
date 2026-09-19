// File: SamplingPolicyTests.cs
// Proves component-technical-specification.md §13's stated sampling requirement:
// "tail-based sampling that always keeps error traces, regardless of sample rate."

using AgentPlatform.Observability.Application.Services;
using AgentPlatform.Observability.Application.Models;
using Xunit;

namespace AgentPlatform.Observability.Tests;

public class SamplingPolicyTests
{
    /// <summary>One sentence: a minimal TelemetrySpanRecord with only IsError varied.</summary>
    /// <param name="isError">Whether the returned span should be flagged as an error.</param>
    /// <returns>The sample span.</returns>
    private static TelemetrySpanRecord MakeSpan(bool isError) => new(
        TraceId: "trace-1",
        SpanId: "span-1",
        SpanName: "test.span",
        SpanKind: "general",
        StartTimeUtc: DateTimeOffset.UtcNow,
        Duration: TimeSpan.FromMilliseconds(1),
        IsError: isError,
        Attributes: new Dictionary<string, string>());

    /// <summary>
    /// Asserts an error-flagged span is exported even at a 0.0 sample rate, using a
    /// fixed-seed Random that would otherwise sample it out - proving the "always" in
    /// "always keep error traces" isn't just a lucky random draw.
    /// </summary>
    [Fact]
    public void ShouldExport_ErrorSpan_IsAlwaysExported_EvenAtZeroSampleRate()
    {
        // A deterministic Random seeded to always return the value that would sample
        // OUT a non-error span, to prove the "always" claim isn't accidentally true
        // only because of a lucky random draw.
        var policy = new AlwaysKeepErrorsSamplingPolicy(new Random(Seed: 1));

        var result = policy.ShouldExport(MakeSpan(isError: true), configuredSampleRate: 0.0);

        Assert.True(result);
    }

    /// <summary>Asserts a non-error span is never exported when the configured sample rate is 0.0.</summary>
    [Fact]
    public void ShouldExport_NonErrorSpan_IsNeverExported_AtZeroSampleRate()
    {
        var policy = new AlwaysKeepErrorsSamplingPolicy();

        var result = policy.ShouldExport(MakeSpan(isError: false), configuredSampleRate: 0.0);

        Assert.False(result);
    }

    /// <summary>Asserts a non-error span is always exported when the configured sample rate is 1.0.</summary>
    [Fact]
    public void ShouldExport_NonErrorSpan_IsAlwaysExported_AtFullSampleRate()
    {
        var policy = new AlwaysKeepErrorsSamplingPolicy();

        var result = policy.ShouldExport(MakeSpan(isError: false), configuredSampleRate: 1.0);

        Assert.True(result);
    }
}
