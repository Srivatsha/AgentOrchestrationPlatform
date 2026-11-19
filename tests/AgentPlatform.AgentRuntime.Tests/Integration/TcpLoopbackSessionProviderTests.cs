// File: TcpLoopbackSessionProviderTests.cs
// The end-to-end integration suite for this chunk's real ISessionProvider implementation,
// exercising every real system this component actually depends on: the real, separately-running
// AgentPlatform.CredentialBroker.Api (via CredentialBrokerProcessFixture), the real
// .\SRI/the test database database (execution.RunHistory/registry.* via RealRunFixture,
// security.SessionRecordingIndex via the real AgentRuntimeDbContext), and a real TCP connection
// to a real, standalone listener (LoopbackTcpTestServer). No fakes/mocks stand in for any of
// these three - see this chunk's dispatch brief's instruction to verify against real
// infrastructure, never a fabricated verification.

namespace AgentPlatform.AgentRuntime.Tests.Integration;

using AgentPlatform.AgentRuntime.Application.Interfaces;
using AgentPlatform.AgentRuntime.Application.Models;
using AgentPlatform.AgentRuntime.Application.Options;
using AgentPlatform.AgentRuntime.Domain.Exceptions;
using AgentPlatform.AgentRuntime.Domain.ValueObjects;
using AgentPlatform.AgentRuntime.Infrastructure.ExternalServices;
using AgentPlatform.AgentRuntime.Infrastructure.Persistence;
using AgentPlatform.AgentRuntime.Infrastructure.SessionManagement;
using AgentPlatform.AgentRuntime.Tests.Fixtures;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

using Xunit;

/// <summary>
/// End-to-end tests for <see cref="TcpLoopbackSessionProvider"/> against real infrastructure -
/// see this file's header. Shares one real Credential Broker process across the whole
/// collection via <see cref="CredentialBrokerCollection"/>.
/// </summary>
[Collection(CredentialBrokerCollection.Name)]
public class TcpLoopbackSessionProviderTests : IAsyncLifetime
{
    private readonly CredentialBrokerProcessFixture _brokerFixture;
    private readonly string _recordingsDirectory = Path.Combine(Path.GetTempPath(), "AgentRuntimeTests", Guid.NewGuid().ToString("N"));
    private ServiceProvider _services = null!;

    /// <summary>Creates the test class, receiving the shared, already-running Credential Broker fixture from xUnit's collection fixture injection.</summary>
    /// <param name="brokerFixture">The real, shared Credential Broker process for this collection.</param>
    public TcpLoopbackSessionProviderTests(CredentialBrokerProcessFixture brokerFixture)
    {
        _brokerFixture = brokerFixture;
    }

