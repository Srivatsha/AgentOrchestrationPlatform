// File: IConnectorTestAudit.cs
// The Platform API's port to the shared platform audit for ONE event: a connection test (or test request) was requested, or refused (build-connection-wizard W14; event type
// connectors.test.requested, category connectors; threat model connection-wizard.md section 7). The Application layer knows nothing of the audit component: the host implements this
// over IAuditWriter, capturing the ambient caller context of the HTTP request. The record holds ids and fixed codes only: never the path, a query, a host, a secret or a token.

namespace AgentPlatform.AgentCatalog.Application.Connectors;

/// <summary>The facts of one test request.</summary>
/// <param name="Granted">True when the request was accepted (Outcome Granted); false for a refusal (Outcome Denied).</param>
/// <param name="ReasonCode">The refusal code (TEST_PATH_INVALID, TEST_METHOD_NOT_ALLOWED, TEST_KIND_INVALID, TEST_RATE_LIMITED, TEST_ALREADY_OPEN); null when granted.</param>
/// <param name="TenantId">The caller's tenant.</param>
/// <param name="ConnectionId">The connection.</param>
/// <param name="RevisionId">The revision tested (the resolved one when granted; the one named when refused, if any).</param>
/// <param name="TestId">The test row, when one was inserted.</param>
/// <param name="Kind">The requested kind (fixed vocabulary; free text from a refused request is replaced by the writer's marker).</param>
/// <param name="RevisionState">Draft or Active, when known.</param>
/// <param name="ExpectedCredentialMode">The advisory answer to "will the credential be used": Used, HostNotAllowed (the destination is not the revision's own, or the Draft is not submitted), NoScope or Unknown (the retired NoAllowedHosts is no longer produced).</param>
public sealed record ConnectorTestAuditEvent(
    bool Granted, string? ReasonCode, Guid TenantId, Guid ConnectionId, Guid? RevisionId, Guid? TestId, string Kind, string? RevisionState, string? ExpectedCredentialMode);

/// <summary>Writes the audit record of a test request.</summary>
public interface IConnectorTestAudit
{
    /// <summary>Records one test request.</summary>
    /// <param name="auditEvent">The facts.</param>
    /// <param name="required">True: a failed write throws, so the caller applies nothing. False: a failed write is logged and swallowed.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>A task that completes when the record is durable.</returns>
    Task RecordAsync(ConnectorTestAuditEvent auditEvent, bool required, CancellationToken cancellationToken);
}
