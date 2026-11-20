// File: ConnectorFetchAudit.cs
// IConnectorFetchAudit over the shared platform audit writer (build-connection-wizard, event runner.connector.fetch-completed, category connectors). Typed columns: TenantId, Outcome
// (Granted for a fetch that returned a document or a response, Error otherwise) and ReasonCode (the fixed result code); attributes: kind, jobId, host (host and port, screened by the
// audit secret guard), bytesRead, credentialUsed. The caller is the Runner's service client acting for the tenant, built explicitly because a worker has no HTTP request.
// Never a URL path or query, never a credential value.

namespace AgentPlatform.AgentRunner.Infrastructure.ExternalServices;

using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.Audit.Application;
using AgentPlatform.Audit.Domain;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

/// <summary>Writes wizard fetch events through the shared audit writer.</summary>
public sealed class ConnectorFetchAudit : IConnectorFetchAudit
{
    /// <summary>The event type.</summary>
    public const string EventType = "runner.connector.fetch-completed";

    private readonly IAuditWriter _writer;
    private readonly AuditCallerContextBuilder _contexts;
    private readonly string _clientId;
    private readonly AuditEventTypeCatalog _catalog;
    private readonly ILogger<ConnectorFetchAudit> _logger;

    /// <summary>Creates the helper.</summary>
    /// <param name="writer">The shared audit writer.</param>
    /// <param name="contexts">Builds the explicit caller context (no HTTP request exists in the worker).</param>
    /// <param name="serviceAuth">The Runner's service-auth settings (the registered client id).</param>
    /// <param name="catalog">The audit event catalog, whose secret guard screens the host text.</param>
    /// <param name="logger">Logs a failed write (event type and exception type only).</param>
    public ConnectorFetchAudit(IAuditWriter writer, AuditCallerContextBuilder contexts, IOptions<ServiceAuthOptions> serviceAuth, AuditEventTypeCatalog catalog, ILogger<ConnectorFetchAudit> logger)
    {
        _writer = writer;
        _contexts = contexts;
        _clientId = serviceAuth.Value.ClientId;
        _catalog = catalog;
        _logger = logger;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Build the explicit caller context: the Runner's service client for the job's tenant, correlated by the job id.
    /// 2. Map the fetch to the event: Granted for an OK result, Error with the reason code otherwise, ids and counts as attributes (a host the secret guard flags becomes a fixed marker).
    /// 3. Append; a failed write is logged by exception type and swallowed (the fetch's own result stands).
    /// </remarks>
    public async Task RecordAsync(ConnectorFetchCompleted fetch, CancellationToken cancellationToken = default)
    {
        var attributes = new Dictionary<string, object?>
        {
            ["kind"] = fetch.Kind,
            ["jobId"] = fetch.JobId,
            ["bytesRead"] = fetch.BytesRead,
            ["credentialUsed"] = fetch.CredentialUsed,
        };
        if (fetch.Host is { } host)
        {
            attributes["host"] = _catalog.Guard.FindMatch(host) is not null ? "[withheld: secret-shaped]" : host;
        }

        var ok = string.Equals(fetch.ResultCode, "OK", StringComparison.Ordinal);
        var auditEvent = new AuditEvent
        {
            Category = RunnerAuditEventTypes.ConnectorsCategory,
            EventType = EventType,
            Outcome = ok ? AuditOutcome.Granted : AuditOutcome.Error,
            ReasonCode = ok ? null : fetch.ResultCode,
            TenantId = fetch.TenantId,
            Caller = _contexts.ForService(_clientId, fetch.TenantId, fetch.JobId.ToString("D")),
            Attributes = attributes,
        };

        try
        {
            await _writer.AppendAsync(auditEvent, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError("The fetch audit event could not be written ({FailureType}); the result stands.", ex.GetType().Name);
        }
    }
}
