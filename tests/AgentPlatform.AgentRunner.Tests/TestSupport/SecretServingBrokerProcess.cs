// File: SecretServingBrokerProcess.cs
// A REAL, separately started Credential Broker process that serves static credentials from the Development secret provider (Secrets:Provider=Development),
// for the connector credential end-to-end tests (build-connector-credentials part 2). Unlike CredentialBrokerProcessFixture (the in-memory backend, whose
// synthetic values are random), this Broker returns the credential a test placed at the TENANT-BOUND path
//     Secrets:Development:credentials/<tenant id, lower-case GUID>/<target type, lower case>/<scope, lower case>
// as JSON fields (for example {"apiKey":"..."}), exactly the path StoreBackedSecretBackend reads. The secret reaches the process through an ENVIRONMENT
// variable of the child (never a command line, never a file), and it trusts only the public half of this run's Runner key pair (ServiceTestKeys), the same
// key the Runner signs its Broker tokens with, so the call under test goes through the Runner's real token path.
// Each instance owns a free port and is killed on dispose. The Broker project is built first (explicit, separate from running it).

namespace AgentPlatform.AgentRunner.Tests.TestSupport;

using System.Diagnostics;
using System.Net.Sockets;

/// <summary>A running Credential Broker with one tenant-bound static secret.</summary>
internal sealed class SecretServingBrokerProcess : IAsyncDisposable
{
    private static readonly string ApiProjectDirectory = Path.GetFullPath(
        Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "CredentialBroker", "AgentPlatform.CredentialBroker.Api"));

    private readonly Process _process;
    private readonly System.Text.StringBuilder _output = new();

    /// <summary>Everything the Broker process wrote to its standard output and error so far (QA-B05: a test searches it for a secret marker).</summary>
    public string Output
    {
        get
        {
            lock (_output)
            {
                return _output.ToString();
            }
        }
    }

    private SecretServingBrokerProcess(Process process, int port)
    {
        _process = process;
        Port = port;
    }

    /// <summary>The port the Broker listens on.</summary>
    public int Port { get; }

    /// <summary>The base address the Runner's Broker client is pointed at.</summary>
    public string BaseAddress => $"http://localhost:{Port}";

    /// <summary>The logical name of a static credential in the Development provider: credentials/&lt;tenant&gt;/&lt;target&gt;/&lt;scope&gt;, all lower case.</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="targetType">The target type.</param>
    /// <param name="scopeName">The scope name.</param>
    /// <returns>The logical secret name.</returns>
    public static string SecretName(Guid tenantId, string targetType, string scopeName) =>
        $"credentials/{tenantId:D}/{targetType.ToLowerInvariant()}/{scopeName.ToLowerInvariant()}";

    /// <summary>Builds and starts the Broker with one secret at the tenant-bound path.</summary>
    /// <param name="tenantId">The tenant the secret belongs to.</param>
    /// <param name="targetType">The credential target type.</param>
    /// <param name="scopeName">The credential scope name.</param>
    /// <param name="secretJson">The credential as a JSON object of string fields.</param>
    /// <returns>The running Broker.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Build the Broker project (an up-to-date build is quick).
    /// 2. Start the built dll on a free port in the Development environment with the test database, the run's public key and the one secret in the environment.
    /// 3. Drain both output streams for the process's whole life and wait until the port accepts a connection.
    /// </remarks>
    public static async Task<SecretServingBrokerProcess> StartAsync(Guid tenantId, string targetType, string scopeName, string secretJson)
    {
        Build();
        var dll = Path.Combine(ApiProjectDirectory, "bin", "Debug", "net8.0", "AgentPlatform.CredentialBroker.Api.dll");
        var port = TestPorts.GetFree();
        var startInfo = new ProcessStartInfo("dotnet", $"\"{dll}\" --Kestrel:Endpoints:Http:Url=http://localhost:{port}")
        {
            WorkingDirectory = ApiProjectDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        startInfo.Environment["ConnectionStrings__CredentialBrokerDatabase"] = TestDatabase.ConnectionString();
        startInfo.Environment["ASPNETCORE_ENVIRONMENT"] = "Development";
        startInfo.Environment["ServiceAuth__PublicKeyPem"] = ServiceTestKeys.GeneratedPublicPem;
        startInfo.Environment["Secrets__Provider"] = "Development";
        startInfo.Environment["Secrets__Development__" + SecretName(tenantId, targetType, scopeName)] = secretJson;

        var process = Process.Start(startInfo) ?? throw new InvalidOperationException("Failed to start the Credential Broker Api process.");
        var broker = new SecretServingBrokerProcess(process, port);
        process.OutputDataReceived += (_, e) => broker.Capture(e.Data);
        process.ErrorDataReceived += (_, e) => broker.Capture(e.Data);
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        try
        {
            await WaitForPortAsync(port, TimeSpan.FromSeconds(40)).ConfigureAwait(false);
        }
        catch
        {
            await broker.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        return broker;
    }

    /// <summary>Keeps one output line (the stream is still drained for the process's whole life).</summary>
    /// <param name="line">The line, or null at the end of the stream.</param>
    private void Capture(string? line)
    {
        if (line is null)
        {
            return;
        }

        lock (_output)
        {
            _output.AppendLine(line);
        }
    }

    /// <summary>Kills the Broker process tree.</summary>
    /// <returns>A completed task.</returns>
    public ValueTask DisposeAsync()
    {
        if (!_process.HasExited)
        {
            _process.Kill(entireProcessTree: true);
            _process.WaitForExit(5000);
        }

        _process.Dispose();
        return ValueTask.CompletedTask;
    }

    private static readonly object BuildGate = new();
    private static bool _built;

    /// <summary>Builds the Broker project ONCE per test process (the first caller builds under a lock, later callers return at once): with many Broker-starting tests in parallel, repeated concurrent builds of the same folder starved the machine and made starts time out.</summary>
    private static void Build()
    {
        lock (BuildGate)
        {
            if (_built)
            {
                return;
            }

            BuildCore();
            _built = true;
        }
    }

    /// <summary>Runs one 'dotnet build' of the Broker project and fails the test on a timeout or a non-zero exit.</summary>
    private static void BuildCore()
    {
        var startInfo = new ProcessStartInfo("dotnet", $"build \"{ApiProjectDirectory}\" -c Debug --nologo")
        {
            WorkingDirectory = ApiProjectDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("Failed to start 'dotnet build'.");
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(180_000))
        {
            process.Kill(entireProcessTree: true);
            throw new InvalidOperationException("'dotnet build' of the Credential Broker timed out.");
        }

        Task.WaitAll(output, error);
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"Building the Credential Broker failed (exit {process.ExitCode}).");
        }
    }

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

        throw new InvalidOperationException($"The Credential Broker on port {port} did not become reachable within {timeout}.");
    }
}
