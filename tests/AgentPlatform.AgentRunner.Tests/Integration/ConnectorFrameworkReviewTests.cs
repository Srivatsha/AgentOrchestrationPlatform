// File: ConnectorFrameworkReviewTests.cs
// Tests added by the review of build-connector-framework (revision cycle 1) over the REAL implementations, against the real SQL Server database named by
// AGENTPLATFORM_TEST_DATABASE and real loopback listeners: tool-fixed parameters through the Runner (S5), span tags on the engine's HttpClient (S6, C35),
// the structured refusal reason of the reachability probe (S7, C28), the per-tenant test-connection rate limit under parallel requests (S12), the start-up
// warning when no artifact backend is set (S17), and the real probe's CONNECT_FAILED and TLS_FAILED codes (Q7).
// Each test builds its own rig (its own tenant), so nothing here depends on another test's rows.

using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using AgentPlatform.AgentCatalog.Infrastructure.Persistence;
using AgentPlatform.AgentRunner.Infrastructure.DependencyInjection;
using AgentPlatform.AgentRunner.Infrastructure.Orchestration;
using AgentPlatform.AgentRunner.Tests.TestSupport;
using AgentPlatform.AgentToolkit.Application.Interfaces;
using AgentPlatform.AgentToolkit.Application.Manifests;
using AgentPlatform.AgentToolkit.Domain.Exceptions;
using AgentPlatform.AgentToolkit.Infrastructure.ExternalServices;
using AgentPlatform.Artifacts.Application.Interfaces;
using AgentPlatform.Artifacts.Application.Services;
using AgentPlatform.Observability.OpenTelemetry;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OpenTelemetry;
using OpenTelemetry.Trace;
using Xunit;
using static AgentPlatform.AgentRunner.Tests.TestSupport.DefinitionRig;

namespace AgentPlatform.AgentRunner.Tests.Integration;

/// <summary>A policy that refuses every target with a fixed structured reason, to prove the probe maps on the reason and never on the text.</summary>
internal sealed class RefusingPolicy : IOutboundUrlAllowlistPolicy
{
    private readonly string _host;
    private readonly TargetRejectionReason _reason;

    /// <summary>Creates the policy.</summary>
    /// <param name="host">The host named in the exception text.</param>
    /// <param name="reason">The structured reason.</param>
    public RefusingPolicy(string host, TargetRejectionReason reason)
    {
        _host = host;
        _reason = reason;
    }

    /// <inheritdoc/>
    public Task ValidateUrlAsync(Uri targetUrl, CancellationToken cancellationToken) =>
        throw new UnauthorizedTargetException(_host, "text that mentions private, DNS resolution failed and the allowlist all at once", _reason);

    /// <inheritdoc/>
    public Task<IPAddress> ResolveValidatedAddressAsync(string host, int port, CancellationToken cancellationToken) =>
        throw new UnauthorizedTargetException(_host, "text that mentions private, DNS resolution failed and the allowlist all at once", _reason);
}

/// <summary>A read-only backend whose read fails the way a denied or unreachable bucket does (S2).</summary>
internal sealed class DeniedBackendReader : IArtifactReader
{
    /// <inheritdoc/>
    public Task<byte[]?> GetAsync(AgentPlatform.Artifacts.Domain.ArtifactKey key, CancellationToken cancellationToken) => throw new IOException("injected backend failure");
}

/// <summary>Review tests of the connector framework's Runner side.</summary>
public sealed class ConnectorFrameworkReviewTests
{
    private static Task Json(HttpListenerContext c, string body) => LoopbackServer.WriteAsync(c, 200, "application/json", body);

    /// <summary>S5 / C30: a tool-fixed parameter is merged into the request and always wins: the model's value for that name is refused (the upstream sees nothing), the derived schema does not offer it, and the fixed value is stored on the published tool version.</summary>
    [Fact]
    public async Task FixedParameterWins()
    {
        await using var rig = await CreateAsync((c, _) => Json(c, Items(2)), fixedParametersJson: "{\"q\":\"fixed-q\"}");

        Assert.Equal("{\"q\":\"fixed-q\"}", rig.Tool.FixedParametersJson);
        Assert.DoesNotContain("\"q\"", rig.Tool.InputSchemaJson, StringComparison.Ordinal);

        var ok = await rig.CallAsync("{}");
        Assert.True(ok.IsOk, ok.ErrorMessage);
        Assert.Equal("/v1/items?q=fixed-q", Assert.Single(rig.Server.Requests).PathAndQuery);

        var overridden = await rig.CallAsync("{\"q\":\"model-value\"}");
        Assert.False(overridden.IsOk);
        Assert.Equal("invalid_arguments", overridden.ErrorCode);
        Assert.Single(rig.Server.Requests); // nothing more reached the upstream
    }

