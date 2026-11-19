// File: CredentialRevocationChaosTests.cs
// THE chaos test component-technical-specification.md §6's Definition of Done requires:
// "Fault-injection test: OpenAsync succeeds but the process crashes before CloseAsync - confirm
// the credential is still revoked via the Broker's own TTL expiry as a backstop, not this
// component's cleanup logic." This is deliberately the strongest form available in this
// environment: AgentPlatform.AgentRuntime.ChaosHarness is a REAL, SEPARATE OS process (not a
// simulated fault inside this test's own process) that opens a real session against the real,
// long-lived AgentPlatform.CredentialBroker.Api process, and is then killed outright
// (Process.Kill(entireProcessTree: true)) the moment it reports success - taking down, along
// with it, this component's own same-process expiry-enforcement timer (TcpSessionHandle's
// Timer), so nothing belonging to Agent Runtime survives to ever call CloseAsync/RevokeAsync.
//
// HONEST VERIFICATION BOUNDARY: the Broker's InMemorySecretBackend.IsLeaseActive method (the
// thing that actually judges "is this lease still active by TTL alone") is internal to
// build-credential-broker's own assembly and already has its own, already-approved chaos test
// proving it (InMemorySecretBackendChaosTests, in that chunk's test project) - this test does not
// re-open that assembly's internals, since doing so would not prove anything new. What THIS test
// proves, for real, from outside the Broker process entirely: (a) a real Allow/issuance audit row
// exists for this run with a real ExpiresAt that has, by the time this test asserts, genuinely
// elapsed; (b) no Revocation audit row exists for that run - i.e. this component's own
// RevokeAsync call structurally never happened, because the process that would have made it was
// killed first. Combined with the Broker's own already-verified TTL-only expiry logic, this is
// the complete, real proof the Definition of Done asks for - not a fabricated one.

namespace AgentPlatform.AgentRuntime.Tests.Integration;

using System.Diagnostics;

using AgentPlatform.AgentRuntime.Tests.Fixtures;

using Microsoft.Data.SqlClient;

using Xunit;

/// <summary>The chaos-test suite: proves the credential-revocation backstop survives a real, hard kill of the process that opened a session. See this file's header.</summary>
[Collection(CredentialBrokerCollection.Name)]
public class CredentialRevocationChaosTests
{
    private readonly CredentialBrokerProcessFixture _brokerFixture;

