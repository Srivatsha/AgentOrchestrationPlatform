// File: ConnectionTestAndPurgeTests.cs
// The Runner's two background jobs of the connector framework over the REAL implementations (build-connector-framework part 2; controls C27, C28, C29,
// C39, C50): the test-connection worker (claim with UPDLOCK, READPAST, reload from ids, reachability probe, generic result code) and the artifact
// purge under its SQL lease. The Pending rows are created through the same store the Platform API's test route uses (SqlConnectionStore.InsertTestAsync),
// and a real loopback listener is the upstream; the real hosted services run against the real database named by AGENTPLATFORM_TEST_DATABASE.

using System.Net;
using AgentPlatform.AgentCatalog.Application.Connectors;
using AgentPlatform.AgentCatalog.Infrastructure.Persistence;
using AgentPlatform.AgentRunner.Infrastructure.Orchestration;
using AgentPlatform.AgentRunner.Tests.TestSupport;
using AgentPlatform.AgentToolkit.Application.Interfaces;
using AgentPlatform.AgentToolkit.Application.Manifests;
using AgentPlatform.AgentToolkit.Infrastructure.ExternalServices;
using AgentPlatform.Artifacts.Application.Interfaces;
using AgentPlatform.Coordination.Application;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using static AgentPlatform.AgentRunner.Tests.TestSupport.DefinitionRig;

namespace AgentPlatform.AgentRunner.Tests.Integration;

/// <summary>Connection tests and the artifact purge, in the execution zone.</summary>
public sealed class ConnectionTestAndPurgeTests
{
    private static SqlConnectionStore Store() => new(SqlTestSupport.ConnectionString);

    private static async Task<(Guid ConnectionId, Guid RevisionId)> AddConnectionAsync(DefinitionRig rig, string baseUrl, bool activate = true)
    {
        var connectionId = Guid.NewGuid();
        var revisionId = Guid.NewGuid();
        await ExecAsync("INSERT INTO connectors.Connections (ConnectionId, TenantId, DefinitionId, Name, CreatedBy) VALUES (@C, @T, @D, @N, @U);",
            ("@C", connectionId), ("@T", rig.World.TenantId), ("@D", rig.DefinitionId), ("@N", "ct-" + connectionId.ToString("N")), ("@U", rig.Maker));
        if (activate)
        {
            await InsertActiveRevisionAsync(rig.World, connectionId, revisionId, 1, baseUrl, null, null, 1000, null);
        }
        else
        {
            await ExecAsync("INSERT INTO connectors.ConnectionRevisions (RevisionId, ConnectionId, TenantId, RevisionNumber, Status, BaseUrl, MaxRecordsPerCall, AuthoredBy) VALUES (@R, @C, @T, 1, N'Draft', @B, 1000, @A);",
                ("@R", revisionId), ("@C", connectionId), ("@T", rig.World.TenantId), ("@B", baseUrl), ("@A", rig.Maker));
        }

        return (connectionId, revisionId);
    }

    private static async Task<(string Status, string? Code, int? HttpStatus)> TestRowAsync(Guid testId) =>
        (await ScalarAsync("SELECT Status FROM connectors.ConnectionTests WHERE TestId = @I", ("@I", testId)),
         await ScalarAsync("SELECT ResultCode FROM connectors.ConnectionTests WHERE TestId = @I", ("@I", testId)) is { Length: > 0 } code ? code : null,
         int.TryParse(await ScalarAsync("SELECT HttpStatus FROM connectors.ConnectionTests WHERE TestId = @I", ("@I", testId)), out var status) ? status : null);

    private static async Task<Guid> RequestAsync(DefinitionRig rig, Guid connectionId, Guid revisionId) =>
        (await Store().InsertTestAsync(rig.World.TenantId, rig.Checker, connectionId, revisionId, default)).TestId;

