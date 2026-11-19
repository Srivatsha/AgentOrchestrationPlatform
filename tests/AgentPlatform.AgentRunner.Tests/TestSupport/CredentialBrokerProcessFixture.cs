// File: CredentialBrokerProcessFixture.cs
// Starts and stops a REAL, separate AgentPlatform.CredentialBroker.Api process for this test
// project's own use, on a port dedicated to THIS chunk's test run (8843 - distinct from
// AgentPlatform.AgentRuntime.Tests' own 8543 and the Broker's own production default 8443) so a
// concurrently-building sibling chunk's own real Credential Broker process on this same machine
// is never collided with. Ported from AgentPlatform.AgentRuntime.Tests' own
// CredentialBrokerProcessFixture.cs (same pattern, new port) rather than referenced across test
// project boundaries, matching every sibling Tier 2 chunk's own precedent of owning its own copy
// of this small fixture. This chunk's real ISessionProvider (HttpApiSessionProvider) and its
// HttpApiConnector-based ToolkitActionNodeExecutor both make real, audited credential checkouts
// against this real process - never a fake standing in for ICredentialBrokerClient's own HTTP wire
// contract.

namespace AgentPlatform.AgentRunner.Tests.TestSupport;

using System.Diagnostics;
using System.Net.Sockets;

using Xunit;

/// <summary>xUnit collection fixture that owns one real, running Credential Broker Api process for the whole test run.</summary>
public sealed class CredentialBrokerProcessFixture : IAsyncLifetime
{
    /// <summary>The free port this fixture's Broker instance listens on (OS-assigned per run).</summary>
    // Chosen by the operating system so concurrent worktrees running this suite never share a Broker port.
    public int Port { get; } = TestPorts.GetFree();

    /// <summary>The base address this chunk's own real HttpCredentialBrokerClient wiring should point at.</summary>
    public string BaseAddress => $"http://localhost:{Port}";

    private Process? _process;

