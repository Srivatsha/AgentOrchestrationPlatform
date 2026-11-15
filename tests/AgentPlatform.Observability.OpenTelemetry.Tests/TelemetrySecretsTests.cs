// File: TelemetrySecretsTests.cs
// Security tests of what telemetry may contain (build-opentelemetry security controls T5, T6, T7, T8, T9), all on the real emitter and the
// real adapter with in-memory capture:
//   T5  the OTLP endpoint rules (remote plain http is refused, headers never go to remote plain http);
//   T6  an OTLP header value appears in no log line, span, metric or serialized options object;
//   T7  metric labels stay bounded when callers invent model names, and outcomes come from a closed set;
//   T8  no secret reaches any span tag, event or status, whether it comes from a failed provider call, a failed HttpClient call or a
//       failed SQL command;
//   T9  prompt and response content is off by default, redacted when on, and the host warns once at startup when it is on.

using System.Diagnostics;
using System.Diagnostics.Tracing;
using System.Text.Json;
using AgentPlatform.LlmGateway.Application.Dtos;
using AgentPlatform.LlmGateway.Domain.Enums;
using AgentPlatform.LlmGateway.Infrastructure.ExternalServices;
using AgentPlatform.Observability.Application.Interfaces;
using AgentPlatform.Observability.Application.Services;
using AgentPlatform.Observability.Application.Telemetry;
using AgentPlatform.Observability.Infrastructure.DependencyInjection;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using OpenTelemetry.Exporter;
using Xunit;

namespace AgentPlatform.Observability.OpenTelemetry.Tests;

/// <summary>A logger provider that keeps every message (at Trace) with its scopes, so a test can search all log output.</summary>
public sealed class CapturingLoggerProvider : ILoggerProvider
{
    private readonly List<string> _lines = new();

    /// <summary>Every formatted message plus its exception text.</summary>
    public IReadOnlyList<string> Lines
    {
        get
        {
            lock (_lines)
            {
                return _lines.ToList();
            }
        }
    }

    /// <inheritdoc/>
    public ILogger CreateLogger(string categoryName) => new Capture(this, categoryName);

    /// <inheritdoc/>
    public void Dispose()
    {
    }

    private sealed class Capture : ILogger, ISupportExternalScope
    {
        private readonly CapturingLoggerProvider _owner;
        private readonly string _category;

        /// <summary>Creates a logger for one category that writes into its owning provider.</summary>
        public Capture(CapturingLoggerProvider owner, string category)
        {
            _owner = owner;
            _category = category;
        }

        /// <inheritdoc/>
        public void SetScopeProvider(IExternalScopeProvider scopeProvider)
        {
        }

        /// <inheritdoc/>
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        /// <inheritdoc/>
        public bool IsEnabled(LogLevel logLevel) => true;

        /// <inheritdoc/>
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            var line = $"{logLevel}|{_category}|{formatter(state, exception)}|{exception}";
            if (state is IEnumerable<KeyValuePair<string, object?>> pairs)
            {
                line += "|" + string.Join(',', pairs.Select(p => $"{p.Key}={p.Value}"));
            }

            lock (_owner._lines)
            {
                _owner._lines.Add(line);
            }
        }
    }
}

/// <summary>Collects the text of every event written by OpenTelemetry's own diagnostic event sources.</summary>
public sealed class OtelSelfDiagnostics : EventListener
{
    private readonly List<string> _lines = new();

    /// <summary>All event text collected so far.</summary>
    public IReadOnlyList<string> Lines
    {
        get
        {
            lock (_lines)
            {
                return _lines.ToList();
            }
        }
    }

    /// <inheritdoc/>
    protected override void OnEventSourceCreated(EventSource eventSource)
    {
        if (eventSource.Name.StartsWith("OpenTelemetry", StringComparison.Ordinal))
        {
            EnableEvents(eventSource, EventLevel.LogAlways);
        }
    }

    /// <inheritdoc/>
    protected override void OnEventWritten(EventWrittenEventArgs eventData)
    {
        lock (_lines)
        {
            _lines.Add(eventData.Message + "|" + string.Join(",", eventData.Payload?.Select(p => p?.ToString()) ?? Array.Empty<string?>()));
        }
    }
}