    private static async Task<List<Activity>> RunWithSpansAsync(string operationKey, string argumentsJson)
    {
        var spans = new SynchronizedSpanSink();
        await using var rig = await CreateAsync(
            (c, _) => Json(c, Items(2)),
            operationKey: operationKey,
            replace: services =>
            {
                var telemetry = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Observability:Exporter"] = "Null", ["Observability:SampleRate"] = "1" }).Build();
                services.AddPlatformTelemetry(telemetry);
                services.AddOpenTelemetry().WithTracing(t => t.AddInMemoryExporter(spans));
            });
        var tracer = rig.Provider.GetRequiredService<TracerProvider>();
        // The call runs inside a platform span, as a node does in a real run, so the HttpClient span is a child of a sampled parent.
        using var source = new ActivitySource(AgentPlatform.Observability.Application.Telemetry.TelemetryNames.ActivitySourceName);
        using (var node = source.StartActivity("test-node"))
        {
            Assert.NotNull(node);
            var outcome = await rig.CallAsync(argumentsJson);
            Assert.True(outcome.IsOk, outcome.ErrorMessage);
        }

        tracer.ForceFlush(5000);
        return spans.Snapshot();
    }

    /// <summary>S6 / C35: with the platform telemetry on, a path value and a query value that carry a marker appear in no tag, name or display name of any span the engine's HttpClient produced; the telemetry is live (other spans arrive). The engine's client sets ActivityHeadersPropagator to null, so today it produces NO client span at all; if one is ever added it must carry the origin only, which the loop also asserts.</summary>
    [Fact]
    public async Task SpansCarryOriginOnly()
    {
        foreach (var (operationKey, arguments, marker) in new[]
        {
            ("get_item", "{\"id\":\"PATH-MARKER-5e1c\"}", "MARKER-5e1c"),
            ("list", "{\"q\":\"QUERY-MARKER-5e1c\"}", "MARKER-5e1c"),
        })
        {
            var spans = await RunWithSpansAsync(operationKey, arguments);
            var http = spans.Where(s => s.Tags.Any(t => t.Key is "http.request.method" or "http.method")).ToList();
            Assert.NotEmpty(spans); // the exporter and the platform telemetry are live (the node span and the SQL spans arrive)
            foreach (var span in spans)
            {
                Assert.DoesNotContain(marker, span.DisplayName, StringComparison.Ordinal);
                Assert.DoesNotContain(marker, span.OperationName, StringComparison.Ordinal);
                Assert.All(span.Tags, tag => Assert.DoesNotContain(marker, tag.Value ?? string.Empty, StringComparison.Ordinal));
                Assert.All(span.TagObjects, tag => Assert.DoesNotContain(marker, tag.Value?.ToString() ?? string.Empty, StringComparison.Ordinal));
            }

            Assert.All(http, s => Assert.DoesNotContain("/v1/", s.GetTagItem("url.full")?.ToString() ?? string.Empty, StringComparison.Ordinal));
        }
    }

    /// <summary>S7 / C28: the probe maps the outbound policy's STRUCTURED reason, never its text: the same text that mentions "private" and "DNS resolution failed" maps to each code by the enum alone.</summary>
    [Fact]
    public async Task ProbeMapsTheStructuredReason_NotTheText()
    {
        await using var rig = await CreateAsync((c, _) => Json(c, Items(1)));
        var baseUrlPolicy = rig.Provider.GetRequiredService<BaseUrlPolicy>();
        var clients = rig.Provider.GetRequiredService<IHttpClientFactory>();
        foreach (var (reason, expected) in new[]
        {
            (TargetRejectionReason.HostNotAllowed, "HOST_NOT_ALLOWED"),
            (TargetRejectionReason.DnsFailed, "DNS_FAILED"),
            (TargetRejectionReason.PrivateAddress, "PRIVATE_ADDRESS"),
        })
        {
            var probe = new ConnectionProbe(clients, new RefusingPolicy("private-host.example", reason), baseUrlPolicy, NullLogger<ConnectionProbe>.Instance);
            var result = await probe.ProbeAsync(rig.Server.Origin + "/v1", default);
            Assert.Equal(expected, result.ResultCode);
            Assert.Null(result.HttpStatus);
        }
    }

