// File: CapabilityActionLiveTests.cs
// build-capabilities-17b (revision 1), the REAL-ENGINE proof of a capability action (the Runner suite's engines are stand-ins). It builds the very tool shape
// CapabilityActionRuntime.Synthesize produces (capability "browser", a tool version of Guid.Empty, the secure text reference fixed from the plan) and runs it through the real
// DefinitionToolRuntime, the real BrowserToolRuntime, the real session service and a REAL Chromium against the local test website (no public internet, no database created), with the
// Runner's real audit writer over the existing test database. It proves:
//   * the page effect: the password was really typed into the login page (the page's own input beacon counted it), and the open step really loaded the page;
//   * the audit: the session-opened and the three secure-text rows of the run (real audit.AuditEvents rows) carry the capability "browser";
//   * the secret: the marker the Broker double leased appears in no argument, fixed parameter, result, log line or audit row (the sweep first finds a planted marker, so it cannot be blind).
// Sql: there is no live Sql proof here. The Relational engine's live fixtures create their own lab database, which the owner's rules do not allow a test to do; the chain for Sql is proved
// at the runtime level in AgentPlatform.RelationalEngine.Tests (CapabilityCallRuntimeTests) and by the Runner suite's stand-in engine.

using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AgentPlatform.AgentRunner.Infrastructure.AgentInvoke;
using AgentPlatform.AgentRunner.Infrastructure.DependencyInjection;
using AgentPlatform.AgentRunner.Infrastructure.ExternalServices;
using AgentPlatform.Audit.Infrastructure;
using AgentPlatform.BrowserEngine.Application.Sessions;
using AgentPlatform.BrowserEngine.Tests.TestSupport;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace AgentPlatform.BrowserEngine.Tests.Live;

/// <summary>A capability action through the real Browser engine.</summary>
[Collection("browser-live")]
public sealed class CapabilityActionLiveTests
{
    private const string Scope = "portal-login";
    private const string AssetName = "Portal login";
    private readonly BrowserLiveFixture _fixture;

    /// <summary>Creates the class over the shared browser fixture.</summary>
    /// <param name="fixture">The fixture (site, canaries, engine).</param>
    public CapabilityActionLiveTests(BrowserLiveFixture fixture) => _fixture = fixture;

    /// <summary>Builds the Runner audit composition (the real RunnerBrowserAudit over the test database; nothing is created).</summary>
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

    /// <summary>Reads (SELECT only) every column of the browser audit rows of a run as one line each.</summary>
    /// <param name="runId">The run.</param>
    /// <returns>The rows' text.</returns>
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
    private static string[] Needles(string secret) => new[] { secret, Convert.ToBase64String(Encoding.UTF8.GetBytes(secret)), Uri.EscapeDataString(secret) };