/// <summary>Telemetry secrecy and cardinality tests.</summary>
public sealed class TelemetrySecretsTests
{
    private const string HeaderSentinel = "SENTINEL-OTLP-123";

    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid Project = Guid.NewGuid();
    private static readonly Guid User = Guid.NewGuid();
    private static readonly Guid Run = Guid.NewGuid();
    private static readonly Guid Node = Guid.NewGuid();

    /// <summary>Builds options with the exporter, endpoint, insecure-endpoint allowance and headers given.</summary>
    private static ObservabilityOptions Options(string? exporter, string? endpoint, bool allowInsecure = false, string? headers = null) => new()
    {
        Exporter = exporter,
        Otlp = { Endpoint = endpoint, AllowInsecureEndpoint = allowInsecure, Headers = headers },
    };

    /// <summary>T5: loopback http and any https endpoint register an exporter; remote http does not unless explicitly allowed.</summary>
    [Theory]
    [InlineData("http://127.0.0.1:4317", false, true)]
    [InlineData("http://localhost:4317", false, true)]
    [InlineData("http://collector.example.invalid:4317", false, false)]
    [InlineData("http://collector.example.invalid:4317", true, true)]
    [InlineData("https://collector.example.invalid:4317", false, true)]
    public void ShouldExportOtlp_AppliesTheInsecureEndpointRule(string endpoint, bool allowInsecure, bool expected)
    {
        Assert.Equal(expected, PlatformTelemetryServiceCollectionExtensions.ShouldExportOtlp(Options("Otlp", endpoint, allowInsecure), out var parsed));
        Assert.Equal(expected, parsed is not null);
    }

    /// <summary>T5: headers are never attached to a non-loopback plain-http endpoint, even with the opt-in; they are attached to https and loopback.</summary>
    [Theory]
    [InlineData("http://collector.example.invalid:4317", true, false)]
    [InlineData("http://127.0.0.1:4317", false, true)]
    [InlineData("https://collector.example.invalid:4317", false, true)]
    public void Headers_AreAttachedOnlyToHttpsOrLoopback(string endpoint, bool allowInsecure, bool expectHeaders)
    {
        var options = Options("Otlp", endpoint, allowInsecure, "api_key=" + HeaderSentinel);
        var exporter = new OtlpExporterOptions();
        PlatformTelemetryServiceCollectionExtensions.ConfigureExporter(exporter, options.Otlp, new Uri(endpoint), "/v1/traces");
        if (expectHeaders)
        {
            Assert.Contains(HeaderSentinel, exporter.Headers);
        }
        else
        {
            Assert.True(string.IsNullOrEmpty(exporter.Headers));
        }
    }

    /// <summary>T5: a remote plain-http endpoint without the opt-in registers no exporter, the host still builds, and the startup log says so without values.</summary>
    [Fact]
    public async Task RemoteHttpEndpoint_RegistersNoExporter_LogsAValueFreeError_AndTheHostStarts()
    {
        var logs = new CapturingLoggerProvider();
        using var harness = TelemetryHarness.Create(
            new Dictionary<string, string?>
            {
                ["Observability:Exporter"] = "Otlp",
                ["Observability:Otlp:Endpoint"] = "http://collector.example.invalid:4317",
                ["Observability:Otlp:Headers"] = "api_key=" + HeaderSentinel,
            },
            services => services.AddLogging(b => b.SetMinimumLevel(LogLevel.Trace).AddProvider(logs)));

        await StartHostedServicesAsync(harness.Provider);

        var text = string.Join('\n', logs.Lines);
        Assert.Contains("Error|", text);
        Assert.Contains("Observability:Otlp:AllowInsecureEndpoint", text);
        Assert.DoesNotContain(HeaderSentinel, text);
        Assert.DoesNotContain("collector.example.invalid", text);
    }

