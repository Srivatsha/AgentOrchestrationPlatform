// File: SanitizingProcessorFailureTests.cs
// N-2 (build-opentelemetry re-review): the exception-event backstop is reflection based; if it throws, the tag removal and redaction
// steps must already have run (the processor must not fail open).

using System.Diagnostics;
using AgentPlatform.Observability.Application.Interfaces;
using Xunit;

namespace AgentPlatform.Observability.OpenTelemetry.Tests;

/// <summary>Tests that a failing exception-event backstop cannot skip tag sanitizing.</summary>
public sealed class SanitizingProcessorFailureTests
{
    private const string Secret = "FAILOPEN-SECRET-77aa";

    private sealed class MaskingFilter : IRedactionFilter
    {
        /// <summary>Masks the test secret.</summary>
        public string Redact(string content) => content.Replace(Secret, "[REDACTED]");
    }

    /// <summary>N-2: with the backstop throwing, a removed tag is gone and a free-text tag is redacted.</summary>
    /// <remarks>
    /// Steps:
    /// 1. Start a span from an instrumentation-named source with a query tag and a secret-bearing tag.
    /// 2. Run the processor whose backstop throws.
    /// 3. Assert OnEnd did not throw, the query tag is removed and the secret tag is redacted.
    /// </remarks>
    [Fact]
    public void BackstopThrowing_TagsAreStillRemovedAndRedacted()
    {
        using var source = new ActivitySource("Microsoft.AspNetCore.FailOpenProbe");
        using var listener = new ActivityListener
        {
            ShouldListenTo = s => s.Name == source.Name,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
        };
        ActivitySource.AddActivityListener(listener);
        var processor = new SanitizingProcessor(new MaskingFilter(), _ => throw new InvalidOperationException("reflection broke"));

        using var activity = source.StartActivity("probe")!;
        activity.SetTag("url.query", "token=" + Secret);
        activity.SetTag("custom.note", "failed with " + Secret);

        var ex = Record.Exception(() => processor.OnEnd(activity));

        Assert.Null(ex);
        Assert.Null(activity.GetTagItem("url.query"));
        Assert.Equal("failed with [REDACTED]", activity.GetTagItem("custom.note"));
    }
}
