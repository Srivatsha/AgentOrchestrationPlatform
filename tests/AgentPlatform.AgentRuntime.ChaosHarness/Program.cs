// File: Program.cs
// A deliberately minimal, standalone process whose only job is to open one real session (real
// credential checkout against the real, separately-running Credential Broker; real TCP connect)
// and then hang forever - so an OUTER test process can kill it (a real OS-level Process.Kill,
// not a simulated fault) at the exact moment after OpenAsync has succeeded but before
// CloseAsync would ever run. This is what CredentialRevocationChaosTests.cs uses to prove the
// chaos-test requirement in component-technical-specification.md §6: "OpenAsync succeeds but the
// process crashes before CloseAsync - confirm the credential is still revoked via the Broker's
// own TTL expiry as a backstop, not this component's cleanup logic." Killing a genuinely separate
// process is a stronger proof than an in-process simulation, since it also takes down
// TcpSessionHandle's own same-process expiry-enforcement timer along with it - the only thing
// left standing afterward is the Broker's own backend TTL, running in ITS OWN, separate process.
//
// Recording is deliberately not exercised here (RecordingRequired: false) - this harness's only
// job is the credential/connection lifecycle; recording-ordering is already covered by
// TcpLoopbackSessionProviderTests. A no-op ISessionRecorder keeps this harness free of any
// database dependency, so a database hiccup can never be mistaken for a chaos-test failure.

using System.Net.Http;

using AgentPlatform.AgentRuntime.Application.Interfaces;
using AgentPlatform.AgentRuntime.Application.Models;
using AgentPlatform.AgentRuntime.Application.Options;
using AgentPlatform.AgentRuntime.Domain.ValueObjects;
using AgentPlatform.AgentRuntime.Infrastructure.ExternalServices;
using AgentPlatform.AgentRuntime.Infrastructure.SessionManagement;

using Microsoft.Extensions.Logging.Abstractions;

if (args.Length is not (4 or 5))
{
    Console.Error.WriteLine("Usage: ChaosHarness <brokerBaseAddress> <runId> <tcpPort> <leaseTtlSeconds> [bearerToken]");
    return 1;
}

var brokerBaseAddress = args[0];
var runId = Guid.Parse(args[1]);
var tcpPort = int.Parse(args[2]);
var leaseTtlSeconds = int.Parse(args[3]);

var httpClient = new HttpClient { BaseAddress = new Uri(brokerBaseAddress) };

// build-connector-credentials: the Broker authenticates every caller. The outer test mints a short-lived Broker-audience service token for the run's
// tenant and hands it over as the optional fifth argument (this harness never holds a signing key).
if (args.Length == 5)
{
    httpClient.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", args[4]);
}

var brokerClient = new HttpCredentialBrokerClient(httpClient, NullLogger<HttpCredentialBrokerClient>.Instance);
var governor = new SemaphoreSessionCapacityGovernor(new SessionCapacityOptions());
var recorder = new NoOpSessionRecorder();
var provider = new TcpLoopbackSessionProvider(brokerClient, governor, recorder, TimeProvider.System, NullLogger<TcpLoopbackSessionProvider>.Instance);

var request = new SessionRequest(
    new RunId(runId),
    NodeId: "chaos-node",
    TargetType: TcpLoopbackSessionProvider.TargetTypeName,
    ScopeName: "connect",
    RequestedCredentialTtl: TimeSpan.FromSeconds(leaseTtlSeconds),
    RecordingRequired: false,
    Properties: new Dictionary<string, string> { ["Host"] = "127.0.0.1", ["Port"] = tcpPort.ToString() });

// Deliberately NOT wrapped in try/finally with CloseAsync - the entire point of this harness is
// that CloseAsync/RevokeAsync must NEVER run, because the outer test kills this process outright
// once it observes the marker line below.
var handle = await provider.OpenAsync(request, CancellationToken.None);

// Console.WriteLine here is deliberate and within the Logging convention's own "outside a test
// project" carve-out: this entire executable IS test infrastructure (a disposable process
// CredentialRevocationChaosTests spawns and kills), not a shipped host or library - its only
// consumer is that one test reading this exact stdout line as its synchronization signal, and it
// is never wired with ILogger/NLog because it has no composition root of its own to speak of.
Console.WriteLine($"SESSION-OPENED {handle.Id} expires={handle.CredentialExpiresAt:O}");
Console.Out.Flush();

// Hang indefinitely - the outer test process kills us from here.
await Task.Delay(Timeout.InfiniteTimeSpan);
return 0;

/// <summary>A recorder that does nothing - this harness never exercises recording (see this file's header).</summary>
sealed class NoOpSessionRecorder : ISessionRecorder
{
    /// <summary>Does nothing and returns an empty storage path - recording is out of scope for this harness.</summary>
    public Task<string> StartAsync(SessionId sessionId, RunId runId, string nodeId, string targetType, DateTimeOffset startedAt, CancellationToken ct) => Task.FromResult(string.Empty);

    /// <summary>Does nothing - recording is out of scope for this harness.</summary>
    public Task RecordCommandAsync(SessionId sessionId, string command, string output, DateTimeOffset recordedAt, CancellationToken ct) => Task.CompletedTask;

    /// <summary>Does nothing - recording is out of scope for this harness.</summary>
    public Task StopAsync(SessionId sessionId, DateTimeOffset endedAt, CancellationToken ct) => Task.CompletedTask;
}
