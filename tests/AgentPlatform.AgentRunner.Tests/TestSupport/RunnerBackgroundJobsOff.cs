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
        // build-test-stability: the audit chain is one lock shared by every writer on the test database (this process, its Broker and Worker children, other suites).
        // A writer waits Audit:ChainLockTimeoutMs for it (10 s by default) and a longer wait fails the audited action, which showed up as credential checkouts failing
        // (CONNECT_FAILED / CredentialFailed) under load. 25 s is the most that is useful (the store's SQL command timeout is 30 s). Test processes only; the
        // in-process rigs that build their own configuration set the same key in it.
        Environment.SetEnvironmentVariable("Audit__ChainLockTimeoutMs", "25000");
    }
}