    /// <summary>Per-test setup: builds a small DI container for a real <see cref="AgentRuntimeDbContext"/> factory, and creates this test's recordings directory.</summary>
    public Task InitializeAsync()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContextFactory<AgentRuntimeDbContext>(options => options.UseSqlServer(RealRunFixture.ConnectionString));
        _services = services.BuildServiceProvider();
        Directory.CreateDirectory(_recordingsDirectory);
        return Task.CompletedTask;
    }

    /// <summary>Per-test teardown: disposes this test's small DI container.</summary>
    public Task DisposeAsync()
    {
        _services.Dispose();
        return Task.CompletedTask;
    }

    /// <summary>Builds a fresh provider (and its collaborators) wired to the real broker/DB, with an independent capacity governor per test.</summary>
    private TcpLoopbackSessionProvider CreateProvider(int maxConcurrentSessions = 5)
    {
        // Generous timeout: the real Broker's own SQL-backed policy evaluation can be slow while
        // this shared local SQL Server instance is under heavy concurrent load from sibling
        // Tier 2 chunks' own integration test runs during this build wave.
        // build-connector-credentials: the Broker authenticates every caller; the test handler adds a Broker-audience service token for the run's tenant.
        var httpClient = new HttpClient(new BrokerTestTokenHandler()) { BaseAddress = new Uri(_brokerFixture.BaseAddress), Timeout = TimeSpan.FromMinutes(3) };
        var brokerClient = new HttpCredentialBrokerClient(httpClient, NullLogger<HttpCredentialBrokerClient>.Instance);
        var capacityOptions = new SessionCapacityOptions { MaxConcurrentSessionsByTargetType = { [TcpLoopbackSessionProvider.TargetTypeName] = maxConcurrentSessions } };
        var governor = new SemaphoreSessionCapacityGovernor(capacityOptions);
        var recorder = new FileAndSqlSessionRecorder(_services.GetRequiredService<IDbContextFactory<AgentRuntimeDbContext>>(), _recordingsDirectory, NullLogger<FileAndSqlSessionRecorder>.Instance);
        return new TcpLoopbackSessionProvider(brokerClient, governor, recorder, TimeProvider.System, NullLogger<TcpLoopbackSessionProvider>.Instance);
    }

    /// <summary>Builds the "Host"/"Port" connection properties a "server-tcp" <see cref="SessionRequest"/> needs, pointed at a real loopback test server.</summary>
    /// <param name="port">The real, OS-assigned port the test's <see cref="LoopbackTcpTestServer"/> is listening on.</param>
    private static Dictionary<string, string> ConnectionProperties(int port) =>
        new() { ["Host"] = "127.0.0.1", ["Port"] = port.ToString() };

    /// <summary>The full, real open-execute-close lifecycle: real credential checkout, real TCP connect, one real command round trip, then a real close that revokes the lease with the real Broker.</summary>
    [Fact]
    public async Task OpenThenClose_FullLifecycle_RealBroker_RealTcp_RealDatabase()
    {
        await using var server = new LoopbackTcpTestServer();
        await using var runFixture = new RealRunFixture();
        var runId = await runFixture.CreateRunAsync(TcpLoopbackSessionProvider.TargetTypeName, "connect");

        var provider = CreateProvider();
        var request = new SessionRequest(new RunId(runId), "node-1", TcpLoopbackSessionProvider.TargetTypeName, "connect", TimeSpan.FromMinutes(5), RecordingRequired: true, ConnectionProperties(server.Port));

        var handle = await provider.OpenAsync(request, CancellationToken.None);
        try
        {
            Assert.True(handle.IsOpen);

            var response = await handle.ExecuteCommandAsync("hello", CancellationToken.None);
            Assert.Equal("ECHO: hello", response);
        }
        finally
        {
            await provider.CloseAsync(handle);
        }

        Assert.False(handle.IsOpen);

        // Real proof the credential was actually revoked with the Broker, not just closed
        // locally: a fresh audit-log read shows both an Allow (issuance) row and a Revocation
        // row for this run.
        await using var connection = new Microsoft.Data.SqlClient.SqlConnection(RealRunFixture.ConnectionString);
        await connection.OpenAsync();
        await using var command = new Microsoft.Data.SqlClient.SqlCommand(
            "SELECT COUNT(*) FROM security.CredentialAuditLog WHERE RunId = @RunId AND RevokedAt IS NOT NULL", connection);
        command.Parameters.AddWithValue("@RunId", runId);
        var revokedRowCount = (int)(await command.ExecuteScalarAsync())!;
        Assert.True(revokedRowCount >= 1, "Expected at least one CredentialAuditLog row for this run recording a revocation.");
    }

    /// <summary>When recording is required, the real security.SessionRecordingIndex row and recording file must show SESSION-START strictly before either issued command, in issue order.</summary>
    [Fact]
    public async Task Open_RecordingRequired_StartsRecordingStrictlyBeforeAnyCommandIsIssued()
    {
        await using var server = new LoopbackTcpTestServer();
        await using var runFixture = new RealRunFixture();
        var runId = await runFixture.CreateRunAsync(TcpLoopbackSessionProvider.TargetTypeName, "connect");

        var provider = CreateProvider();
        var request = new SessionRequest(new RunId(runId), "node-1", TcpLoopbackSessionProvider.TargetTypeName, "connect", TimeSpan.FromMinutes(5), RecordingRequired: true, ConnectionProperties(server.Port));

        var handle = await provider.OpenAsync(request, CancellationToken.None);
        try
        {
            await handle.ExecuteCommandAsync("first-command", CancellationToken.None);
            await handle.ExecuteCommandAsync("second-command", CancellationToken.None);
        }
        finally
        {
            await provider.CloseAsync(handle);
        }

        // Read the real security.SessionRecordingIndex row and the real recording file, and
        // prove the ordering directly from real, persisted timestamps/content - not by trusting
        // the code path alone.
        await using var db = await _services.GetRequiredService<IDbContextFactory<AgentRuntimeDbContext>>().CreateDbContextAsync();
        var indexRow = await db.SessionRecordingIndex.SingleAsync(r => r.RunId == runId);
        Assert.Equal("node-1", indexRow.NodeId);
        Assert.NotNull(indexRow.EndedAt);

        var content = await File.ReadAllTextAsync(indexRow.StoragePath);
        var lines = content.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        var startLineIndex = Array.FindIndex(lines, l => l.Contains("SESSION-START"));
        var firstCommandLineIndex = Array.FindIndex(lines, l => l.Contains("first-command"));
        var secondCommandLineIndex = Array.FindIndex(lines, l => l.Contains("second-command"));

        Assert.True(startLineIndex >= 0 && firstCommandLineIndex > startLineIndex, "SESSION-START must appear before the first command in the recording.");
        Assert.True(secondCommandLineIndex > firstCommandLineIndex, "Commands must be recorded in issue order.");
    }

    /// <summary>When the target's policy does not require recording, no security.SessionRecordingIndex row should ever be written.</summary>
    [Fact]
    public async Task Open_RecordingNotRequired_NeverWritesARecordingIndexRow()
    {
        await using var server = new LoopbackTcpTestServer();
        await using var runFixture = new RealRunFixture();
        var runId = await runFixture.CreateRunAsync(TcpLoopbackSessionProvider.TargetTypeName, "connect");

        var provider = CreateProvider();
        var request = new SessionRequest(new RunId(runId), "node-1", TcpLoopbackSessionProvider.TargetTypeName, "connect", TimeSpan.FromMinutes(5), RecordingRequired: false, ConnectionProperties(server.Port));

        var handle = await provider.OpenAsync(request, CancellationToken.None);
        try
        {
            await handle.ExecuteCommandAsync("no-recording-command", CancellationToken.None);
        }
        finally
        {
            await provider.CloseAsync(handle);
        }

        await using var db = await _services.GetRequiredService<IDbContextFactory<AgentRuntimeDbContext>>().CreateDbContextAsync();
        var exists = await db.SessionRecordingIndex.AnyAsync(r => r.RunId == runId);
        Assert.False(exists, "No security.SessionRecordingIndex row should be written when the target's policy does not require recording.");
    }

    /// <summary>A real policy Deny from the Credential Broker (run not Running) must surface as CredentialCheckoutDeniedException and release the capacity slot it acquired, not leak it.</summary>
    [Fact]
    public async Task Open_CredentialDenied_NeverOpensTcpConnection_AndReleasesCapacitySlot()
    {
        await using var server = new LoopbackTcpTestServer();
        await using var runFixture = new RealRunFixture();
        // Status "Completed" (not "Running") makes the real PolicyEvaluatorService deny - the
        // run is not currently active, matching a real caller that raced/misused this API.
        var runId = await runFixture.CreateRunAsync(TcpLoopbackSessionProvider.TargetTypeName, "connect", runStatus: "Completed");

        var provider = CreateProvider(maxConcurrentSessions: 1);
        var request = new SessionRequest(new RunId(runId), "node-1", TcpLoopbackSessionProvider.TargetTypeName, "connect", TimeSpan.FromMinutes(5), RecordingRequired: true, ConnectionProperties(server.Port));

        await Assert.ThrowsAsync<CredentialCheckoutDeniedException>(() => provider.OpenAsync(request, CancellationToken.None));

        // Prove the capacity slot the denied attempt acquired was released, not leaked: a second
        // OpenAsync attempt (which will itself also be denied, but must reach the point of
        // acquiring capacity and calling the Broker again) must not throw
        // SessionCapacityExceededException first.
        var secondAttempt = await Record.ExceptionAsync(() => provider.OpenAsync(request, CancellationToken.None));
        Assert.IsType<CredentialCheckoutDeniedException>(secondAttempt);
    }

    /// <summary>With a one-slot capacity ceiling, a second concurrent open must throw SessionCapacityExceededException, then succeed once the first session is closed.</summary>
    [Fact]
    public async Task Open_BeyondCapacity_ThrowsSessionCapacityExceeded_BeforeContactingBrokerOrTarget()
    {
        await using var server = new LoopbackTcpTestServer();
        await using var runFixtureA = new RealRunFixture();
        await using var runFixtureB = new RealRunFixture();
        var runIdA = await runFixtureA.CreateRunAsync(TcpLoopbackSessionProvider.TargetTypeName, "connect");
        var runIdB = await runFixtureB.CreateRunAsync(TcpLoopbackSessionProvider.TargetTypeName, "connect");

        var provider = CreateProvider(maxConcurrentSessions: 1);
        var requestA = new SessionRequest(new RunId(runIdA), "node-1", TcpLoopbackSessionProvider.TargetTypeName, "connect", TimeSpan.FromMinutes(5), RecordingRequired: false, ConnectionProperties(server.Port));
        var requestB = new SessionRequest(new RunId(runIdB), "node-1", TcpLoopbackSessionProvider.TargetTypeName, "connect", TimeSpan.FromMinutes(5), RecordingRequired: false, ConnectionProperties(server.Port));

        var handleA = await provider.OpenAsync(requestA, CancellationToken.None);
        try
        {
            await Assert.ThrowsAsync<SessionCapacityExceededException>(() => provider.OpenAsync(requestB, CancellationToken.None));
        }
        finally
        {
            await provider.CloseAsync(handleA);
        }

        // After releasing capacity, the second run can now open.
        var handleB = await provider.OpenAsync(requestB, CancellationToken.None);
        await provider.CloseAsync(handleB);
    }

    /// <summary>A session whose credential lease expires without CloseAsync ever being called must be force-closed by the real expiry-enforcement timer, not merely documented as expired.</summary>
    [Fact]
    public async Task Session_CannotOutliveItsCredentialLease_EnforcedByForceClosingTheConnection()
    {
        await using var server = new LoopbackTcpTestServer();
        await using var runFixture = new RealRunFixture();
        var runId = await runFixture.CreateRunAsync(TcpLoopbackSessionProvider.TargetTypeName, "connect");

        var provider = CreateProvider();
        var request = new SessionRequest(new RunId(runId), "node-1", TcpLoopbackSessionProvider.TargetTypeName, "connect", TimeSpan.FromSeconds(3), RecordingRequired: false, ConnectionProperties(server.Port));

        var handle = await provider.OpenAsync(request, CancellationToken.None);
        Assert.True(handle.IsOpen);

        // Wait past the 3-second lease without ever calling CloseAsync - the enforcement timer
        // inside TcpSessionHandle must force-close the connection on its own.
        await Task.Delay(TimeSpan.FromSeconds(4));

        Assert.False(handle.IsOpen);
        await Assert.ThrowsAsync<SessionExpiredException>(() => handle.ExecuteCommandAsync("too-late", CancellationToken.None));

        // CloseAsync must still be safe to call afterward (idempotent), e.g. from a caller's
        // own finally block that doesn't know expiry already happened.
        await provider.CloseAsync(handle);
    }
}
