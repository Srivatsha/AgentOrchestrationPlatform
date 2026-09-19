// File: SamplingPolicyTests.cs
// Proves component-technical-specification.md §13's stated sampling requirement:
// "tail-based sampling that always keeps error traces, regardless of sample rate."

using AgentPlatform.Observability.Application.Services;
using AgentPlatform.Observability.Application.Models;
using Xunit;

namespace AgentPlatform.Observability.Tests;

public class SamplingPolicyTests
{
    private static TelemetrySpanRecord MakeSpan(bool isError) => new(
        TraceId: "trace-1",
        SpanId: "span-1",
        SpanName: "test.span",
        SpanKind: "general",
        StartTimeUtc: DateTimeOffset.UtcNow,
        Duration: TimeSpan.FromMilliseconds(1),
        IsError: isError,
        Attributes: new Dictionary<string, string>());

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

    [Fact]
    public void ShouldExport_NonErrorSpan_IsNeverExported_AtZeroSampleRate()
    {
        var policy = new AlwaysKeepErrorsSamplingPolicy();

        var result = policy.ShouldExport(MakeSpan(isError: false), configuredSampleRate: 0.0);

        Assert.False(result);
    }

    [Fact]
    public void ShouldExport_NonErrorSpan_IsAlwaysExported_AtFullSampleRate()
    {
        var policy = new AlwaysKeepErrorsSamplingPolicy();

        var result = policy.ShouldExport(MakeSpan(isError: false), configuredSampleRate: 1.0);

        Assert.True(result);
    }
}
