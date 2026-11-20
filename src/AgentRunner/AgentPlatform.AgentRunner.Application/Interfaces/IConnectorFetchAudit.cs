// File: IConnectorFetchAudit.cs
// The Runner's port to the shared platform audit for ONE event: the Runner finished an outbound fetch made for the connection wizard, a SAMPLE REQUEST or an IMPORT BY URL
// (build-connection-wizard, connection-wizard.md sections 5.4 and 7; event type runner.connector.fetch-completed). The Application layer knows nothing of the audit
// component; Infrastructure implements this over IAuditWriter, attributing the event to the Runner's service client acting for the job's tenant.
// The record carries ids, the HOST only (never a path, query or URL), a fixed result code, the number of bytes read and whether a credential was attached. No value of any kind.

namespace AgentPlatform.AgentRunner.Application.Interfaces;

/// <summary>The facts of one finished wizard fetch. No URL path or query, no credential value.</summary>
/// <param name="TenantId">The job's tenant.</param>
/// <param name="Kind">SampleRequest or ImportByUrl.</param>
/// <param name="JobId">The connection test row (sample request) or the spec import job.</param>
/// <param name="Host">Host and port only (normalised), or null when the target never parsed.</param>
/// <param name="ResultCode">The fixed result code (OK, HTTP_STATUS, REDIRECT_NOT_FOLLOWED, IMPORT_TOO_LARGE, IMPORT_CONTENT_TYPE, IMPORT_URL_SIGNED, HOST_NOT_ALLOWED, PRIVATE_ADDRESS, ...).</param>
/// <param name="BytesRead">Body bytes read (bounded by the fetch's own cap).</param>
/// <param name="CredentialUsed">True when a credential was attached to the request (never true for an import).</param>
public sealed record ConnectorFetchCompleted(Guid TenantId, string Kind, Guid JobId, string? Host, string ResultCode, int BytesRead, bool CredentialUsed);

/// <summary>Records finished wizard fetches in the platform audit.</summary>
public interface IConnectorFetchAudit
{
    /// <summary>Records one finished fetch (best effort: a failed write is logged, never fails the job).</summary>
    /// <param name="fetch">The facts.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>A task that completes when the write was attempted.</returns>
    Task RecordAsync(ConnectorFetchCompleted fetch, CancellationToken cancellationToken = default);
}
