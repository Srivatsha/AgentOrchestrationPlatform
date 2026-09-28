// File: RunNotFoundException.cs
// Thrown by IWorkflowRunService.GetRunAsync (component-technical-specification.md §3) when no
// run with the given id exists for the calling tenant. Deliberately the SAME exception whether
// the run genuinely doesn't exist or exists under a different tenant - never leaking cross-tenant
// existence information to the caller (OWASP A01: a 404 either way, not a 404-vs-403 that would
// let a caller enumerate other tenants' run ids).

namespace AgentPlatform.WebApiGateway.Domain.Exceptions;

/// <summary>Thrown when a requested run does not exist for the calling tenant.</summary>
public sealed class RunNotFoundException : Exception
{
    /// <summary>The run id that could not be found, for logging - never included in the HTTP
    /// response body verbatim beyond what the caller already supplied.</summary>
    public string RunId { get; }

    /// <summary>
    /// Creates the exception for the given run id.
    /// </summary>
    /// <param name="runId">The run id that was requested but not found (or not visible to this tenant).</param>
    public RunNotFoundException(string runId)
        : base($"Run '{runId}' was not found.")
    {
        RunId = runId;
    }
}
