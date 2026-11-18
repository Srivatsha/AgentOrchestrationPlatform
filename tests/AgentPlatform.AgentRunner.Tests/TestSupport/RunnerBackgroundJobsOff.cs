// File: RunnerBackgroundJobsOff.cs
// Several Runner tests start REAL Runner Worker processes against the shared test database. Since build-connector-framework the Worker also runs two
// shared-table jobs: the test-connection worker (claims ANY Pending connection test) and the artifact purge. A spawned Worker would claim the Pending
// rows that ConnectionTestAndPurgeTests creates and probe them with its own (different) egress configuration, making those tests depend on timing.
// This module initializer switches both jobs off for every process this test run starts (child processes inherit the environment); the tests that
// exercise the jobs build their hosted services explicitly and do not read these switches.

using System.Runtime.CompilerServices;

namespace AgentPlatform.AgentRunner.Tests.TestSupport;

/// <summary>Disables the test-connection worker and the artifact purge in spawned Worker processes.</summary>
internal static class RunnerBackgroundJobsOff
{
    /// <summary>Sets <c>ConnectionTests__WorkerEnabled=false</c> and <c>Artifacts__PurgeEnabled=false</c> for this test process and its children.</summary>
    [ModuleInitializer]
    internal static void Initialize()
    {
        Environment.SetEnvironmentVariable("ConnectionTests__WorkerEnabled", "false");
        Environment.SetEnvironmentVariable("Artifacts__PurgeEnabled", "false");
    }
}