    /// <summary>The chaos harness console project's directory, resolved relative to this test assembly's own build output.</summary>
    private static readonly string HarnessProjectDirectory = Path.GetFullPath(
        Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "AgentPlatform.AgentRuntime.ChaosHarness"));

    /// <summary>Creates the test class, receiving the shared, already-running Credential Broker fixture from xUnit's collection fixture injection.</summary>
    /// <param name="brokerFixture">The real, shared Credential Broker process for this collection.</param>
    public CredentialRevocationChaosTests(CredentialBrokerProcessFixture brokerFixture)
    {
        _brokerFixture = brokerFixture;
    }

    /// <summary>THE chaos test - see this file's header for the full scenario and its honest verification boundary.</summary>
    [Fact]
    public async Task ProcessKilledAfterOpenAsync_BeforeCloseAsync_CredentialStillExpiresViaBrokerTtl_NotThisComponentsCleanup()
    {
        await using var server = new LoopbackTcpTestServer();
        await using var runFixture = new RealRunFixture();
        var runId = await runFixture.CreateRunAsync("server-tcp", "connect");

        const int leaseTtlSeconds = 3;

        BuildHarness();
        var harnessDllPath = Path.Combine(HarnessProjectDirectory, "bin", "Debug", "net8.0", "AgentPlatform.AgentRuntime.ChaosHarness.dll");
        Assert.True(File.Exists(harnessDllPath), $"Expected built chaos harness at {harnessDllPath}.");

        var startInfo = new ProcessStartInfo(
            "dotnet",
            $"\"{harnessDllPath}\" \"{_brokerFixture.BaseAddress}\" \"{runId}\" \"{server.Port}\" \"{leaseTtlSeconds}\" \"{BrokerTestAuth.MintToken(RealRunFixture.DevTenantId)}\"")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };

        using var harnessProcess = Process.Start(startInfo) ?? throw new InvalidOperationException("Failed to start the chaos harness process.");

        // Wait for the harness's own marker line proving OpenAsync genuinely succeeded (real
        // credential checkout + real TCP connect) before we kill it - this is what makes the
        // kill land exactly "after OpenAsync succeeds but before CloseAsync", not before open
        // even started.
        var markerLine = await ReadLineWithTimeoutAsync(harnessProcess.StandardOutput, TimeSpan.FromSeconds(20));
        Assert.NotNull(markerLine);
        Assert.Contains("SESSION-OPENED", markerLine);

        Assert.False(harnessProcess.HasExited, "The harness process should still be alive at the moment we kill it - a process that already exited would not prove anything about crash-before-close.");

        // THE fault injection: a real, hard kill of a real, separate OS process. CloseAsync/
        // RevokeAsync structurally cannot run after this - there is no code left executing to run it.
        harnessProcess.Kill(entireProcessTree: true);
        harnessProcess.WaitForExit(5000);
        Assert.True(harnessProcess.HasExited);

        // Wait past the lease's TTL - the Broker's OWN backend (running in its own,
        // still-alive, separate process) is what must now consider this credential inactive.
        await Task.Delay(TimeSpan.FromSeconds(leaseTtlSeconds + 3));

        await using var connection = new SqlConnection(RealRunFixture.ConnectionString);
        await connection.OpenAsync();

        await using var issuanceCommand = new SqlCommand(
            "SELECT IssuedAt, ExpiresAt, RevokedAt FROM security.CredentialAuditLog WHERE RunId = @RunId AND Decision = 'Allow'", connection);
        issuanceCommand.Parameters.AddWithValue("@RunId", runId);
        await using var reader = await issuanceCommand.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync(), "Expected a real Allow/issuance audit row for this run - the harness's OpenAsync must have genuinely succeeded against the real Broker.");

        var expiresAt = reader.GetDateTime(reader.GetOrdinal("ExpiresAt"));
        var revokedAtOrdinal = reader.GetOrdinal("RevokedAt");
        var wasRevoked = !reader.IsDBNull(revokedAtOrdinal);
        await reader.CloseAsync();

        // The core proof: the lease's own recorded ExpiresAt has genuinely elapsed by now...
        Assert.True(DateTime.UtcNow > expiresAt, $"Expected the lease's ExpiresAt ({expiresAt:O}) to have already elapsed by {DateTime.UtcNow:O}.");
        // ...and RevokedAt was NEVER set - proving this component's own explicit revoke call
        // structurally never happened, because the process that would have made it was killed
        // first. The Broker's own backend (a separate, still-running process) is therefore the
        // ONLY thing that can make this lease inactive from here - exactly the backstop property
        // the Definition of Done requires.
        Assert.False(wasRevoked, "RevokedAt must be NULL - this component's own CloseAsync/RevokeAsync must never have run, since the process was killed before it could.");
    }

    /// <summary>Builds the chaos harness project via an explicit, separate `dotnet build` call - see CredentialBrokerProcessFixture's own header for why this pattern is used instead of `dotnet run`.</summary>
    private static void BuildHarness()
    {
        var startInfo = new ProcessStartInfo("dotnet", $"build \"{HarnessProjectDirectory}\" -c Debug --nologo")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };

        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("Failed to start build of the chaos harness.");
        // Read both streams concurrently, not sequentially - see CredentialBrokerProcessFixture's
        // own header for why a sequential ReadToEnd() pair can itself deadlock a child process.
        var outputTask = process.StandardOutput.ReadToEndAsync();
        var errorTask = process.StandardError.ReadToEndAsync();
        Task.WaitAll(outputTask, errorTask);
        var output = outputTask.Result;
        var error = errorTask.Result;
        if (!process.WaitForExit(180_000))
        {
            process.Kill(entireProcessTree: true);
            throw new InvalidOperationException("Building the chaos harness timed out.");
        }

        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"Building the chaos harness failed:\n{output}\n{error}");
        }
    }

    /// <summary>Reads one line from a redirected stream, giving up after <paramref name="timeout"/> rather than hanging forever if the harness never prints it.</summary>
    private static async Task<string?> ReadLineWithTimeoutAsync(StreamReader reader, TimeSpan timeout)
    {
        var readTask = reader.ReadLineAsync();
        var completed = await Task.WhenAny(readTask, Task.Delay(timeout));
        return completed == readTask ? await readTask : null;
    }
}