    /// <summary>S7 / C28 with the real policy: an allow-listed host that does not resolve (a .invalid name) is DNS_FAILED, and an allow-listed host whose NAME contains "private" but resolves nowhere is DNS_FAILED too (the name does not decide the code).</summary>
    [Fact]
    public async Task ProbeWithTheRealPolicy_DnsFailureIsDnsFailed()
    {
        await using var rig = await CreateAsync(
            (c, _) => Json(c, Items(1)),
            configure: new Dictionary<string, string?> { ["AgentToolkit:AllowedHosts:1"] = "no-such-host.invalid", ["AgentToolkit:AllowedHosts:2"] = "private-name.invalid" });
        var probe = rig.Provider.GetRequiredService<ConnectionProbe>();

        Assert.Equal("DNS_FAILED", (await probe.ProbeAsync($"http://no-such-host.invalid:{rig.Server.Port}/v1", default)).ResultCode);
        Assert.Equal("DNS_FAILED", (await probe.ProbeAsync($"http://private-name.invalid:{rig.Server.Port}/v1", default)).ResultCode);
    }

    /// <summary>S12: fifteen parallel test requests on fifteen connections of ONE tenant, started behind a barrier, insert at most ten rows (the per-tenant limit); the rest are rate-limited.</summary>
    [Fact]
    public async Task TestConnectionRateLimit_HoldsUnderParallelRequests()
    {
        await using var rig = await CreateAsync((c, _) => Json(c, Items(1)));
        var connections = new List<(Guid ConnectionId, Guid RevisionId)>();
        for (var i = 0; i < 15; i++)
        {
            var connectionId = Guid.NewGuid();
            var revisionId = Guid.NewGuid();
            await ExecAsync("INSERT INTO connectors.Connections (ConnectionId, TenantId, DefinitionId, Name, CreatedBy) VALUES (@C, @T, @D, @N, @U);",
                ("@C", connectionId), ("@T", rig.World.TenantId), ("@D", rig.DefinitionId), ("@N", "rl-" + connectionId.ToString("N")), ("@U", rig.Maker));
            await InsertActiveRevisionAsync(rig.World, connectionId, revisionId, 1, $"{rig.Server.Origin}/v1", null, null, 1000, null);
            connections.Add((connectionId, revisionId));
        }

        var store = new SqlConnectionStore(SqlTestSupport.ConnectionString);
        using var gate = new Barrier(connections.Count);
        var outcomes = await Task.WhenAll(connections.Select(c => Task.Run(async () =>
        {
            gate.SignalAndWait();
            try
            {
                await store.InsertTestAsync(rig.World.TenantId, rig.Checker, c.ConnectionId, c.RevisionId, default);
                return "inserted";
            }
            catch (Exception ex)
            {
                return ex.GetType().Name;
            }
        })));

        Assert.Equal(10, outcomes.Count(o => o == "inserted"));
        Assert.Equal(5, outcomes.Count(o => o == "ConnectorRateLimitedException"));
        Assert.Equal("10", await ScalarAsync("SELECT COUNT(*) FROM connectors.ConnectionTests WHERE TenantId = @T", ("@T", rig.World.TenantId)));
    }

    /// <summary>S17: with Artifacts:Backend unset the Runner's artifact writer is the disabled one, the start-up logger writes the fixed Warning once, and the Worker host registers that logger; with a backend it writes nothing.</summary>
    [Fact]
    public async Task StartupWarning_WhenNoArtifactBackendIsSet()
    {
        await using var disabled = await CreateAsync((c, _) => Json(c, Items(1)), configure: new Dictionary<string, string?> { ["Artifacts:Backend"] = string.Empty });
        var writer = disabled.Provider.GetRequiredService<IArtifactWriter>();
        Assert.IsType<DisabledArtifactWriter>(writer);
        var captured = new CapturingLogger<ArtifactStoreStatusLogger>();
        await new ArtifactStoreStatusLogger(writer, captured).StartAsync(default);
        var warning = Assert.Single(captured.Entries);
        Assert.Equal(LogLevel.Warning, warning.Level);
        Assert.Contains("Artifacts:Backend is not set", warning.Message, StringComparison.Ordinal);

        await using var enabled = await CreateAsync((c, _) => Json(c, Items(1)));
        var quiet = new CapturingLogger<ArtifactStoreStatusLogger>();
        await new ArtifactStoreStatusLogger(enabled.Provider.GetRequiredService<IArtifactWriter>(), quiet).StartAsync(default);
        Assert.Empty(quiet.Entries);

        var host = new ServiceCollection().AddAgentRunnerWorkerHost();
        Assert.Contains(host, d => d.ImplementationType == typeof(ArtifactStoreStatusLogger));
    }

