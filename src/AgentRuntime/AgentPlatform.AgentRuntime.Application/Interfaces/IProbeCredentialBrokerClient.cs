// File: IProbeCredentialBrokerClient.cs
// The Runner's port to the Credential Broker's run-less PROBE lease (build-connector-credentials part 3): the credential of one claimed "Test connection".
// A connection test has no run, so it cannot use ICredentialBrokerClient.RequestAsync (which names a run). This port names only the claimed test id; the Broker
// derives the tenant (from the token), the target type and the scope (from the claimed test's connection revision). Implemented by the same HTTP adapter as
// ICredentialBrokerClient, so it shares the Broker-audience token handler (the tenant comes from the ambient ServiceCallScope), the timeout and the breaker.

namespace AgentPlatform.AgentRuntime.Application.Interfaces;

using AgentPlatform.AgentRuntime.Application.Models;

/// <summary>Leases and revokes the credential of one claimed connection test.</summary>
public interface IProbeCredentialBrokerClient
{
    /// <summary>Requests the probe lease of a claimed connection test. Must be called inside a ServiceCallScope for the test's tenant.</summary>
    /// <param name="connectionTestId">The claimed test.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The lease, carrying the credential in a redacted holder.</returns>
    /// <exception cref="AgentPlatform.AgentRuntime.Domain.Exceptions.CredentialCheckoutDeniedException">The Broker denied the request (any reason).</exception>
    Task<ProbeCredentialLease> RequestProbeAsync(Guid connectionTestId, CancellationToken ct);

    /// <summary>Requests the run-less probe lease of a claimed relational job (build-connection-wizard part B, W31): a Test or Introspection job of the relational engine. Must be called inside a ServiceCallScope for the job's tenant.</summary>
    /// <param name="relationalJobId">The claimed job (connectors.RelationalIntrospectionJobs).</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The lease; its ConnectionTestId property carries the job id.</returns>
    /// <exception cref="AgentPlatform.AgentRuntime.Domain.Exceptions.CredentialCheckoutDeniedException">The Broker denied the request (any reason).</exception>
    Task<ProbeCredentialLease> RequestRelationalProbeAsync(Guid relationalJobId, CancellationToken ct);

    /// <summary>Revokes a probe lease by its id. Never throws for a Broker failure (the Broker's reaper and the short TTL are the backstop).</summary>
    /// <param name="leaseId">The lease id.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>A task.</returns>
    Task RevokeProbeAsync(Guid leaseId, CancellationToken ct);
}