    /// <summary>T6: an OTLP header value appears in no log line, span, metric, SDK diagnostic event or serialized options object.</summary>
    [Theory]
    [InlineData("http://127.0.0.1:8699", false)]
    [InlineData("http://collector.example.invalid:4317", true)]
    [InlineData("https://127.0.0.1:8699", false)]
    public async Task OtlpHeaderValue_NeverAppearsAnywhere(string endpoint, bool allowInsecure)
    {
        using var diagnostics = new OtelSelfDiagnostics();
        var logs = new CapturingLoggerProvider();
        var recorder = new RecordingExporter();
        using var harness = TelemetryHarness.Create(
            new Dictionary<string, string?>
            {
                ["Observability:Exporter"] = "Otlp",
                ["Observability:Otlp:Endpoint"] = endpoint,
                ["Observability:Otlp:Protocol"] = "http/protobuf",
                ["Observability:Otlp:Headers"] = "api_key=" + HeaderSentinel,
                ["Observability:Otlp:AllowInsecureEndpoint"] = allowInsecure.ToString(),
                ["Observability:CaptureContent"] = "true",
            },
            services =>
            {
                services.AddLogging(b => b.SetMinimumLevel(LogLevel.Trace).AddProvider(logs));
                services.AddKeyedSingleton<ITelemetryExporter>("llm", recorder);
            });

        await StartHostedServicesAsync(harness.Provider);
        Publish(harness, "claude-test", isError: true, errorMessage: "provider said no");
        PlatformTelemetry.RecordRun("failed", TimeSpan.FromSeconds(1));
        await Task.Delay(300);

        var everything = Everything(harness, recorder).Concat(logs.Lines).Concat(diagnostics.Lines).ToList();
        var options = harness.Provider.GetRequiredService<Microsoft.Extensions.Options.IOptions<ObservabilityOptions>>().Value;
        everything.Add(options.ToString());
        everything.Add(options.Otlp.ToString());
        everything.Add(JsonSerializer.Serialize(options));
        everything.Add(JsonSerializer.Serialize(options.Otlp));

        Assert.NotEmpty(logs.Lines);
        Assert.DoesNotContain(HeaderSentinel, string.Join('\n', everything));
        Assert.Contains(HeaderSentinel, options.Otlp.Headers); // the value really was configured; only its exposure is under test
    }

    /// <summary>T7: 3,000 invented model names create a bounded number of series, and every model label is a catalog-shaped id or "unknown".</summary>
    [Fact]
    public void ModelLabel_IsBounded_WhenCallersInventModelNames()
    {
        using var harness = TelemetryHarness.Create(new Dictionary<string, string?> { ["Observability:GeneralTraceExporter"] = "Null", ["Observability:LlmSpanExporter"] = "Null" });
        Publish(harness, "claude-test");
        for (var i = 0; i < 3000; i++)
        {
            var model = (i % 5) switch
            {
                0 => $"bogus-model-{i}",
                1 => $"user typed this alias {i} with spaces",
                2 => $"sk-ant-api03-SENTINELMODELKEY{i:D8}",
                3 => $"{new string('m', 100)}{i}",
                _ => $"bogus.model:{i}/x",
            };
            Publish(harness, model);
        }

        var samples = harness.Samples.Where(s => s.Instrument.StartsWith("agentplatform.", StringComparison.Ordinal) || s.Instrument.StartsWith("gen_ai", StringComparison.Ordinal) || s.Tags.ContainsKey(TelemetryAttributeNames.MetricModel)).ToList();
        var models = samples.Where(s => s.Tags.ContainsKey(TelemetryAttributeNames.MetricModel)).Select(s => (string)s.Tags[TelemetryAttributeNames.MetricModel]!).Distinct().ToList();
        Assert.True(models.Count <= TelemetryLabelGuard.MaxModels + 1, $"{models.Count} distinct model labels");
        Assert.All(models, m => Assert.Matches(@"^(unknown|[A-Za-z0-9][A-Za-z0-9._:/\-]{0,63})$", m));
        Assert.DoesNotContain(models, m => m.Contains("sk-ant", StringComparison.Ordinal) || m.Contains(' '));
        Assert.Contains("claude-test", models);
        Assert.Contains("unknown", models);

        var series = samples.Select(s => s.Instrument + "|" + string.Join(',', s.Tags.OrderBy(t => t.Key).Select(t => $"{t.Key}={t.Value}"))).Distinct().Count();
        Assert.True(series < 1000, $"{series} distinct series for 3,001 calls");

        // The span name and attributes never carry the invented text either.
        foreach (var span in harness.ExportedSpans().Where(s => s.OperationName.StartsWith("chat ", StringComparison.Ordinal)))
        {
            Assert.DoesNotContain(' ', span.OperationName["chat ".Length..]);
            Assert.DoesNotContain("SENTINELMODELKEY", string.Join(',', span.TagObjects.Select(t => t.Value)));
        }
    }