    /// <summary>Q7: through the real worker and the real probe, a closed loopback port is CONNECT_FAILED and a listener that answers an https request with garbage is TLS_FAILED; neither stores an HTTP status or any text from the peer.</summary>
    [Fact]
    public async Task RealProbe_ReportsConnectFailedAndTlsFailed_WithNoStatusAndNoPeerText()
    {
        var closedPort = TestPorts.GetFree();
        // Dual-mode, because "localhost" may resolve to ::1 or 127.0.0.1 and the connect callback uses the first address it is given.
        using var garbage = new TcpListener(IPAddress.IPv6Any, 0);
        garbage.Server.DualMode = true;
        garbage.Start();
        var garbagePort = ((IPEndPoint)garbage.LocalEndpoint).Port;
        using var cancel = new CancellationTokenSource();
        var accepting = Task.Run(async () =>
        {
            while (!cancel.IsCancellationRequested)
            {
                using var client = await garbage.AcceptTcpClientAsync(cancel.Token);
                await client.GetStream().WriteAsync(System.Text.Encoding.ASCII.GetBytes("GARBAGE-BANNER-7d2a this is not a TLS server\r\n"), cancel.Token);
                await Task.Delay(200, cancel.Token);
            }
        }, cancel.Token);

        try
        {
            await using var rig = await CreateAsync(
                (c, _) => Json(c, Items(1)),
                configure: new Dictionary<string, string?>
                {
                    ["Connectors:AllowedPorts:1"] = closedPort.ToString(),
                    ["Connectors:AllowedPorts:2"] = garbagePort.ToString(),
                });
            var closed = await AddConnectionAsync(rig, $"http://localhost:{closedPort}/v1");
            var tls = await AddConnectionAsync(rig, $"https://localhost:{garbagePort}/v1");
            var closedTest = await InsertTestAsync(rig, closed);
            var tlsTest = await InsertTestAsync(rig, tls);

            var worker = rig.Provider.GetRequiredService<ConnectionTestWorker>();
            while (await worker.ClaimAsync(default, rig.World.TenantId) is { } claim)
            {
                await worker.CompleteAsync(claim, default);
            }

            foreach (var (testId, expected) in new[] { (closedTest, "CONNECT_FAILED"), (tlsTest, "TLS_FAILED") })
            {
                Assert.Equal("Completed", await ScalarAsync("SELECT Status FROM connectors.ConnectionTests WHERE TestId = @I", ("@I", testId)));
                Assert.Equal(expected, await ScalarAsync("SELECT ResultCode FROM connectors.ConnectionTests WHERE TestId = @I", ("@I", testId)));
                Assert.Equal(string.Empty, await ScalarAsync("SELECT CONVERT(NVARCHAR(20), HttpStatus) FROM connectors.ConnectionTests WHERE TestId = @I", ("@I", testId)));
                Assert.DoesNotContain("GARBAGE-BANNER", await ScalarAsync("SELECT CONCAT(ResultCode, Status, ClaimedBy) FROM connectors.ConnectionTests WHERE TestId = @I", ("@I", testId)), StringComparison.Ordinal);
            }
        }
        finally
        {
            cancel.Cancel();
            garbage.Stop();
            try
            {
                await accepting;
            }
            catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException)
            {
            }
        }
    }

    /// <summary>S2: when the backend FAILS (not when an object is missing), read_artifact answers artifact_unavailable, never artifact_not_found; the artifactRef resolver returns null (the node fails its normal way); a truly missing object is still artifact_not_found.</summary>
    [Fact]
    public async Task BackendFailure_IsUnavailable_NotNotFound_ForReadArtifactAndArtifactRef()
    {
        await using var rig = await CreateAsync((c, _) => Json(c, Items(300)), replace: services => services.AddSingleton<IArtifactReader>(new DeniedBackendReader()));
        var written = JsonDocument.Parse((await rig.CallAsync()).ResultJson!).RootElement.GetProperty("artifactId").GetGuid();
        var reader = rig.Provider.GetRequiredService<IArtifactContentReader>();
        var attribution = rig.Provider.GetRequiredService<AgentPlatform.AgentRunner.Application.Interfaces.IRunAttributionReader>();
        var tool = new AgentPlatform.AgentRunner.Infrastructure.AgentInvoke.ReadArtifactTool(reader, attribution, NullLogger.Instance);

        var failed = await tool.ReadAsync(rig.World.TenantId, rig.RunId, "{\"artifactId\":\"" + written + "\"}", default);
        Assert.False(failed.Succeeded);
        Assert.Equal("artifact_unavailable", JsonDocument.Parse(failed.Json).RootElement.GetProperty("error").GetString());

        Assert.Null(await AgentPlatform.AgentRunner.Infrastructure.AgentInvoke.ArtifactRefResolver.ResolveSummaryAsync(reader, attribution, rig.World.TenantId, rig.RunId, written, default));

        var missing = await tool.ReadAsync(rig.World.TenantId, rig.RunId, "{\"artifactId\":\"" + Guid.NewGuid() + "\"}", default);
        Assert.Equal("artifact_not_found", JsonDocument.Parse(missing.Json).RootElement.GetProperty("error").GetString());
    }

    /// <summary>S9 / C28: the Runner's real provider resolves the address classifier to the DEFAULT one (loopback, link-local and private ranges refused), and no file under src registers an INetworkAddressClassifier except the Toolkit's composition: a test-only classifier cannot reach a production host by accident.</summary>
    [Fact]
    public void RunnerProvider_UsesTheDefaultAddressClassifier_AndNoOtherSourceFileRegistersOne()
    {
        var configuration = new ConfigurationBuilder()
            .AddConfiguration(AgentInvokeTestSupport.BuildConfiguration("http://localhost:1", allowedHost: "localhost"))
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Artifacts:Backend"] = string.Empty })
            .Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAgentRunnerInfrastructureCore(configuration, "Production");
        using var provider = services.BuildServiceProvider();

        var classifier = provider.GetRequiredService<INetworkAddressClassifier>();
        Assert.Equal("DefaultNetworkAddressClassifier", classifier.GetType().Name);
        Assert.True(classifier.IsPrivateOrReserved(IPAddress.Loopback));
        Assert.True(classifier.IsPrivateOrReserved(IPAddress.Parse("10.1.2.3")));
        Assert.True(classifier.IsPrivateOrReserved(IPAddress.Parse("169.254.169.254")));
        Assert.False(classifier.IsPrivateOrReserved(IPAddress.Parse("93.184.216.34")));

        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "AgentOrchestrationPlatform.sln")))
        {
            root = root.Parent;
        }

        Assert.NotNull(root);
        var registrars = Directory.EnumerateFiles(Path.Combine(root!.FullName, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .Where(f => System.Text.RegularExpressions.Regex.IsMatch(File.ReadAllText(f), @"(AddSingleton|AddScoped|AddTransient|TryAddSingleton|Replace)\s*(<\s*INetworkAddressClassifier|\(\s*ServiceDescriptor[^;]*INetworkAddressClassifier)"))
            .Select(Path.GetFileName)
            .ToList();
        Assert.Equal(new[] { "AgentToolkitServiceCollectionExtensions.cs" }, registrars);
    }

    private static async Task<(Guid ConnectionId, Guid RevisionId)> AddConnectionAsync(DefinitionRig rig, string baseUrl)
    {
        var connectionId = Guid.NewGuid();
        var revisionId = Guid.NewGuid();
        await ExecAsync("INSERT INTO connectors.Connections (ConnectionId, TenantId, DefinitionId, Name, CreatedBy) VALUES (@C, @T, @D, @N, @U);",
            ("@C", connectionId), ("@T", rig.World.TenantId), ("@D", rig.DefinitionId), ("@N", "rv-" + connectionId.ToString("N")), ("@U", rig.Maker));
        await InsertActiveRevisionAsync(rig.World, connectionId, revisionId, 1, baseUrl, null, null, 1000, null);
        return (connectionId, revisionId);
    }

    private static async Task<Guid> InsertTestAsync(DefinitionRig rig, (Guid ConnectionId, Guid RevisionId) connection) =>
        (await new SqlConnectionStore(SqlTestSupport.ConnectionString).InsertTestAsync(rig.World.TenantId, rig.Checker, connection.ConnectionId, connection.RevisionId, default)).TestId;
}
