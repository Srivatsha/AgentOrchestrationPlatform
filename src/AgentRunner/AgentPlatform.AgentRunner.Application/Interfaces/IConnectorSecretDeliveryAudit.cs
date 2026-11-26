// File: IConnectorSecretDeliveryAudit.cs
// The Runner's port to the shared platform audit for ONE event: a connector credential was (or was not) delivered to a connector call
// (build-connector-credentials part 1b; part 2 calls it at the delivery point). The Application layer knows nothing of the audit component; Infrastructure
// implements this over IAuditWriter and attributes the event to the Runner's service client acting for the run's tenant.
//
// HOW TO CALL IT (part 2): after the lease is obtained and the secret has been applied to (or refused for) the outgoing request, and BEFORE the response of
// the connector call is used, call RecordAsync once per delivery with required = true when a failed audit write must stop the delivery (the recommended
// setting: no secret reaches a connector without a record), or false to log and continue. The entry carries NO value of any kind: ids, names and the
// placement only. The secret never enters an event, an attribute or a log line.

namespace AgentPlatform.AgentRunner.Application.Interfaces;

/// <summary>The facts of one secret delivery. No credential value.</summary>
/// <param name="TenantId">The run's tenant.</param>
/// <param name="RunId">The run; null for a connection test (a probe has no run: see <paramref name="ConnectionTestId"/>).</param>
/// <param name="NodeId">The workflow node making the connector call.</param>
/// <param name="ConnectorId">The tool or connector id (a label, never a URL with credentials).</param>
/// <param name="TargetSystem">The system the call targets (a host-free label such as the connector id or the target type).</param>
/// <param name="ScopeName">The tenant-bound credential scope name that was leased.</param>
/// <param name="LeaseId">The Broker's lease id, when a lease was obtained.</param>
/// <param name="Delivered">True when the credential was applied to the outgoing request; false when delivery failed or was refused.</param>
/// <param name="ReasonCode">A fixed machine-readable reason for a failed delivery (for example LeaseDenied, PlacementFailed); null when delivered.</param>
/// <param name="Placement">Where the credential was applied: header, query or basic. Null when unknown.</param>
/// <param name="HostPolicy">build-connection-wizard: Bound (the credential goes to the connection's own destination), Unbound (a scope no connection references), or the refusal code such as DestinationMismatch</param>
/// <param name="Host">build-connection-wizard: the normalised destination (host and port) the decision was made for, never a URL, path or query; null when none.</param>
/// <param name="ConnectionTestId">The claimed connection test whose probe the credential was delivered to (build-connector-credentials part 3); null for a run's call. Recorded as an attribute.</param>
/// <param name="LinkId">build-project-connections SE-P12: the project link whose login was issued (then <paramref name="ScopeName"/> is the ISSUED pair's scope name); null when no link decided the lease. Recorded as the linkId attribute.</param>
/// <param name="LinkRevisionId">The Approved link revision the issued pair came from; recorded as the linkRevisionId attribute.</param>
public sealed record ConnectorSecretDelivery(
    Guid TenantId,
    Guid? RunId,
    string NodeId,
    string ConnectorId,
    string TargetSystem,
    string ScopeName,
    Guid? LeaseId,
    bool Delivered,
    string? ReasonCode = null,
    string? Placement = null,
    Guid? ConnectionTestId = null,
    string? HostPolicy = null,
    string? Host = null,
    Guid? LinkId = null,
    Guid? LinkRevisionId = null);

/// <summary>Records secret deliveries in the platform audit.</summary>
public interface IConnectorSecretDeliveryAudit
{
    /// <summary>Records one delivery.</summary>
    /// <param name="delivery">The facts (no value).</param>
    /// <param name="required">True: a failed write throws, so the caller can refuse the delivery. False: a failed write is logged and swallowed.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>A task that completes when the row is durably written.</returns>
    /// <exception cref="Exception">When <paramref name="required"/> is true and the write failed.</exception>
    Task RecordAsync(ConnectorSecretDelivery delivery, bool required, CancellationToken cancellationToken = default);
}