    /// <summary>T7: outcome labels come from a closed set; exception text can never become a label, and no id-like label key exists.</summary>
    [Fact]
    public void OutcomeLabel_IsAClosedSet_AndNeverExceptionText()
    {
        using var harness = TelemetryHarness.Create();
        PlatformTelemetry.RecordRun("failed", TimeSpan.FromSeconds(1));
        PlatformTelemetry.RecordRun("System.InvalidOperationException: password=hunter2hunter2 at Foo.Bar()", TimeSpan.FromSeconds(1));
        PlatformTelemetry.RecordApprovalWait("Approved", TimeSpan.FromSeconds(1));
        PlatformTelemetry.RecordApprovalWait("whatever the caller typed", TimeSpan.FromSeconds(1));

        var outcomes = harness.Samples.Where(s => s.Tags.ContainsKey(TelemetryAttributeNames.PlatformOutcome)).Select(s => (string)s.Tags[TelemetryAttributeNames.PlatformOutcome]!).Distinct().OrderBy(x => x).ToList();
        Assert.Equal(new[] { "Approved", "failed", "other" }, outcomes);
        foreach (var sample in harness.Samples)
        {
            foreach (var forbidden in TelemetryAttributeNames.NeverMetricTags)
            {
                Assert.DoesNotContain(forbidden, sample.Tags.Keys);
            }

            Assert.DoesNotContain("trace.id", sample.Tags.Keys);
            Assert.DoesNotContain("key.id", sample.Tags.Keys);
        }
    }

    /// <summary>T8: the redaction filter catches provider key shapes, bearer tokens and secret URL query values.</summary>
    [Theory]
    [InlineData("sk-ant-api03-SENTINELANTHROPICKEY12345", "SENTINELANTHROPICKEY")]
    [InlineData("sk-proj-SENTINELPROJECTKEY1234567890", "SENTINELPROJECTKEY")]
    [InlineData("sk-SENTINELPLAINOPENAIKEY1234567890", "SENTINELPLAINOPENAIKEY")]
    [InlineData("Bearer SENTINELBEARERTOKEN123456", "SENTINELBEARERTOKEN")]
    [InlineData("https://h/p?token=SECRETVAL", "SECRETVAL")]
    [InlineData("https://h/p?token=SECRET", "token=SECRET ")]
    [InlineData("https://h/p?a=1&api_key=SHRT", "SHRT")]
    [InlineData("AIzaSENTINELGOOGLEKEY12345678901", "SENTINELGOOGLEKEY")]
    public void RedactionFilter_CatchesProviderKeyShapes(string secret, string marker)
    {
        var redacted = new DefaultRedactionFilter().Redact($"upstream said: invalid credential {secret} for request");
        Assert.DoesNotContain(marker, redacted);
        Assert.Contains("[REDACTED_SECRET]", redacted);
        Assert.Contains("upstream said", redacted);
    }

