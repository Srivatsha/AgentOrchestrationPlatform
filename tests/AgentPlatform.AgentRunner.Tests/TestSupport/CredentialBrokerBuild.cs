// File: CredentialBrokerBuild.cs
// Builds the Credential Broker Api project for the test Brokers (CredentialBrokerProcessFixture and SecretServingBrokerProcess), exactly once per
// test process and one process at a time per machine and source folder. Before build-test-stability each of the two Broker helpers kept its own
// lock (or none), so a fixture and a per-test Broker could run `dotnet build` of the same folder at the same moment, and two test runs (or a test
// run and an agent's build) could do the same: the loser failed on a locked obj or bin file. A named mutex, derived from the project folder, makes
// the build exclusive across processes; the in-process flag makes every later caller return at once.

namespace AgentPlatform.AgentRunner.Tests.TestSupport;

using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

/// <summary>Serialises and de-duplicates the build of the Credential Broker Api project used by the test Brokers.</summary>
internal static class CredentialBrokerBuild
{
    private static readonly object Gate = new();
    private static bool _built;

    /// <summary>The Broker Api project folder (shared by every test Broker helper).</summary>
    internal static readonly string ApiProjectDirectory = Path.GetFullPath(
        Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "CredentialBroker", "AgentPlatform.CredentialBroker.Api"));

    /// <summary>The built Broker dll the helpers start.</summary>
    internal static string DllPath => Path.Combine(ApiProjectDirectory, "bin", "Debug", "net8.0", "AgentPlatform.CredentialBroker.Api.dll");

    /// <summary>Makes sure the Broker has been built by this process, building it under a cross-process lock when it has not.</summary>
    /// <remarks>
    /// Steps:
    /// 1. Take the in-process lock; return at once if this process already built it.
    /// 2. Take a named mutex derived from the project folder, so another test run on this machine building the same folder waits its turn.
    ///    A mutex abandoned by a killed process is treated as acquired.
    /// 3. Run `dotnet build` (an up-to-date build is quick), failing on a timeout or non-zero exit; release the mutex.
    /// </remarks>
    internal static void EnsureBuilt()
    {
        lock (Gate)
        {
            if (_built)
            {
                return;
            }

            var name = "AgentPlatform.CredentialBrokerBuild." + Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(ApiProjectDirectory.ToLowerInvariant())))[..16];
            using var mutex = new Mutex(false, name);
            try
            {
                mutex.WaitOne(TimeSpan.FromMinutes(5));
            }
            catch (AbandonedMutexException)
            {
                // The previous holder died mid-build; the build below is incremental and repairs whatever it left.
            }

            try
            {
                BuildCore();
                _built = true;
            }
            finally
            {
                try
                {
                    mutex.ReleaseMutex();
                }
                catch (ApplicationException)
                {
                    // Not owned (the wait timed out); nothing to release.
                }
            }
        }
    }

    /// <summary>Sends the freshly started Broker one throwaway request, so the first real credential call of a test does not pay the cold start.</summary>
    /// <param name="baseAddress">The Broker's base address.</param>
    /// <remarks>
    /// The Runner's Broker client has a fixed 15 second timeout (a production resilience policy). A Broker that has only just opened its port
    /// still has to load the ASP.NET pipeline, JWT validation and request binding on its first request, and on a loaded machine that alone could take
    /// longer, which showed up as CONNECT_FAILED / CredentialFailed in the credentialed-test classes. Steps: post an empty, unauthenticated body to
    /// /credentials (answered 401, nothing is created or audited as a credential request); any HTTP answer counts as warm; up to three tries of
    /// 30 s; a failure here is ignored, the real call will report its own error.
    /// </remarks>
    internal static async Task WarmUpAsync(string baseAddress)
    {
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                using var content = new StringContent("{}", Encoding.UTF8, "application/json");
                using var response = await client.PostAsync(baseAddress + "/credentials", content).ConfigureAwait(false);
                return;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                // Not answering yet; try again.
            }
        }
    }

    /// <summary>Runs one `dotnet build` of the Broker project, failing on a timeout or a non-zero exit.</summary>
    private static void BuildCore()
    {
        var startInfo = new ProcessStartInfo("dotnet", $"build \"{ApiProjectDirectory}\" -c Debug --nologo")
        {
            WorkingDirectory = ApiProjectDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("Failed to start 'dotnet build' of the Credential Broker.");
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(240_000))
        {
            process.Kill(entireProcessTree: true);
            throw new InvalidOperationException("'dotnet build' of the Credential Broker timed out.");
        }

        Task.WaitAll(output, error);
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"Building the Credential Broker failed (exit {process.ExitCode}):\n{output.Result}\n{error.Result}");
        }

        if (!File.Exists(DllPath))
        {
            throw new InvalidOperationException($"Expected built Credential Broker Api at {DllPath} but it does not exist.");
        }
    }
}
