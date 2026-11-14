// File: PropagationTests.cs
// Proves W3C trace context crosses the cross-process hops (Runner to Platform API /internal/v1, Runner to Credential Broker) by plain
// HttpClient instrumentation from the one adapter registration: an outgoing request made inside a span carries a traceparent header with
// that span's trace id, so the receiving host's ASP.NET Core instrumentation continues the same trace. A local listener on port 8698 stands
// in for the receiving host; it also checks that no Authorization header content is copied anywhere by the instrumentation.

using System.Diagnostics;
using System.Net;
using AgentPlatform.Observability.Application.Telemetry;
using Xunit;

namespace AgentPlatform.Observability.OpenTelemetry.Tests;

/// <summary>HTTP propagation tests.</summary>
public sealed class PropagationTests
{
    /// <summary>An HttpClient call made inside a platform span carries that span's trace id in traceparent, and the client span has no bearer token in its tags.</summary>
    [Fact]
    public async Task HttpClientCall_CarriesTraceParent_OfTheCurrentSpan_AndRecordsNoAuthorization()
    {
        using var harness = TelemetryHarness.Create(new Dictionary<string, string?>
        {
            ["Observability:GeneralTraceExporter"] = "Null",
            ["Observability:LlmSpanExporter"] = "Null",
        });
        using var listener = new HttpListener();
        listener.Prefixes.Add("http://127.0.0.1:8698/");
        listener.Start();
        string? seenTraceParent = null;
        var serve = Task.Run(async () =>
        {
            var context = await listener.GetContextAsync();
            seenTraceParent = context.Request.Headers["traceparent"];
            context.Response.StatusCode = 204;
            context.Response.Close();
        });

        ActivityTraceId expectedTrace;
        using (var node = PlatformTelemetry.Source.StartActivity(TelemetryNames.NodeActivity)!)
        {
            expectedTrace = node.TraceId;
            using var client = new HttpClient();
            using var request = new HttpRequestMessage(HttpMethod.Get, "http://127.0.0.1:8698/hooks/SECRETPATH123?token=SECRETQUERY456");
            request.Headers.TryAddWithoutValidation("Authorization", "Bearer eyJhbGciOiJSUzI1NiJ9.placeholder.signature");
            (await client.SendAsync(request)).Dispose();
        }

        await serve;
        listener.Stop();

        Assert.NotNull(seenTraceParent);
        Assert.Contains(expectedTrace.ToString(), seenTraceParent);

        var clientSpan = Assert.Single(harness.ExportedSpans(), s => s.Kind == ActivityKind.Client && s.TraceId == expectedTrace);
        var text = string.Join('\n', clientSpan.TagObjects.Select(t => $"{t.Key}={t.Value}"));
        Assert.DoesNotContain("Bearer", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("eyJ", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Authorization", text, StringComparison.OrdinalIgnoreCase);
        // A URL can hold a secret in its path or query; only the origin is recorded.
        Assert.DoesNotContain("SECRETPATH123", text, StringComparison.Ordinal);
        Assert.DoesNotContain("SECRETQUERY456", text, StringComparison.Ordinal);
        Assert.Equal("http://127.0.0.1:8698/", clientSpan.GetTagItem("url.full"));
    }
}