    /// <summary>
    /// T8: a failed provider call that echoes keys, a failed HttpClient call to a URL with a secret query, and a failed SQL command naming an
    /// object leave no sentinel in any tag, event, status or span name of any exported span, nor in the record exporter or metrics.
    /// </summary>
    [Fact]
    public async Task FailedProviderHttpAndSqlCalls_LeaveNoSecretOnAnySpan()
    {
        var recorder = new RecordingExporter();
        using var harness = TelemetryHarness.Create(
            new Dictionary<string, string?> { ["Observability:GeneralTraceExporter"] = "Null", ["Observability:LlmSpanExporter"] = "Null" },
            services => services.AddKeyedSingleton<ITelemetryExporter>("llm", recorder));

        using (PlatformTelemetry.Source.StartActivity("node"))
        {
            Publish(harness, "claude-test", isError: true,
                errorMessage: "401 invalid x-api-key sk-ant-api03-SENTINELANTKEY123456 also sk-proj-SENTINELPROJKEY123456 and sk-SENTINELPLAINKEY123456 and Authorization: Bearer SENTINELBEARERTOKEN123456");

            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            await Assert.ThrowsAnyAsync<HttpRequestException>(() => client.GetAsync("https://h.invalid/p?token=SECRETQUERYSENTINEL"));
            await Assert.ThrowsAnyAsync<HttpRequestException>(() => client.GetAsync("https://user:SECRETUSERINFOSENTINEL@h.invalid/SECRETPATHSENTINEL/x"));

            await using var connection = new SqlConnection(TestDatabase.ConnectionString("Connect Timeout=10;"));
            await connection.OpenAsync();
            await using var command = new SqlCommand("SELECT CONVERT(int, 'SQLSENTINELVALUE')", connection);
            await Assert.ThrowsAsync<SqlException>(() => command.ExecuteNonQueryAsync());
        }

        await Task.Delay(300);
        var spans = harness.ExportedSpans();
        Assert.Contains(spans, s => s.Kind == ActivityKind.Client && s.Source.Name.StartsWith("System.Net.Http", StringComparison.Ordinal) && s.Status == ActivityStatusCode.Error);
        Assert.Contains(spans, s => s.Source.Name.Contains("Sql", StringComparison.OrdinalIgnoreCase) || s.Source.Name.Contains("Data", StringComparison.OrdinalIgnoreCase) || s.TagObjects.Any(t => t.Key.StartsWith("db.", StringComparison.Ordinal)));

        var text = string.Join('\n', Everything(harness, recorder));
        foreach (var sentinel in new[]
        {
            "SENTINELANTKEY", "SENTINELPROJKEY", "SENTINELPLAINKEY", "SENTINELBEARERTOKEN", "SECRETQUERYSENTINEL", "SECRETUSERINFOSENTINEL",
            "SECRETPATHSENTINEL", "SQLSENTINELVALUE",
        })
        {
            Assert.DoesNotContain(sentinel, text);
        }

        Assert.All(spans, s => Assert.DoesNotContain(s.Events, e => e.Name == "exception"));
    }

    /// <summary>T9: with content capture ON, prompt and response text is redacted, including provider key shapes; with it OFF nothing is attached.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ContentCapture_OffIsAbsent_OnIsRedacted(bool captureContent)
    {
        using var harness = TelemetryHarness.Create(new Dictionary<string, string?>
        {
            ["Observability:CaptureContent"] = captureContent.ToString(),
            ["Observability:GeneralTraceExporter"] = "Null",
            ["Observability:LlmSpanExporter"] = "Null",
        });
        var publisher = new ObservabilityLlmCallTelemetryPublisherAdapter(harness.Provider.GetRequiredService<ILlmSpanEmitter>());
        publisher.Publish(
            new LlmRequest(Run, Tenant, Node, "default", new[] { new LlmMessage("user", "PROMPT-OK please use sk-ant-api03-SENTINELPROMPTKEY123456 now") }, ProjectId: Project, UserId: User),
            new LlmResponse("anthropic", "claude-test", "REPLY-OK and sk-proj-SENTINELREPLYKEY1234567", 1, 1, TimeSpan.FromMilliseconds(5), 0.001m, BudgetStatus.Ok));

        var span = Assert.Single(harness.ExportedSpans(), s => s.OperationName.StartsWith("chat ", StringComparison.Ordinal));
        var input = span.GetTagItem(TelemetryAttributeNames.OpenInferenceInputValue) as string;
        var output = span.GetTagItem(TelemetryAttributeNames.OpenInferenceOutputValue) as string;
        if (!captureContent)
        {
            Assert.Null(input);
            Assert.Null(output);
            return;
        }

        Assert.Contains("PROMPT-OK", input);
        Assert.Contains("REPLY-OK", output);
        Assert.DoesNotContain("SENTINELPROMPTKEY", input);
        Assert.DoesNotContain("SENTINELREPLYKEY", output);
    }

