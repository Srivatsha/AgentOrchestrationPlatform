// File: CredentialBrokerProcessFixture.cs
// Starts and stops a REAL, separate AgentPlatform.CredentialBroker.Api process for this test
// project's own use - per the dispatch brief's instruction to reference the real, already-built
// Credential Broker rather than reimplementing or faking credential issuance. Bound to a
// dedicated port (8543, distinct from the Broker's own default 8443) specifically so this
// component's own test run cannot collide with another concurrently-building sibling chunk that
// might also be exercising a real Credential Broker Api instance on this same machine right now.
// This is exactly the kind of real, separate OS process the chaos test (kill the process after
// OpenAsync, before CloseAsync) needs to exist ALONGSIDE - the Broker process itself must keep
// running independently of whatever process this chunk's own code runs in, which is the whole
// point of the TTL backstop being real defense in depth rather than same-process cleanup.

namespace AgentPlatform.AgentRuntime.Tests.Fixtures;

using System.Diagnostics;
using System.Net.Sockets;

using Xunit;

/// <summary>xUnit collection fixture that owns one real, running Credential Broker Api process for the whole test run.</summary>
public sealed class CredentialBrokerProcessFixture : IAsyncLifetime
{
    /// <summary>The dedicated port this fixture's Broker instance listens on.</summary>
    public const int Port = 8543;

    /// <summary>The base address tests and production code alike should point their <c>ICredentialBrokerClient</c> at.</summary>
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
    /// 2. Locate the built .dll and start it directly via `dotnet <dll> --urls ...` - faster and
    ///    more predictable than `dotnet run`, and avoids `dotnet run`'s own child-process
    ///    indirection (important later for the chaos test, which needs to kill a SEPARATE
    ///    harness process, not this Broker process).
    /// 3. Poll for the port accepting a real TCP connection, up to a generous timeout, since
    ///    Kestrel startup time varies under load from concurrent sibling builds.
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

        // NOTE: the Broker's own appsettings.json hardcodes a Kestrel:Endpoints:Http:Url
        // (http://localhost:8443, per that file's own header comment about the execution-plane
        // port network-policy.tf expects) - ASP.NET Core's Kestrel configuration section takes
        // precedence over the generic --urls switch, so overriding via --urls alone silently has
        // no effect (confirmed by manually running the Api with --urls and observing it still
        // bind to 8443). The configuration-key override below (Kestrel:Endpoints:Http:Url) is
        // the one thing that actually wins, since it targets the exact same configuration path
        // appsettings.json populates, with command-line configuration taking precedence over the
        // appsettings.json provider in the default host configuration order.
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
        // build-connector-credentials: the Broker authenticates every caller; it trusts only the public key of this test run's stand-in Runner key pair.
        BrokerTestAuth.ConfigureBrokerEnvironment(startInfo.Environment);

        _process = Process.Start(startInfo) ?? throw new InvalidOperationException("Failed to start the Credential Broker Api process.");

        // CRITICAL: a redirected stream that is never read will fill its OS pipe buffer (a few
        // KB on Windows) and then block the CHILD process's next write to it - and the Broker's
        // own NLog Console target writes a line per request/EF Core query, so a long-lived
        // Broker process under real traffic WILL eventually fill an undrained pipe and then
        // simply stop responding to new requests entirely (indistinguishable from the outside
        // from "the database is slow", which is exactly what this looked like before this fix
        // was found and applied). Subscribing + BeginOutputReadLine/BeginErrorReadLine drains
        // both streams asynchronously for the Broker's entire lifetime, discarding the lines
        // (this fixture cares about the Broker's real behavior over HTTP, not its console log).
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
    /// <param name="arguments">The arguments to pass to the `dotnet` executable.</param>
    /// <param name="workingDirectory">The working directory to run in.</param>
    /// <param name="timeout">How long to wait before giving up.</param>
    /// <exception cref="InvalidOperationException">Thrown if the process exits non-zero or times out.</exception>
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
        // Read both streams concurrently, not sequentially - reading stdout to completion before
        // ever touching stderr can itself deadlock if the child writes enough to stderr to fill
        // its own pipe buffer while blocked waiting for stdout to be drained (the same class of
        // bug documented at length on the Broker's own long-lived process above).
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
    /// <param name="port">The port to probe.</param>
    /// <param name="timeout">How long to keep retrying.</param>
    /// <exception cref="InvalidOperationException">Thrown if the port never accepts a connection within the timeout.</exception>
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
    public const string Name = "CredentialBrokerProcess";
}
