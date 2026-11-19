// File: IProbeIntakeReader.cs
// The Broker's read port for email intake leases (build-email-intake EI-C05, EI-C03): the cycle (intake.IntakeCycles -> intake.Intakes -> connection -> ACTIVE revision ->
// mailbox details) or the mailbox Test/Discover job (intake.MailboxJobs -> its revision -> mailbox details), read by the Broker itself so the tenant, scope and destination
// host never come from the request.

namespace AgentPlatform.CredentialBroker.Application.Interfaces;

using AgentPlatform.CredentialBroker.Application.Models;

/// <summary>Reads intake cycles and mailbox jobs for the probe lease.</summary>
public interface IProbeIntakeReader
{
    /// <summary>Reads a cycle with its intake, connection, Active revision and details.</summary>
    /// <param name="cycleId">The cycle.</param>
    /// <returns>The snapshot, or null.</returns>
    Task<ProbeIntakeSnapshot?> FindCycleAsync(Guid cycleId);

    /// <summary>Reads a mailbox job with its revision and details.</summary>
    /// <param name="jobId">The job.</param>
    /// <returns>The snapshot, or null.</returns>
    Task<ProbeIntakeSnapshot?> FindMailboxJobAsync(Guid jobId);
}