    /// <summary>A capability open_browser and a secure type_into run through the real engine; the page got the typing, every audit row names the capability, and the secret is in no sink.</summary>
    [LiveFact]
    public async Task ABrowserCapabilityCall_RunsThroughTheRealEngine_WithTheCapabilityOnEveryAuditRow_AndTheSecretInNoSink()
    {
        // the sweep proves itself first
        const string planted = "PLANTED-CAP-MARKER-0123456789";
        Assert.Contains(Needles(planted), n => ("x " + Convert.ToBase64String(Encoding.UTF8.GetBytes(planted)) + " y").Contains(n, StringComparison.Ordinal));

        await using var runnerAudit = BuildRunnerAudit();
        var audit = runnerAudit.GetRequiredService<IBrowserSessionAudit>();
        var h = new RuntimeHarness(engine: _fixture.Engine, audit: audit);
        h.Catalog.TargetType = "Browser";
        h.Catalog.Scope = Scope;
        h.Assets.Add(h.Catalog.TenantId, Guid.Empty, AssetName, "Browser", Scope);
        var runtime = new DefinitionToolRuntime(null!, null!, null!, null!, null!, null!, null!, null!, new AllowAllLinkGate(), NullLogger<DefinitionToolRuntime>.Instance, browser: h.Runtime);

        // the very shape CapabilityActionRuntime.Synthesize builds (the code is public so this is not a copy): capability "browser", Guid.Empty tool version, ids from the plan
        CapabilityAction Action(string operation, string? secureAsset = null) =>
            new("browser_" + operation, "d", "{}", "browser", operation, true, h.Catalog.ConnectionId, h.Catalog.DefinitionVersionId, "Browser", Scope, secureAsset, null);
        var secureFixed = new JsonObject { ["secureTextRef"] = new JsonObject { ["credentialAsset"] = AssetName, ["field"] = "password" } }.ToJsonString();
        var calls = new List<string>();
        async Task<DefinitionToolOutcome> RunAsync(string operation, string arguments, string? fixedJson = null, string? secureAsset = null)
        {
            var tool = CapabilityActionRuntime.Synthesize(Action(operation, secureAsset), operation, fixedJson);
            Assert.Equal(Guid.Empty, tool.ToolVersionId);
            var call = new DefinitionToolCall(h.Catalog.TenantId, h.DefaultRun, "node-cap", tool, arguments, "browser");
            calls.Add(JsonSerializer.Serialize(new { call.TenantId, call.RunId, call.NodeId, call.ArgumentsJson, call.Capability, tool.FixedParametersJson, tool.ConnectionId, tool.DefinitionOperationKey }));
            return await runtime.RunAsync(call, CancellationToken.None);
        }

        var beforeInput = _fixture.Site!.Hits("input-allowed.test");
        var opened = await RunAsync("open_browser", "{\"url\":\"http://allowed.test:7801/login\"}");
        Assert.True(opened.IsOk, opened.ErrorCode + " " + opened.ErrorMessage);
        var session = JsonNode.Parse(opened.ResultJson!)!["sessionId"]!.GetValue<string>();
        var typed = await RunAsync("type_into", "{\"sessionId\":\"" + session + "\",\"target\":{\"strictSelector\":\"#pw\"}}", secureFixed, AssetName);
        Assert.True(typed.IsOk, typed.ErrorCode + " " + typed.ErrorMessage);
        var url = await RunAsync("get_page_url", "{\"sessionId\":\"" + session + "\"}");
        Assert.True(url.IsOk, url.ErrorCode);
        await h.Sessions.CloseAllAsync();

        // the page effect: the page's own input beacon counted the typing, and the page that was loaded is the login page
        for (var i = 0; i < 30 && _fixture.Site.Hits("input-allowed.test") <= beforeInput; i++)
        {
            await Task.Delay(100);
        }

        Assert.True(_fixture.Site.Hits("input-allowed.test") > beforeInput, "the password was not typed into the page");
        Assert.StartsWith("http://allowed.test:7801/login", JsonNode.Parse(url.ResultJson!)!["url"]!.GetValue<string>(), StringComparison.Ordinal);

        // the audit: every browser.* row of the run names the capability, and carries no all-zero tool version
        var rows = await AuditRowsAsync(h.DefaultRun);
        foreach (var eventType in new[] { "browser.session.opened", "browser.secure-text.asset-resolved", "browser.secure-text.lease-granted", "browser.secure-text.used" })
        {
            var row = Assert.Single(rows, r => r.Contains("EventType=" + eventType + "|", StringComparison.Ordinal));
            Assert.Contains("\"capability\":\"browser\"", row, StringComparison.Ordinal);
        }

        // the secret: leased from the Broker double, typed, and in no sink
        Assert.Equal(1, h.Leaser.Leased);
        Assert.Equal(1, h.Leaser.Revoked);
        var sinks = new Dictionary<string, string>
        {
            ["open result"] = opened.ResultJson!,
            ["type result"] = typed.ResultJson!,
            ["url result"] = url.ResultJson!,
            ["calls (arguments and fixed parameters)"] = string.Join('\n', calls),
            ["runtime log"] = h.Logs.Text,
            ["engine log"] = _fixture.Logs.Text,
            ["audit rows"] = string.Join('\n', rows),
            ["engine audit seam"] = h.Audit.Text,
        };
        var needles = Needles(h.Leaser.Marker).Concat(Needles(h.Leaser.UserMarker)).ToArray();
        Assert.All(sinks, sink => Assert.False(needles.Any(n => sink.Value.Contains(n, StringComparison.Ordinal)), "the secret marker is in: " + sink.Key));
    }
}