    /// <summary>C27, C28: the API-side insert creates a Pending row and the upstream sees nothing until the Runner worker runs; the worker then writes OK, the HTTP status and no other text, and takes no session.</summary>
    [Fact]
    public async Task Worker_ClaimsAPendingRow_ProbesAndWritesOnlyTheCode()
    {
        await using var rig = await CreateAsync((c, _) => LoopbackServer.WriteAsync(c, 200, "text/plain", "BANNER-MARKER"));
        var (connectionId, revisionId) = await AddConnectionAsync(rig, $"{rig.Server.Origin}/v1");
        var testId = await RequestAsync(rig, connectionId, revisionId);

        Assert.Equal(("Pending", null, null), await TestRowAsync(testId));
        Assert.Empty(rig.Server.Requests);

        var done = await rig.Provider.GetRequiredService<ConnectionTestWorker>().RunOnceAsync(default);

        Assert.True(done >= 1);
        Assert.Equal(("Completed", "OK", 200), await TestRowAsync(testId));
        var request = Assert.Single(rig.Server.Requests);
        Assert.Equal("/v1", request.PathAndQuery);
        Assert.False(request.Headers.ContainsKey("Authorization"));
        Assert.Empty(rig.Sessions.Opens);
        Assert.DoesNotContain("BANNER-MARKER", await ScalarAsync("SELECT CONCAT(ClaimedBy, ResultCode, Status) FROM connectors.ConnectionTests WHERE TestId = @I", ("@I", testId)), StringComparison.Ordinal);
        var constructor = typeof(ConnectionTestWorker).GetConstructors().Single().GetParameters();
        Assert.DoesNotContain(constructor, p => p.ParameterType.Name.Contains("Broker", StringComparison.OrdinalIgnoreCase) || p.ParameterType.Name.Contains("Session", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>C28: a Draft revision can be tested before activation; a 404 is HTTP_STATUS with the number; a 302 to another host is REDIRECT_NOT_FOLLOWED and the second host saw nothing.</summary>
    [Fact]
    public async Task Worker_ReportsStatusAndRedirects_WithGenericCodes()
    {
        await using var second = LoopbackServer.Json("{}");
        await using var rig = await CreateAsync((c, _) =>
        {
            if (c.Request.RawUrl!.StartsWith("/redirect", StringComparison.Ordinal))
            {
                c.Response.StatusCode = 302;
                c.Response.RedirectLocation = second.Origin + "/";
                return Task.CompletedTask;
            }

            return LoopbackServer.WriteAsync(c, 404, "application/json", "{}");
        });
        var notFound = await AddConnectionAsync(rig, $"{rig.Server.Origin}/missing", activate: false);
        var redirect = await AddConnectionAsync(rig, $"{rig.Server.Origin}/redirect");
        var notFoundTest = await RequestAsync(rig, notFound.ConnectionId, notFound.RevisionId);
        var redirectTest = await RequestAsync(rig, redirect.ConnectionId, redirect.RevisionId);

        await rig.Provider.GetRequiredService<ConnectionTestWorker>().RunOnceAsync(default);

        Assert.Equal(("Completed", "HTTP_STATUS", 404), await TestRowAsync(notFoundTest));
        Assert.Equal(("Completed", "REDIRECT_NOT_FOLLOWED", 302), await TestRowAsync(redirectTest));
        Assert.Empty(second.Requests);
    }

    /// <summary>C28: a host off the allow-list and a private literal address are refused with their codes and no socket is opened; a slow upstream is TIMEOUT.</summary>
    [Fact]
    public async Task Worker_RefusesDisallowedHostsAndPrivateAddresses_AndTimesOut()
    {
        await using var rig = await CreateAsync((c, _) => Task.Delay(3000));
        var offList = await AddConnectionAsync(rig, $"http://not-allowed.example.test:{rig.Server.Port}/v1");
        var privateLiteral = await AddConnectionAsync(rig, $"http://127.0.0.1:{rig.Server.Port}/v1");
        var slow = await AddConnectionAsync(rig, $"{rig.Server.Origin}/v1");
        var offListTest = await RequestAsync(rig, offList.ConnectionId, offList.RevisionId);
        var privateTest = await RequestAsync(rig, privateLiteral.ConnectionId, privateLiteral.RevisionId);

        var worker = rig.Provider.GetRequiredService<ConnectionTestWorker>();
        await worker.RunOnceAsync(default);
        Assert.Equal(("Completed", "HOST_NOT_ALLOWED", null), await TestRowAsync(offListTest));
        Assert.Equal(("Completed", "PRIVATE_ADDRESS", null), await TestRowAsync(privateTest));
        Assert.Empty(rig.Server.Requests);

        var shortProbe = new ConnectionProbe(
            rig.Provider.GetRequiredService<System.Net.Http.IHttpClientFactory>(), rig.Provider.GetRequiredService<IOutboundUrlAllowlistPolicy>(), rig.Provider.GetRequiredService<BaseUrlPolicy>(),
            NullLogger<ConnectionProbe>.Instance, TimeSpan.FromSeconds(1));
        var fastWorker = new ConnectionTestWorker(SqlTestSupport.ConnectionString, rig.Provider.GetRequiredService<IConnectionStore>(), shortProbe, NullLogger<ConnectionTestWorker>.Instance);
        var slowTest = await RequestAsync(rig, slow.ConnectionId, slow.RevisionId);
        await fastWorker.RunOnceAsync(default);
        Assert.Equal(("Completed", "TIMEOUT", null), await TestRowAsync(slowTest));
    }

    /// <summary>C29: two Runner workers draining six Pending rows at once probe each upstream exactly once (every row is claimed once); a Running claim older than 2 minutes becomes Expired.</summary>
    [Fact]
    public async Task ConcurrentWorkers_ClaimEachRowOnce_AndStaleClaimsExpire()
    {
        await using var rig = await CreateAsync((c, _) => LoopbackServer.WriteAsync(c, 200, "application/json", "{}"));
        var tests = new List<Guid>();
        for (var i = 0; i < 6; i++)
        {
            var connection = await AddConnectionAsync(rig, $"{rig.Server.Origin}/c{i}");
            tests.Add(await RequestAsync(rig, connection.ConnectionId, connection.RevisionId));
        }

        var first = rig.Provider.GetRequiredService<ConnectionTestWorker>();
        var second = new ConnectionTestWorker(SqlTestSupport.ConnectionString, rig.Provider.GetRequiredService<IConnectionStore>(), rig.Provider.GetRequiredService<ConnectionProbe>(), NullLogger<ConnectionTestWorker>.Instance);
        await Task.WhenAll(first.RunOnceAsync(default), second.RunOnceAsync(default));

        Assert.All(tests, id => Assert.Equal("Completed", TestRowAsync(id).GetAwaiter().GetResult().Status));
        var codes = string.Join(",", tests.Select(id => TestRowAsync(id).GetAwaiter().GetResult().Code ?? "-"));
        Assert.True(rig.Server.Requests.Count == 6, "codes: " + codes + "; paths: " + string.Join(",", rig.Server.Requests.Select(r => r.PathAndQuery)));
        Assert.Equal(6, rig.Server.Requests.Select(r => r.PathAndQuery).Distinct().Count());

        var stale = await AddConnectionAsync(rig, $"{rig.Server.Origin}/stale");
        var staleTest = Guid.NewGuid();
        await ExecAsync("INSERT INTO connectors.ConnectionTests (TestId, TenantId, ConnectionId, RevisionId, RequestedBy, Status, ClaimedAt, ClaimedBy) VALUES (@I, @T, @C, @R, @U, N'Running', DATEADD(MINUTE, -3, SYSUTCDATETIME()), N'dead-runner');",
            ("@I", staleTest), ("@T", rig.World.TenantId), ("@C", stale.ConnectionId), ("@R", stale.RevisionId), ("@U", rig.Checker));
        await first.SweepAsync(default);
        Assert.Equal(("Expired", null, null), await TestRowAsync(staleTest));
    }

    /// <summary>D11 end to end: the real hosted service, running with background services on, claims a row created through the API-side store and completes it without any call from the test.</summary>
    [Fact]
    public async Task HostedService_CompletesARowCreatedThroughTheApiStore()
    {
        await using var rig = await CreateAsync((c, _) => LoopbackServer.WriteAsync(c, 200, "application/json", "{}"));
        var (connectionId, revisionId) = await AddConnectionAsync(rig, $"{rig.Server.Origin}/hosted");
        var testId = await RequestAsync(rig, connectionId, revisionId);
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["BackgroundServices:Enabled"] = "true", ["ConnectionTests:PollSeconds"] = "1" }).Build();
        var service = new ConnectionTestHostedService(rig.Provider.GetRequiredService<ConnectionTestWorker>(), configuration, NullLogger<ConnectionTestHostedService>.Instance);

        await service.StartAsync(default);
        try
        {
            for (var attempt = 0; attempt < 40 && (await TestRowAsync(testId)).Status != "Completed"; attempt++)
            {
                await Task.Delay(500);
            }
        }
        finally
        {
            await service.StopAsync(default);
        }

        Assert.Equal(("Completed", "OK", 200), await TestRowAsync(testId));
    }

    /// <summary>C50: the real purge service, as a hosted service under the SQL lease, deletes an expired artifact (object gone, row Deleted); two instances contend and exactly one holds the lease.</summary>
    [Fact]
    public async Task PurgeHostedService_DeletesExpiredArtifacts_UnderASingleLease()
    {
        await using var rig = await CreateAsync((c, _) => LoopbackServer.WriteAsync(c, 200, "application/json", "{}"));
        var writer = rig.Provider.GetRequiredService<IArtifactWriter>();
        var document = System.Text.Encoding.UTF8.GetBytes("{\"columns\":[],\"records\":[{\"v\":1}],\"truncated\":false}");
        var expired = (await writer.WriteAsync(new ArtifactWriteRequest(rig.World.TenantId, rig.ProjectId, rig.RunId, Guid.NewGuid(), null, 1, document), default)).ArtifactId!.Value;
        var fresh = (await writer.WriteAsync(new ArtifactWriteRequest(rig.World.TenantId, rig.ProjectId, rig.RunId, Guid.NewGuid(), null, 1, document), default)).ArtifactId!.Value;
        await ExecAsync("UPDATE artifacts.Artifacts SET ExpiresAt = CreatedAt WHERE ArtifactId = @A;", ("@A", expired));
        Assert.Equal(2, Directory.EnumerateFiles(rig.ArtifactRoot, "*.bin", SearchOption.AllDirectories).Count());

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["BackgroundServices:Enabled"] = "true", ["Artifacts:PurgeIntervalSeconds"] = "1" }).Build();
        var timing = new LeaseTimingOptions { RetryInterval = TimeSpan.FromMilliseconds(300), VerifyInterval = TimeSpan.FromMilliseconds(300) };
        var leases = rig.Provider.GetRequiredService<IDistributedLeaseFactory>();
        var one = new ArtifactPurgeHostedService(rig.Provider, leases, timing, configuration, NullLoggerFactory.Instance);
        var two = new ArtifactPurgeHostedService(rig.Provider, leases, timing, configuration, NullLoggerFactory.Instance);

        await one.StartAsync(default);
        await two.StartAsync(default);
        try
        {
            for (var attempt = 0; attempt < 60 && await ScalarAsync("SELECT State FROM artifacts.Artifacts WHERE ArtifactId = @A", ("@A", expired)) != "Deleted"; attempt++)
            {
                await Task.Delay(500);
            }

            Assert.Equal(1, new[] { one, two }.Count(s => s.IsLeader));
        }
        finally
        {
            await one.StopAsync(default);
            await two.StopAsync(default);
        }

        Assert.Equal("Deleted", await ScalarAsync("SELECT State FROM artifacts.Artifacts WHERE ArtifactId = @A", ("@A", expired)));
        Assert.Equal("Committed", await ScalarAsync("SELECT State FROM artifacts.Artifacts WHERE ArtifactId = @A", ("@A", fresh)));
        Assert.Single(Directory.EnumerateFiles(rig.ArtifactRoot, "*.bin", SearchOption.AllDirectories));
    }
}
