// File: QueryTestAudit.cs
// The Platform API's use of the shared platform audit for QUERY TEST requests (build-project-connections-b SE-B09, slice B3a). It writes connectors.query.test-requested: Granted when the request was
// accepted (REQUIRED, written BEFORE the job row exists: a failed write throws and nothing is inserted), Denied with a fixed reason code for 400 QUERY_INVALID and its siblings, 404, 409 and 429.
// Attributes: connectionId, revisionId (the ACTIVE revision the job names, when resolved), jobId (pre-generated), queryTextSha256 (the hash of the text: the forensic pointer into the retained
// payload), parameterCount and sampleValueCount. NEVER the SQL text, a parameter value, a sample value, a row, a server, a database or a login. The caller context (who, from where) is the AMBIENT
// one of the HTTP request. The event type is registered by ConnectionWizardAuditEventTypes.

using AgentPlatform.AgentCatalog.Application.Connectors.Data;
using AgentPlatform.Audit.Application;
using AgentPlatform.Audit.Domain;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.PlatformApi;

/// <summary>Writes query test request events through the shared audit writer.</summary>
public sealed class QueryTestAuditAdapter : IQueryTestAudit
{
    private readonly IAuditWriter _writer;
    private readonly IAuditCallerContextAccessor _context;
    private readonly ILogger<QueryTestAuditAdapter> _logger;

    /// <summary>Creates the adapter.</summary>
    /// <param name="writer">The shared audit writer.</param>
    /// <param name="context">The ambient caller context (the HTTP request's).</param>
    /// <param name="logger">Logs a failed best-effort write (event type and exception type only).</param>
    public QueryTestAuditAdapter(IAuditWriter writer, IAuditCallerContextAccessor context, ILogger<QueryTestAuditAdapter> logger)
    {
        _writer = writer;
        _context = context;
        _logger = logger;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Build connectors.query.test-requested: Granted when accepted, Denied with the reason code otherwise; attributes connectionId, jobId, counts, and (when known) revisionId and the text hash.
    /// 2. Append with the ambient caller context. Required: let a failure propagate (the caller inserts nothing). Not required: log the exception type at Error and return.
    /// </remarks>
    public async Task RecordAsync(QueryTestAuditEvent auditEvent, bool required, CancellationToken cancellationToken)
    {
        var attributes = new Dictionary<string, object?>
        {
            ["connectionId"] = auditEvent.ConnectionId,
            ["jobId"] = auditEvent.JobId,
            ["parameterCount"] = auditEvent.ParameterCount,
            ["sampleValueCount"] = auditEvent.SampleValueCount,
        };
        if (auditEvent.RevisionId is { } revisionId)
        {
            attributes["revisionId"] = revisionId;
        }

        if (auditEvent.QueryTextSha256 is { } sha)
        {
            attributes["queryTextSha256"] = sha;
        }

        var record = new AuditEvent
        {
            Category = ConnectionWizardAuditEventTypes.ConnectorsCategory,
            EventType = ConnectionWizardAuditEventTypes.QueryTestRequested,
            Outcome = auditEvent.RefusalCode is null ? AuditOutcome.Granted : AuditOutcome.Denied,
            ReasonCode = auditEvent.RefusalCode,
            TenantId = auditEvent.TenantId,
            Caller = _context.Current,
            Attributes = attributes,
        };
        try
        {
            await _writer.AppendAsync(record, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (!required && ex is not OperationCanceledException)
        {
            _logger.LogError("The query test request audit event could not be written ({FailureType}); the refusal stands.", ex.GetType().Name);
        }
    }
}