    /// <summary>T9: when content capture is on, startup logs exactly one value-free warning; when off, none.</summary>
    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 0)]
    public async Task ContentCapture_LogsOneValueFreeWarningAtStartup(bool captureContent, int expectedWarnings)
    {
        var logs = new CapturingLoggerProvider();
        using var harness = TelemetryHarness.Create(
            new Dictionary<string, string?>
            {
                ["Observability:CaptureContent"] = captureContent.ToString(),
                ["Observability:Exporter"] = "File",
                ["Observability:Otlp:Headers"] = "api_key=" + HeaderSentinel,
            },
            services => services.AddLogging(b => b.SetMinimumLevel(LogLevel.Trace).AddProvider(logs)));

        await StartHostedServicesAsync(harness.Provider);

        var warnings = logs.Lines.Where(l => l.StartsWith("Warning|", StringComparison.Ordinal) && l.Contains("CaptureContent", StringComparison.Ordinal)).ToList();
        Assert.Equal(expectedWarnings, warnings.Count);
        Assert.DoesNotContain(HeaderSentinel, string.Join('\n', logs.Lines));
        if (captureContent)
        {
            Assert.Contains("File", warnings[0]);
        }
    }

    /// <summary>Starts every hosted service (as the host would) so the exporters are running.</summary>
    private static async Task StartHostedServicesAsync(IServiceProvider provider)
    {
        foreach (var service in provider.GetServices<IHostedService>())
        {
            await service.StartAsync(CancellationToken.None);
        }
    }

    /// <summary>Publishes one LLM call for the given model (an error with the given message when asked) through the Gateway adapter.</summary>
    private static void Publish(TelemetryHarness harness, string model, bool isError = false, string? errorMessage = null)
    {
        var publisher = new ObservabilityLlmCallTelemetryPublisherAdapter(harness.Provider.GetRequiredService<ILlmSpanEmitter>());
        var request = new LlmRequest(Run, Tenant, Node, "default", new[] { new LlmMessage("user", "hello") }, ProjectId: Project, UserId: User);
        var response = new LlmResponse("anthropic", model, "ok", 10, 5, TimeSpan.FromMilliseconds(20), 0.001m, BudgetStatus.Ok, IsError: isError, ErrorMessage: errorMessage);
        publisher.Publish(request, response);
    }

    /// <summary>
    /// Flattens everything observable (span names, status, tags, baggage, events, links, exporter records, metric tags) into strings to scan for a secret.
    /// </summary>
    /// <remarks>
    /// Steps:
    /// 1. Add each exported span's names, status, tags, baggage, events and links.
    /// 2. Add every record the recording exporter received.
    /// 3. Add every metric sample tag.
    /// </remarks>
    private static List<string> Everything(TelemetryHarness harness, RecordingExporter recorder)
    {
        var everything = new List<string>();
        foreach (var span in harness.ExportedSpans())
        {
            everything.Add(span.DisplayName);
            everything.Add(span.OperationName);
            everything.Add(span.StatusDescription ?? string.Empty);
            everything.AddRange(span.TagObjects.Select(t => $"{t.Key}={t.Value}"));
            everything.AddRange(span.Baggage.Select(b => $"{b.Key}={b.Value}"));
            foreach (var spanEvent in span.Events)
            {
                everything.Add(spanEvent.Name);
                everything.AddRange(spanEvent.Tags.Select(t => $"{t.Key}={t.Value}"));
            }

            everything.AddRange(span.Links.SelectMany(l => (l.Tags ?? Array.Empty<KeyValuePair<string, object?>>()).Select(t => $"{t.Key}={t.Value}")));
        }

        foreach (var record in recorder.Records)
        {
            everything.AddRange(record.Attributes.Select(a => $"{a.Key}={a.Value}"));
        }

        foreach (var sample in harness.Samples)
        {
            everything.AddRange(sample.Tags.Select(t => $"{t.Key}={t.Value}"));
        }

        return everything;
    }
}