    private static readonly string ApiProjectDirectory = Path.GetFullPath(
        Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "CredentialBroker", "AgentPlatform.CredentialBroker.Api"));

    /// <summary>
    /// Builds (to guarantee an up-to-date binary) and starts the real Credential Broker Api
    /// process, then waits for its port to accept a real TCP connection before returning.
    /// </summary>
    /// <remarks>
    /// Steps:
    /// 1. Run `dotnet build` against the Broker's own .csproj - explicit and separate from
    ///    `dotnet run` so this fixture never triggers an implicit restore/build race against
    ///    whatever a concurrently-building sibling chunk's own tooling is doing in the same
    ///    shared solution tree.
    /// 2. Locate the built .dll and start it directly via `dotnet &lt;dll&gt; --urls ...`.
    /// 3. Drain both redirected streams continuously for this process's entire lifetime
    ///    (BeginOutputReadLine/BeginErrorReadLine) - an undrained pipe fills its OS buffer and
    ///    blocks the child's next log write, which is exactly the "SQL Server outage" false lead
    ///    build-agent-runtime lost hours to; see this project's own WorkerProcessHandle.cs for the
    ///    identical concern applied to this chunk's own Worker process.
    /// 4. Poll for the port accepting a real TCP connection, up to a generous timeout.
    /// </remarks>
    /// <exception cref="InvalidOperationException">Thrown if the Broker process never starts accepting connections within the timeout.</exception>
    public async Task InitializeAsync()
    {
        RunDotnet($"build \"{ApiProjectDirectory}\" -c Debug --nologo", ApiProjectDirectory, TimeSpan.FromMinutes(3));

        var dllPath = Path.Combine(ApiProjectDirectory, "bin", "Debug", "net8.0", "AgentPlatform.CredentialBroker.Api.dll");
        if (!File.Exists(dllPath))
        {
            throw new InvalidOperationException($"Expected built Credential Broker Api at {dllPath} but it does not exist.");
        }

        // The Broker's own appsettings.json hardcodes Kestrel:Endpoints:Http:Url (see
        // AgentPlatform.AgentRuntime.Tests' own identical fixture for why --urls alone has no
        // effect) - the configuration-key override below is what actually wins.
        var startInfo = new ProcessStartInfo("dotnet", $"\"{dllPath}\" --Kestrel:Endpoints:Http:Url=http://localhost:{Port}")
        {
            WorkingDirectory = ApiProjectDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };

        // The child Broker reads its own appsettings.json, which names the shared development database; the environment
        // variable (read after the appsettings files) points it at this run's test database instead.
        startInfo.Environment["ConnectionStrings__CredentialBrokerDatabase"] = TestDatabase.ConnectionString();
        // build-vault-secrets: the in-memory backend of this test Broker is allowed only in Development; any other environment needs a vault provider.
        startInfo.Environment["ASPNETCORE_ENVIRONMENT"] = "Development";
        // build-connector-credentials: the Broker authenticates every caller; it trusts only the PUBLIC half of this run's Runner key pair (ServiceTestKeys),
        // the same key the Runner client and the child Worker sign their Broker tokens with, so every test that uses this Broker exercises the Runner's real
        // token path (BrokerTokenHandler), never a stand-in signer.
        startInfo.Environment["ServiceAuth__PublicKeyPem"] = ServiceTestKeys.GeneratedPublicPem;

        _process = Process.Start(startInfo) ?? throw new InvalidOperationException("Failed to start the Credential Broker Api process.");

        _process.OutputDataReceived += (_, _) => { };
        _process.ErrorDataReceived += (_, _) => { };
        _process.BeginOutputReadLine();
        _process.BeginErrorReadLine();

        await WaitForPortAsync(Port, TimeSpan.FromSeconds(30)).ConfigureAwait(false);
    }

    /// <summary>Kills the real Broker process (if still running) - never left dangling across test runs.</summary>
    public Task DisposeAsync()
    {
        if (_process is { HasExited: false })
        {
            _process.Kill(entireProcessTree: true);
            _process.WaitForExit(5000);
        }

        _process?.Dispose();
        return Task.CompletedTask;
    }

    /// <summary>Runs a `dotnet` CLI command synchronously to completion, throwing if it fails.</summary>
    private static void RunDotnet(string arguments, string workingDirectory, TimeSpan timeout)
    {
        var startInfo = new ProcessStartInfo("dotnet", arguments)
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };

        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException($"Failed to start 'dotnet {arguments}'.");
        // Read both streams concurrently, not sequentially - see this file's own header.
        var outputTask = process.StandardOutput.ReadToEndAsync();
        var errorTask = process.StandardError.ReadToEndAsync();
        Task.WaitAll(outputTask, errorTask);
        var output = outputTask.Result;
        var error = errorTask.Result;
        if (!process.WaitForExit((int)timeout.TotalMilliseconds))
        {
            process.Kill(entireProcessTree: true);
            throw new InvalidOperationException($"'dotnet {arguments}' timed out.");
        }

        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"'dotnet {arguments}' failed (exit {process.ExitCode}):\n{output}\n{error}");
        }
    }

    /// <summary>Polls a real TCP connect against localhost:<paramref name="port"/> until it succeeds or the timeout elapses.</summary>
    private static async Task WaitForPortAsync(int port, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                using var probe = new TcpClient();
                await probe.ConnectAsync("localhost", port).ConfigureAwait(false);
                return;
            }
            catch (SocketException)
            {
                await Task.Delay(250).ConfigureAwait(false);
            }
        }

        throw new InvalidOperationException($"Credential Broker Api on port {port} did not become reachable within {timeout}.");
    }
}

/// <summary>xUnit collection definition tying every test class that needs a real, running Credential Broker to one shared process.</summary>
[CollectionDefinition(Name)]
public sealed class CredentialBrokerCollection : ICollectionFixture<CredentialBrokerProcessFixture>
{
    /// <summary>The collection name test classes reference via <c>[Collection(CredentialBrokerCollection.Name)]</c>.</summary>
    public const string Name = "AgentRunner.CredentialBrokerProcess";
}
