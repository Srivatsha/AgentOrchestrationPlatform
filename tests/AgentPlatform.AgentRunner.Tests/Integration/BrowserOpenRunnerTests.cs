// File: BrowserOpenRunnerTests.cs
// The Runner side of the Browser wizard's Test step (build-browser-connection-wizard A2), with the REAL ConnectionTestWorker over the REAL SQL rows (connectors.ConnectionTests, migration
// 0066) and a recording stand-in for the browser start-page probe (the probe itself is proved over a fake engine and a live Chromium in the BrowserEngine tests):
//   * a BrowserOpen row is handed to the probe with the ids, the claimed tenant and the REVISION's own base URL (never anything from the row), and no credential is leased: the row
//     completes with the probe's fixed code, status, elapsed time, CredentialMode NotNeeded and PreviewJson holding exactly {"sameOrigin":true|false};
//   * every probe code (OK, HTTP_STATUS, BROWSER_NAVIGATION_FAILED, BROWSER_BLOCKED, BROWSER_BUSY, BROWSER_UNAVAILABLE) is accepted by the migrated row constraints;
//   * with no probe composed (the browser engine is off in this Runner), or a definition that is not a Browser one, the row completes BROWSER_UNAVAILABLE and nothing is opened;
//   * the finished open is audited as runner.connector.fetch-completed with the host only.

using AgentPlatform.AgentCatalog.Application.Connectors;
using AgentPlatform.AgentCatalog.Infrastructure.Persistence;
using AgentPlatform.AgentRunner.Infrastructure.DependencyInjection;
using AgentPlatform.AgentRunner.Infrastructure.Orchestration;
using AgentPlatform.AgentRunner.Tests.TestSupport;
using AgentPlatform.Audit.Infrastructure;
using AgentPlatform.AgentToolkit.Application.Manifests;
using AgentPlatform.BrowserEngine.Infrastructure.Sessions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;
using static AgentPlatform.AgentRunner.Tests.Integration.HostBindingSupport;
using static AgentPlatform.AgentRunner.Tests.TestSupport.DefinitionRig;

namespace AgentPlatform.AgentRunner.Tests.Integration;

/// <summary>A start-page probe that records what it was given and answers a fixed result.</summary>
internal sealed class RecordingStartPageProbe : IBrowserStartPageProbe
{
    /// <summary>The result every call returns.</summary>
    public BrowserStartPageResult Result { get; set; } = new("OK", 200, 412, true);

    /// <summary>The calls: tenant, connection, revision, probe id and start URL.</summary>
    public List<(Guid TenantId, Guid ConnectionId, Guid RevisionId, Guid ProbeId, string StartUrl)> Calls { get; } = new();

    /// <inheritdoc/>
    public Task<BrowserStartPageResult> ProbeAsync(Guid tenantId, Guid connectionId, Guid revisionId, Guid probeId, string startUrl, CancellationToken cancellationToken)
    {
        Calls.Add((tenantId, connectionId, revisionId, probeId, startUrl));
        return Task.FromResult(Result);
    }
}

/// <summary>The BrowserOpen test kind in the Runner.</summary>
[Collection("ConnectionTestWorkers")]
public sealed class BrowserOpenRunnerTests
{
    private static Action<IServiceCollection> Compose(RecordingStartPageProbe? probe, bool realAudit) => services =>
    {
        if (realAudit)
        {
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:AgentRunner"] = TestDatabase.ConnectionString(), ["Audit:ChainLockTimeoutMs"] = "25000" }).Build();
            services.AddSingleton<IConfiguration>(configuration);
            services.AddPlatformAuditing(configuration, "AgentRunner", "agent-runner-worker");
            services.AddRunnerAuditing();
        }

        services.RemoveAll<IBrowserStartPageProbe>();
        if (probe is not null)
        {
            services.AddSingleton<IBrowserStartPageProbe>(probe);
        }
    };

