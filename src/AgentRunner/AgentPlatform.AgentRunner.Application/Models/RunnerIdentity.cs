// File: RunnerIdentity.cs
// Who this Runner process is, as shown on a run's details (build-run-origin): a stable Runner ID that survives
// restarts, the machine name and the OS account the process runs as. Names only; never a password, token or key.

namespace AgentPlatform.AgentRunner.Application.Models;

/// <summary>The identity of one Runner process.</summary>
/// <param name="RunnerId">The stable Runner ID (configuration, or generated once and persisted).</param>
/// <param name="MachineName">The machine the process runs on.</param>
/// <param name="RunAsAccount">The OS account the process runs as, as DOMAIN\user.</param>
public sealed record RunnerIdentity(string RunnerId, string MachineName, string RunAsAccount);
