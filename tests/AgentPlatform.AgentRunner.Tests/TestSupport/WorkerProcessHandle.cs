// File: WorkerProcessHandle.cs
// Starts, hard-kills, and restarts a REAL, separate AgentPlatform.AgentRunner.Worker.exe process -
// this chunk's own Definition of Done requires proving replay against a real host process
// restart, not an in-process simulation. Every redirected stream is drained continuously for the
// process's entire lifetime (BeginOutputReadLine/BeginErrorReadLine) - per this chunk's own
// pre-start review gotcha, found the hard way by build-agent-runtime: an undrained redirected pipe
// fills its OS buffer, the child's next log write blocks forever, and the process goes silently
// unresponsive, indistinguishable from the outside from a slow SQL/network call. This class
// subscribes and drains before ever awaiting anything else on the started process.

namespace AgentPlatform.AgentRunner.Tests.TestSupport;

using System.Diagnostics;

/// <summary>Owns one real, separately-started <c>AgentPlatform.AgentRunner.Worker</c> OS process, restartable under a fresh identity for a replay proof.</summary>
public sealed class WorkerProcessHandle : IAsyncDisposable
{
    private static readonly string WorkerProjectDirectory = Path.GetFullPath(
        Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "AgentRunner", "AgentPlatform.AgentRunner.Worker"));

    private static readonly string WorkerDllPath = Path.Combine(WorkerProjectDirectory, "bin", "Debug", "net8.0", "AgentPlatform.AgentRunner.Worker.dll");

    private readonly string _taskHubName;
    private readonly string _credentialBrokerBaseAddress;
    private readonly string _platformApiBaseAddress;
    private readonly int _workItemLockTimeoutSeconds;
    private readonly List<string> _recentLogLines = new();
    private readonly object _logLock = new();

    private Process? _process;
    private int _instanceNumber;

    /// <summary>The last ~500 log lines this Worker instance has emitted - inspected by a test on an unexpected failure, since the process itself may already be gone by the time an assertion fails.</summary>
    public IReadOnlyList<string> RecentLogLines
    {
        get { lock (_logLock) { return _recentLogLines.ToList(); } }
    }

    /// <summary>Creates a handle for a Worker process that will always be launched against the same test-dedicated task hub/Credential Broker/ApprovalsHitl endpoints.</summary>
    public WorkerProcessHandle(string taskHubName, string credentialBrokerBaseAddress, string platformApiBaseAddress, int workItemLockTimeoutSeconds)
    {
        _taskHubName = taskHubName;
        _credentialBrokerBaseAddress = credentialBrokerBaseAddress;
        _platformApiBaseAddress = platformApiBaseAddress;
        _workItemLockTimeoutSeconds = workItemLockTimeoutSeconds;
    }

    /// <summary>
    /// Ensures the Worker binary exists (building it only if it does not, or when WORKER_FORCE_BUILD is set) -
    /// call once before the first <see cref="StartAsync"/>.
    /// </summary>
    public static void Build()
    {
        // The test project references the Worker project, so the build that produced this test assembly has
        // already built the Worker into WorkerDllPath. A second, nested `dotnet build` from inside a running test
        // adds nothing and can hang when MSBuild nodes left over from an earlier run are still alive, so it only
        // runs when the binary is missing or WORKER_FORCE_BUILD is set.
        if (File.Exists(WorkerDllPath) && Environment.GetEnvironmentVariable("WORKER_FORCE_BUILD") is null)
        {
            return;
        }

        var startInfo = new ProcessStartInfo("dotnet", $"build \"{WorkerProjectDirectory}\" -c Debug --nologo")
        {
            WorkingDirectory = WorkerProjectDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };

        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("Failed to start 'dotnet build' for the Worker.");
        var outputTask = process.StandardOutput.ReadToEndAsync();
        var errorTask = process.StandardError.ReadToEndAsync();
        Task.WaitAll(outputTask, errorTask);
        if (!process.WaitForExit((int)TimeSpan.FromMinutes(3).TotalMilliseconds) || process.ExitCode != 0)
        {
            throw new InvalidOperationException($"Building the Worker failed (exit {process.ExitCode}):\n{outputTask.Result}\n{errorTask.Result}");
        }

        if (!File.Exists(WorkerDllPath))
        {
            throw new InvalidOperationException($"Expected built Worker at {WorkerDllPath} but it does not exist.");
        }
    }

    /// <summary>
    /// Starts (or restarts, under a brand-new OS process identity) the real Worker host process,
    /// pointed at this handle's fixed test infrastructure endpoints via command-line configuration
    /// overrides and <c>DOTNET_ENVIRONMENT=Development</c> (so <c>appsettings.Development.json</c>'s
    /// own local-SQL-Server connection strings and AgentToolkit AllowedHosts localhost/127.0.0.1
    /// entries apply, matching a real developer's own machine).
    /// </summary>
    /// <remarks>
    /// Steps:
    /// 1. Build the ProcessStartInfo with DOTNET_ENVIRONMENT=Development and every config override
    ///    this test run's own dedicated infrastructure needs.
    /// 2. Start the process with both streams redirected.
    /// 3. Subscribe and call BeginOutputReadLine/BeginErrorReadLine BEFORE returning - continuous
    ///    draining for this process's entire lifetime, never a batch read at the end (see this
    ///    file's own header for why an undrained pipe silently hangs the child).
    /// </remarks>
    public Task StartAsync()
    {
        var arguments = string.Join(' ', new[]
        {
            $"\"{WorkerDllPath}\"",
            $"--DurableTask:TaskHubName={_taskHubName}",
            $"--DurableTask:SchemaName={SqlTestSupport.DtfSchemaFor(_taskHubName)}",
            $"--DurableTask:WorkItemLockTimeoutSeconds={_workItemLockTimeoutSeconds}",
            $"--CredentialBrokerBaseAddress={_credentialBrokerBaseAddress}",
            $"--PlatformApi:BaseAddress={_platformApiBaseAddress}",
            // The real OutboundUrlAllowlistPolicy rejects loopback/private targets unconditionally
            // regardless of this allowlist (see Infrastructure/ToolkitActionNodeExecutorRealIntegrationTests.cs's
            // own header) - "api.github.com" is this test run's real, public "toolkit.http" target.
            "--AgentToolkit:AllowedHosts:0=api.github.com",
        });

        var startInfo = new ProcessStartInfo("dotnet", arguments)
        {
            WorkingDirectory = WorkerProjectDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        startInfo.Environment["DOTNET_ENVIRONMENT"] = "Development";
        // appsettings.Development.json names the shared development database for both connection strings; the environment
        // variables (read after the appsettings files) point the Worker at this run's test database, where the test's
        // own DTF schema lives.
        // The per-run generated service signing key (nothing is committed): handed to the child by environment variable so
        // it never appears on a command line, and so the Worker's Development key generation is not triggered.
        startInfo.Environment["ServiceAuth__PrivateKeyPem"] = ServiceTestKeys.GeneratedPrivatePem;
        startInfo.Environment["ConnectionStrings__AgentRunner"] = TestDatabase.ConnectionString("Connect Timeout=60;");
        startInfo.Environment["ConnectionStrings__Tenancy"] = TestDatabase.ConnectionString("Connect Timeout=60;");

        var instanceNumber = Interlocked.Increment(ref _instanceNumber);

        _process = Process.Start(startInfo) ?? throw new InvalidOperationException("Failed to start the Agent Runner Worker process.");

        // NOTE: lines are tagged with their originating instance number, and history is never
        // cleared across a restart within the same handle - a hard Kill() can leave a few
        // already-buffered OS pipe lines to be delivered asynchronously even after the process is
        // gone, which would otherwise land confusingly inside what looks like the NEXT instance's
        // own fresh log window.
        _process.OutputDataReceived += (_, e) => RecordLine(instanceNumber, e.Data);
        _process.ErrorDataReceived += (_, e) => RecordLine(instanceNumber, e.Data);
        _process.BeginOutputReadLine();
        _process.BeginErrorReadLine();

        return Task.CompletedTask;
    }

    /// <summary>Records one drained log line, tagged with its originating instance number, capping the retained history so a long-running replay test's memory footprint stays bounded.</summary>
    private void RecordLine(int instanceNumber, string? line)
    {
        if (line is null)
        {
            return;
        }

        lock (_logLock)
        {
            _recentLogLines.Add($"[instance {instanceNumber}] {line}");
            if (_recentLogLines.Count > 2000)
            {
                _recentLogLines.RemoveAt(0);
            }
        }
    }

    /// <summary>
    /// Hard-kills the entire process tree immediately - never a graceful shutdown - simulating an
    /// unexpected crash mid-orchestration exactly as this chunk's Definition of Done requires.
    /// </summary>
    public void HardKill()
    {
        if (_process is { HasExited: false })
        {
            _process.Kill(entireProcessTree: true);
            _process.WaitForExit(10_000);
        }
    }

    /// <summary>Waits until the CURRENT instance's own listening/ready signal (its DTF worker-started log line, tagged with this instance's own number) appears, or throws on timeout - never satisfied by a still-buffered line from a prior, already-killed instance (see this file's own header).</summary>
    public async Task WaitUntilReadyAsync(TimeSpan timeout)
    {
        // Bound raised to the loaded-machine floor: process start-up (runtime load, DI, SQL connect) took over 30 s while other suites ran.
        timeout = LoadedMachine.Bound(timeout);
        var readyTag = $"[instance {Volatile.Read(ref _instanceNumber)}] ";
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (RecentLogLines.Any(l => l.StartsWith(readyTag, StringComparison.Ordinal) && l.Contains("Starting Agent Runner's Durable Task Framework TaskHubWorker", StringComparison.Ordinal)))
            {
                return;
            }

            await Task.Delay(200).ConfigureAwait(false);
        }

        throw new InvalidOperationException($"Worker process did not report ready within {timeout}. Recent log lines:\n{string.Join('\n', RecentLogLines)}");
    }

    /// <summary>Stops (if still running) and disposes this handle's process - never left dangling across test runs.</summary>
    public ValueTask DisposeAsync()
    {
        if (_process is { HasExited: false })
        {
            _process.Kill(entireProcessTree: true);
            _process.WaitForExit(5000);
        }

        _process?.Dispose();
        // Drop this test's private queue schema now the only worker on it is gone.
        return new ValueTask(SqlTestSupport.DropDtfSchemaAsync(SqlTestSupport.DtfSchemaFor(_taskHubName)));
    }
}
