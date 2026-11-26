// File: MarkerSweepTests.cs
// build-browser-engine review 1, B5a (BE-C24): ONE sweep over the REAL runtime, the REAL Chromium and the Runner's REAL audit. The Broker double (FakeLeaser) hands out a random marker as
// the password and another as the username; the Runner path is driven through PinnedToolBinding and DefinitionToolRuntime, so the strings that DTF history would record (the request
// the model sent, the tool definition, the result) are produced by the real code. The marker is typed into the allowed login page (positive control: the page's own input beacon counted
// the typing), a read-back is refused, screenshots (per step, failure, explicit) and the trace are stored, the run ends. Then every sink is searched for the marker as raw text, as
// base64 and as a URL-encoded text:
//   * every tag value, event (name and tags, so exception messages too) and status of every Activity any source produced;
//   * the real audit.AuditEvents rows RunnerBrowserAudit wrote (every column);
//   * NLog output (a MemoryTarget behind the NLog provider) and the captured Microsoft logger lines of the runtime and of the engine;
//   * every stored artifact (screenshots, trace and every entry inside the trace zip) as bytes, in UTF-8 and UTF-16 forms;
//   * the serialized request, tool definition and result of every step (the activity input and output strings), and the delivery audit records.
// The sweep itself is checked first against a planted marker so a search that cannot find anything can never pass.

using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AgentPlatform.AgentCatalog.Application.Models;
using AgentPlatform.AgentCatalog.Domain.Enums;
using AgentPlatform.AgentHarness.Application.Models;
using AgentPlatform.AgentRunner.Infrastructure.AgentInvoke;
using AgentPlatform.AgentRunner.Infrastructure.DependencyInjection;
using AgentPlatform.AgentRunner.Infrastructure.ExternalServices;
using AgentPlatform.Audit.Infrastructure;
using AgentPlatform.BrowserEngine.Application.Execution;
using AgentPlatform.BrowserEngine.Application.Sessions;
using AgentPlatform.BrowserEngine.Tests.TestSupport;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace AgentPlatform.BrowserEngine.Tests.Live;

/// <summary>The marker sweep.</summary>
[Collection("browser-live")]
public sealed class MarkerSweepTests
{
    private const string Scope = "portal-login";
    private readonly BrowserLiveFixture _fixture;

    /// <summary>Creates the class over the shared browser fixture.</summary>
    /// <param name="fixture">The fixture (site, canaries, engine).</param>
    public MarkerSweepTests(BrowserLiveFixture fixture) => _fixture = fixture;

