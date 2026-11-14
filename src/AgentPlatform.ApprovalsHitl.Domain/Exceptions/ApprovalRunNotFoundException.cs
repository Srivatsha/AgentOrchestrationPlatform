// File: ApprovalRunNotFoundException.cs
// Thrown when a service caller names a run that is not in its single acting tenant. A run of ANOTHER tenant and a run
// that does not exist are deliberately indistinguishable (the same 404), so a service token for tenant A cannot probe
// or write to tenant B's runs (spec section 20: the acting tenant is confirmed against the resource).

namespace AgentPlatform.ApprovalsHitl.Domain.Exceptions;

using AgentPlatform.ApprovalsHitl.Domain.ValueObjects;

/// <summary>The run is missing or belongs to another tenant than the acting one.</summary>
public sealed class ApprovalRunNotFoundException : Exception
{
    /// <summary>Gets the run that could not be resolved in the acting tenant.</summary>
    public RunId RunId { get; }

    /// <summary>Creates the exception.</summary>
    /// <param name="runId">The run that could not be resolved.</param>
    public ApprovalRunNotFoundException(RunId runId)
        : base($"Run {runId} was not found.")
    {
        RunId = runId;
    }
}
