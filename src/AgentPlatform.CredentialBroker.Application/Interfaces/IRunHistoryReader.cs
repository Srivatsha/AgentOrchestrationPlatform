// File: IRunHistoryReader.cs
// A read port over the real execution.RunHistory table - owned and written by other
// components (Workflow Registry / Runner-Executor), read-only here. Kept as its own narrow
// interface (ISP) so PolicyEvaluatorService depends on exactly the one query it needs, and so
// a fake implementation for unit tests never has to stand up a real DbContext.

namespace AgentPlatform.CredentialBroker.Application.Interfaces;

using AgentPlatform.CredentialBroker.Application.Models;
using AgentPlatform.CredentialBroker.Domain.ValueObjects;

/// <summary>Read-only access to <c>execution.RunHistory</c>, for the policy evaluator's first check.</summary>
public interface IRunHistoryReader
{
    /// <summary>
    /// Looks up the current state of a run by id.
    /// </summary>
    /// <param name="runId">The run to look up.</param>
    /// <returns>
    /// A <see cref="RunSnapshot"/> reflecting the real row, or <see langword="null"/> if no
    /// row exists for this id - callers must treat a missing run exactly like a non-Running
    /// one (fail closed), never as "trust the caller instead."
    /// </returns>
    Task<RunSnapshot?> GetRunSnapshotAsync(RunId runId);
}