    /// <summary>Builds the Runner audit composition (the real RunnerBrowserAudit over the test database).</summary>
    /// <returns>The provider holding IBrowserSessionAudit.</returns>
    private static ServiceProvider BuildRunnerAudit()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:AgentRunner"] = TestDatabase.ConnectionString() }).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddOptions<ServiceAuthOptions>().Configure(o => o.ClientId = "agent-runner");
        services.AddSingleton<IConfiguration>(configuration);
        services.AddPlatformAuditing(configuration, "AgentRunner", "agent-runner-worker");
        services.AddRunnerAuditing();
        return services.BuildServiceProvider();
    }

    /// <summary>Reads every column of the browser audit rows of a run as one text.</summary>
    /// <param name="runId">The run.</param>
    /// <returns>The rows' text, one line per row.</returns>
    private static async Task<List<string>> AuditRowsAsync(Guid runId)
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString());
        await connection.OpenAsync();
        await using var command = new SqlCommand("SELECT * FROM audit.AuditEvents WHERE RunId = @r AND EventType LIKE 'browser.%' ORDER BY Sequence", connection);
        command.Parameters.AddWithValue("@r", runId);
        await using var reader = await command.ExecuteReaderAsync();
        var rows = new List<string>();
        while (await reader.ReadAsync())
        {
            var values = new List<string>();
            for (var i = 0; i < reader.FieldCount; i++)
            {
                values.Add(reader.GetName(i) + "=" + (reader.IsDBNull(i) ? string.Empty : reader.GetValue(i) is byte[] bytes ? Convert.ToHexString(bytes) : Convert.ToString(reader.GetValue(i), System.Globalization.CultureInfo.InvariantCulture)));
            }

            rows.Add(string.Join("|", values));
        }

        return rows;
    }

    /// <summary>The forms a secret can take in a sink: raw, base64 of its UTF-8 and URL-encoded.</summary>
    /// <param name="secret">The marker.</param>
    /// <returns>The needles.</returns>
    private static string[] Needles(string secret) => new[] { secret, Convert.ToBase64String(Encoding.UTF8.GetBytes(secret)), Uri.EscapeDataString(secret) };

    /// <summary>Searches a byte sequence for a needle in UTF-8 and UTF-16 (little endian) forms.</summary>
    /// <param name="content">The bytes.</param>
    /// <param name="needle">The text.</param>
    /// <returns>True when found.</returns>
    private static bool BytesContain(byte[] content, string needle) =>
        content.AsSpan().IndexOf(Encoding.UTF8.GetBytes(needle)) >= 0 || content.AsSpan().IndexOf(Encoding.Unicode.GetBytes(needle)) >= 0;

    /// <summary>Finds every sink that holds any form of any secret.</summary>
    /// <param name="texts">Named text sinks.</param>
    /// <param name="artifacts">Named binary sinks (a zip is searched entry by entry too).</param>
    /// <param name="secrets">The markers.</param>
    /// <returns>The names of the sinks that hold a marker (empty when clean).</returns>
    private static List<string> Sweep(IReadOnlyDictionary<string, string> texts, IReadOnlyDictionary<string, byte[]> artifacts, params string[] secrets)
    {
        var hits = new List<string>();
        var needles = secrets.SelectMany(Needles).ToArray();
        foreach (var (name, text) in texts)
        {
            if (needles.Any(n => text.Contains(n, StringComparison.Ordinal)))
            {
                hits.Add(name);
            }
        }

        foreach (var (name, content) in artifacts)
        {
            if (needles.Any(n => BytesContain(content, n)))
            {
                hits.Add(name);
            }

            if (content.Length > 4 && content[0] == 0x50 && content[1] == 0x4B)
            {
                using var zip = new ZipArchive(new MemoryStream(content));
                foreach (var entry in zip.Entries)
                {
                    using var stream = entry.Open();
                    using var memory = new MemoryStream();
                    stream.CopyTo(memory);
                    var bytes = memory.ToArray();
                    if (needles.Any(n => BytesContain(bytes, n)))
                    {
                        hits.Add(name + "!" + entry.FullName);
                    }
                }
            }
        }

        return hits;
    }

    /// <summary>One tool of the sweep: a pinned browser tool for an operation.</summary>
    private static ToolVersionDefinition Tool(FakeCatalog catalog, string operation, string? fixedParameters = null) => new(
        Guid.NewGuid(), Guid.NewGuid(), null, operation + "_tool", "d", 1, DefinitionStatus.Published,
        "BrowserAutomation", "{}", "{\"type\":\"object\"}", ToolSideEffect.Write,
        "Browser", Scope, Guid.NewGuid(), Guid.NewGuid(), DateTime.UtcNow, DateTime.UtcNow, "rv",
        ConnectorOperationKey: operation, OperationStatus: "Available", ConnectorHasAvailableOperation: true,
        ConnectorDefinitionVersionId: catalog.DefinitionVersionId, ConnectionId: catalog.ConnectionId, DefinitionOperationKey: operation, FixedParametersJson: fixedParameters);

    /// <summary>BE-C24: the marker typed through the real path appears in no sink.</summary>
    [LiveFact]
    public async Task TypedSecretIsInNoSink()
    {
        // the sweep proves itself first: a planted marker is found in every kind of sink
        const string planted = "PLANTED-MARKER-0123456789";
        var plantedHits = Sweep(
            new Dictionary<string, string> { ["text"] = "x " + Convert.ToBase64String(Encoding.UTF8.GetBytes(planted)) + " y", ["encoded"] = Uri.EscapeDataString("a b " + planted) },
            new Dictionary<string, byte[]> { ["bytes"] = Encoding.Unicode.GetBytes("zz" + planted) },
            planted);
        Assert.Equal(new[] { "text", "encoded", "bytes" }.OrderBy(x => x), plantedHits.OrderBy(x => x));

        var tags = new List<string>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = _ => true,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity =>
            {
                lock (tags)
                {
                    tags.Add(activity.DisplayName + "|" + activity.StatusDescription);
                    tags.AddRange(activity.TagObjects.Select(t => t.Key + "=" + t.Value));
                    foreach (var activityEvent in activity.Events)
                    {
                        tags.Add(activityEvent.Name);
                        tags.AddRange(activityEvent.Tags.Select(t => t.Key + "=" + t.Value));
                    }
                }
            },
        };
        ActivitySource.AddActivityListener(listener);

        var memory = new NLog.Targets.MemoryTarget("sweep") { Layout = "${longdate}|${level}|${logger}|${message}|${exception:format=ToString}|${all-event-properties}" };
        var nlogConfiguration = new NLog.Config.LoggingConfiguration();
        nlogConfiguration.AddRule(NLog.LogLevel.Trace, NLog.LogLevel.Fatal, memory);
        using var nlogFactory = new NLog.LogFactory { Configuration = nlogConfiguration };
        using var nlogProvider = new NLog.Extensions.Logging.NLogLoggerProvider(new NLog.Extensions.Logging.NLogProviderOptions { CaptureMessageProperties = true }, nlogFactory);

        await using var runnerAudit = BuildRunnerAudit();
        var audit = runnerAudit.GetRequiredService<IBrowserSessionAudit>();
        var h = new RuntimeHarness(engine: _fixture.Engine, audit: audit, extraLogProvider: nlogProvider);
        h.Catalog.TargetType = "Browser";
        h.Catalog.Scope = Scope;
        h.Catalog.Parameters = "{\"outboundHosts\":[\"allowed.test\",\"other.test\"],\"screenshotOnFailure\":true,\"screenshotPerStep\":true,\"trace\":true}";
        h.Assets.Add(h.Catalog.TenantId, Guid.Empty, "Portal login", "Browser", Scope); // the Credential asset the secure step names (deliverable 4)

        var runtime = new DefinitionToolRuntime(null!, null!, null!, null!, null!, null!, null!, null!, new AllowAllLinkGate(), NullLogger<DefinitionToolRuntime>.Instance, browser: h.Runtime);
        var definitions = new[]
        {
            Tool(h.Catalog, "open_browser"),
            Tool(h.Catalog, "type_into", "{\"secureTextRef\":{\"credentialAsset\":\"Portal login\",\"field\":\"password\"}}"),
            Tool(h.Catalog, "get_attribute"),
            Tool(h.Catalog, "take_screenshot"),
            Tool(h.Catalog, "click"),
        };
        var binding = new PinnedToolBinding(
            definitions.Select(d => new PinnedTool(d)).ToArray(),
            "node-sweep", new UnusedConnectorRegistry(), new UnusedSessionProvider(), NullLogger.Instance, new DefinitionRunContext(h.Catalog.TenantId, runtime, null));

        var serialized = new List<string>();
        async Task<ToolInvocationResult> InvokeAsync(string operation, string arguments)
        {
            var request = new ToolInvocationRequest(h.DefaultRun, "call-" + serialized.Count, operation + "_tool", arguments);
            var result = await binding.InvokeAsync(request, CancellationToken.None);
            serialized.Add(JsonSerializer.Serialize(request) + "\n" + JsonSerializer.Serialize(result));
            return result;
        }

        var beforeInput = _fixture.Site!.Hits("input-allowed.test");
        try
        {
            var opened = await InvokeAsync("open_browser", "{\"url\":\"http://allowed.test:7801/login\"}");
            Assert.True(opened.Succeeded, opened.ResultJson);
            var session = JsonNode.Parse(opened.ResultJson)!["sessionId"]!.GetValue<string>();
            var typed = await InvokeAsync("type_into", "{\"sessionId\":\"" + session + "\",\"target\":{\"strictSelector\":\"#pw\"}}");
            Assert.True(typed.Succeeded, typed.ResultJson);
            var read = await InvokeAsync("get_attribute", "{\"sessionId\":\"" + session + "\",\"target\":{\"strictSelector\":\"#pw\"},\"attribute\":\"value\"}");
            Assert.False(read.Succeeded);
            Assert.Contains(AgentPlatform.BrowserEngine.Domain.BrowserErrorCodes.ReadBackRefused, read.ResultJson, StringComparison.Ordinal);
            Assert.True((await InvokeAsync("take_screenshot", "{\"sessionId\":\"" + session + "\"}")).Succeeded);
            Assert.False((await InvokeAsync("click", "{\"sessionId\":\"" + session + "\",\"target\":{\"strictSelector\":\"#nothing-here\"},\"timeoutMs\":1000}")).Succeeded); // a failure screenshot is taken
        }
        finally
        {
            await h.Sessions.CloseRunAsync(h.DefaultRun, "runEnd");
        }

        // positive control: the secret really went through the whole path
        for (var i = 0; i < 30 && _fixture.Site.Hits("input-allowed.test") <= beforeInput; i++)
        {
            await Task.Delay(100);
        }

        Assert.True(_fixture.Site.Hits("input-allowed.test") > beforeInput, "control: the allowed page received the typed value (its input beacon fired)");
        Assert.Equal(1, h.Leaser.Leased);
        Assert.Equal(1, h.Leaser.Revoked);
        Assert.Contains(h.Evidence.Artifacts, a => a.Kind == BrowserArtifactKind.TraceZip);
        Assert.True(h.Evidence.Artifacts.Count(a => a.Kind == BrowserArtifactKind.Png) >= 3, "per-step, explicit and failure screenshots were stored");

        await runnerAudit.GetRequiredService<AgentPlatform.Audit.Application.IAuditCoalescingWriter>().FlushAsync();
        var rows = await AuditRowsAsync(h.DefaultRun);
        Assert.Contains(rows, r => r.Contains("browser.secure-text.used", StringComparison.Ordinal)); // control: the real audit rows exist
        Assert.Contains(rows, r => r.Contains("browser.session.closed", StringComparison.Ordinal));

        string[] tagCopy;
        lock (tags)
        {
            tagCopy = tags.ToArray();
        }

        var texts = new Dictionary<string, string>
        {
            ["activity tags, events and status"] = string.Join('\n', tagCopy),
            ["audit rows"] = string.Join('\n', rows),
            ["NLog output"] = string.Join('\n', memory.Logs),
            ["runtime log lines"] = h.Logs.Text,
            ["engine log lines"] = _fixture.Logs.Text,
            ["serialized steps (request, result)"] = string.Join('\n', serialized),
            ["tool names"] = string.Join('\n', binding.AllowedToolNames),
            ["tool definition JSON (every field, FixedParametersJson and the schema text included)"] = string.Join('\n', definitions.Select(d => JsonSerializer.Serialize(d) + "|" + d.FixedParametersJson + "|" + d.InputSchemaJson + "|" + d.OperationConfigJson)),
            ["delivery audit"] = string.Join('\n', h.DeliveryAudit.Records.Select(r => r.Delivery.ToString() + "|" + r.Required)),
            ["recording audit"] = h.Audit.Text,
        };
        var artifacts = h.Evidence.Artifacts.Select((a, i) => (Name: a.Kind + "#" + i, a.Content)).ToDictionary(a => a.Name, a => a.Content);

        Assert.NotEmpty(tagCopy);
        Assert.NotEmpty(memory.Logs);
        var hits = Sweep(texts, artifacts, h.Leaser.Marker, h.Leaser.UserMarker);
        Assert.True(hits.Count == 0, "the secret was found in: " + string.Join(", ", hits));
    }
}