    /// <summary>Adds a connection with an Active revision (start URL = the rig's loopback origin) whose definition has the given engine, in the rig's tenant; returns the connection id.</summary>
    private static async Task<Guid> AddConnectionAsync(DefinitionRig rig, string engine)
    {
        var world = rig.World;
        var definitionId = Guid.NewGuid();
        var versionId = Guid.NewGuid();
        var connectionId = Guid.NewGuid();
        var manifest = engine == "Browser" ? BrowserDefinitionRules.Manifest("Portal") : "{\"manifestVersion\":1}";
        var sha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(manifest))).ToLowerInvariant();
        await ExecAsync("INSERT INTO connectors.ConnectorDefinitions (DefinitionId, TenantId, [Key], EngineType, Provider, DisplayName, IconKey, CreatedBy) VALUES (@D, @T, @K, @E, @P, N'Portal', N'generic', @U);",
            ("@D", definitionId), ("@T", world.TenantId), ("@K", FixedTestData.UniqueName("b")), ("@E", engine), ("@P", engine == "Browser" ? "playwright" : "generic"), ("@U", world.Author.UserId));
        await ExecAsync("INSERT INTO connectors.ConnectorDefinitionVersions (DefinitionVersionId, DefinitionId, TenantId, VersionNumber, Status, ManifestJson, AuthoredBy) VALUES (@V, @D, @T, 1, N'Draft', @M, @A);",
            ("@V", versionId), ("@D", definitionId), ("@T", world.TenantId), ("@M", manifest), ("@A", world.Author.UserId));
        await ExecAsync("UPDATE connectors.ConnectorDefinitionVersions SET Status = N'Published', PublishedBy = @P, PublishedAt = SYSUTCDATETIME(), ManifestSha256 = @H, StatusChangedBy = @P, StatusChangedAt = SYSUTCDATETIME() WHERE DefinitionVersionId = @V;",
            ("@P", world.Approver.UserId), ("@H", sha), ("@V", versionId));
        await ExecAsync("INSERT INTO connectors.Connections (ConnectionId, TenantId, DefinitionId, Name, CreatedBy) VALUES (@C, @T, @D, @N, @U);",
            ("@C", connectionId), ("@T", world.TenantId), ("@D", definitionId), ("@N", FixedTestData.UniqueName("portal")), ("@U", world.Author.UserId));
        await InsertActiveRevisionAsync(world, connectionId, Guid.NewGuid(), 1, rig.Server.Origin + "/v1", null, null, 1000, null);
        return connectionId;
    }

    /// <summary>Requests a BrowserOpen test of the connection through the store, claims exactly that row and completes it; returns the test id.</summary>
    private static async Task<Guid> RunAsync(DefinitionRig rig, Guid connectionId)
    {
        var store = new SqlConnectionStore(SqlTestSupport.ConnectionString);
        var testId = (await store.InsertTestAsync(rig.World.TenantId, rig.Checker, connectionId, null, new ConnectionTestSpec("BrowserOpen", null, null), default)).TestId;
        var worker = rig.Provider.GetRequiredService<ConnectionTestWorker>();
        var claim = await worker.ClaimAsync(default, rig.World.TenantId);
        Assert.Equal(testId, claim!.TestId);
        Assert.Equal("BrowserOpen", claim.Kind);
        await worker.CompleteAsync(claim, default);
        return testId;
    }

    private static async Task<string> RowAsync(Guid testId) =>
        Assert.Single(await RowsAsync("SELECT CONCAT(Status, N'|', ResultCode, N'|', ISNULL(CAST(HttpStatus AS NVARCHAR(10)), N'null'), N'|', CredentialMode, N'|', ISNULL(PreviewJson, N'null'), N'|', ISNULL(RequestPath, N'null')) FROM connectors.ConnectionTests WHERE TestId = @I", ("@I", testId))).TrimEnd('|');

    /// <summary>The probe gets the ids and the revision's own start URL; the row keeps the code, status, elapsed time, NotNeeded and only the sameOrigin flag; the open is audited with the host only.</summary>
    [Fact]
    public async Task Probe_GetsTheRevisionStartUrl_AndTheRowKeepsOnlyTheFixedResult()
    {
        var probe = new RecordingStartPageProbe();
        await using var rig = await CreateAsync((c, _) => LoopbackServer.WriteAsync(c, 200, "text/plain", "x"), replace: Compose(probe, realAudit: true), lockIsolation: true);

        var connection = await AddConnectionAsync(rig, "Browser");
        var testId = await RunAsync(rig, connection);

        var call = Assert.Single(probe.Calls);
        Assert.Equal(rig.World.TenantId, call.TenantId);
        Assert.Equal(connection, call.ConnectionId);
        Assert.Equal(rig.Server.Origin + "/v1", call.StartUrl);
        Assert.Equal("Completed|OK|200|NotNeeded|{\"sameOrigin\":true}|null", await RowAsync(testId));
        Assert.Equal(412, Convert.ToInt32(Assert.Single(await RowsAsync("SELECT ElapsedMs FROM connectors.ConnectionTests WHERE TestId = @I", ("@I", testId))).TrimEnd('|')));
        Assert.Empty(rig.Server.Requests); // the Runner's HTTP probe never touched the start page
        var audit = Assert.Single(await RowsAsync(
            "SELECT Outcome, JSON_VALUE(Attributes, '$.kind'), JSON_VALUE(Attributes, '$.host'), JSON_VALUE(Attributes, '$.credentialUsed') FROM audit.AuditEvents WHERE EventType = N'runner.connector.fetch-completed' AND JSON_VALUE(Attributes, '$.jobId') = @I",
            ("@I", testId.ToString("D"))));
        Assert.Equal("Granted|BrowserOpen|localhost:" + rig.Server.Port + "|false", audit.TrimEnd('|'));
    }

    /// <summary>Every probe code is stored; a result with no page keeps no preview; a final page on another origin stores sameOrigin false.</summary>
    [Fact]
    public async Task EveryProbeCode_IsAcceptedByTheMigratedConstraints()
    {
        var probe = new RecordingStartPageProbe();
        await using var rig = await CreateAsync((c, _) => LoopbackServer.WriteAsync(c, 200, "text/plain", "x"), replace: Compose(probe, realAudit: false), lockIsolation: true);

        var connection = await AddConnectionAsync(rig, "Browser");
        probe.Result = new BrowserStartPageResult("OK", 200, 90, false);
        Assert.Equal("Completed|OK|200|NotNeeded|{\"sameOrigin\":false}|null", await RowAsync(await RunAsync(rig, connection)));
        probe.Result = new BrowserStartPageResult("HTTP_STATUS", 404, 90, true);
        Assert.Equal("Completed|HTTP_STATUS|404|NotNeeded|{\"sameOrigin\":true}|null", await RowAsync(await RunAsync(rig, connection)));
        foreach (var code in new[] { "BROWSER_NAVIGATION_FAILED", "BROWSER_BLOCKED", "BROWSER_BUSY", "BROWSER_UNAVAILABLE" })
        {
            probe.Result = new BrowserStartPageResult(code, null, 5, null);
            Assert.Equal($"Completed|{code}|null|NotNeeded|null|null", await RowAsync(await RunAsync(rig, connection)));
        }
    }

    /// <summary>
    /// A probe answering BROWSER_LOW_MEMORY completes the row with that code (migration 0068 allows it), while a made-up code is still refused by the constraint.
    /// </summary>
    /// <remarks>
    /// Steps:
    /// 1. Compose the real ConnectionTestWorker with a fake probe whose result is BROWSER_LOW_MEMORY and run a BrowserOpen test.
    /// 2. Assert the row is Completed with ResultCode BROWSER_LOW_MEMORY, NotNeeded and no preview.
    /// 3. Try to set the same row's ResultCode to a made-up value and assert SQL Server refuses it (CK_ConnectionTests_ResultCode); the stored code is unchanged.
    /// </remarks>
    [Fact]
    public async Task LowMemoryProbeCode_IsStored_AndABogusCodeStillViolatesTheConstraint()
    {
        var probe = new RecordingStartPageProbe { Result = new BrowserStartPageResult("BROWSER_LOW_MEMORY", null, 7, null) };
        await using var rig = await CreateAsync((c, _) => LoopbackServer.WriteAsync(c, 200, "text/plain", "x"), replace: Compose(probe, realAudit: false), lockIsolation: true);

        var testId = await RunAsync(rig, await AddConnectionAsync(rig, "Browser"));

        Assert.Equal("Completed|BROWSER_LOW_MEMORY|null|NotNeeded|null|null", await RowAsync(testId));
        var refused = await Assert.ThrowsAnyAsync<Exception>(() => ExecAsync("UPDATE connectors.ConnectionTests SET ResultCode = N'BROWSER_NOT_A_CODE' WHERE TestId = @I;", ("@I", testId)));
        Assert.Contains("CK_ConnectionTests_ResultCode", refused.Message, StringComparison.Ordinal);
        Assert.Equal("Completed|BROWSER_LOW_MEMORY|null|NotNeeded|null|null", await RowAsync(testId));
    }

    /// <summary>With no probe composed the row completes BROWSER_UNAVAILABLE and nothing is opened.</summary>
    [Fact]
    public async Task NoProbeComposed_CompletesBrowserUnavailable()
    {
        await using var rig = await CreateAsync((c, _) => LoopbackServer.WriteAsync(c, 200, "text/plain", "x"), replace: Compose(null, realAudit: false), lockIsolation: true);

        var testId = await RunAsync(rig, await AddConnectionAsync(rig, "Browser"));

        Assert.Equal("Completed|BROWSER_UNAVAILABLE|null|NotNeeded|null|null", await RowAsync(testId));
        Assert.Empty(rig.Server.Requests);
    }

    /// <summary>A BrowserOpen row of a connection whose definition is not a Browser one completes BROWSER_UNAVAILABLE without calling the probe.</summary>
    [Fact]
    public async Task ADefinitionThatIsNotABrowserOne_NeverReachesTheProbe()
    {
        var probe = new RecordingStartPageProbe();
        await using var rig = await CreateAsync((c, _) => LoopbackServer.WriteAsync(c, 200, "text/plain", "x"), replace: Compose(probe, realAudit: false), lockIsolation: true);

        var testId = await RunAsync(rig, await AddConnectionAsync(rig, "HttpApi"));

        Assert.Equal("Completed|BROWSER_UNAVAILABLE|null|NotNeeded|null|null", await RowAsync(testId));
        Assert.Empty(probe.Calls);
    }
}
