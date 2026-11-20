// File: RelationalWizardAudit.cs
// The Platform API's use of the shared platform audit for the relational (SQL Server) wizard's Test and Discover job requests (build-connection-wizard part B; connection-wizard.md section 7,
// control W40). It writes the existing event connectors.discovery.requested with kind Test or Introspection, the connection id and the pre-generated job id: Granted when the request was
// accepted, Denied with a fixed code when it was refused. NEVER a server, database, login, SQL text or address (the Platform API holds none of them in the request: the job row carries ids only).
// The caller context is the AMBIENT one of the HTTP request. A Granted write is REQUIRED by the caller (a failure propagates and nothing is inserted); a Denied write is best effort.

using AgentPlatform.AgentCatalog.Application.Connectors.Wizard;
using AgentPlatform.Audit.Application;
using AgentPlatform.Audit.Domain;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.PlatformApi;

/// <summary>Writes relational job request events through the shared audit writer.</summary>
public sealed class RelationalWizardAuditAdapter : IRelationalWizardAudit
{
    private readonly IAuditWriter _writer;
    private readonly IAuditCallerContextAccessor _context;
    private readonly ILogger<RelationalWizardAuditAdapter> _logger;

    /// <summary>Creates the adapter.</summary>
    /// <param name="writer">The shared audit writer.</param>
    /// <param name="context">The ambient caller context (the HTTP request's).</param>
    /// <param name="logger">Logs a failed best-effort write (event type and exception type only).</param>
    public RelationalWizardAuditAdapter(IAuditWriter writer, IAuditCallerContextAccessor context, ILogger<RelationalWizardAuditAdapter> logger)
    {
        _writer = writer;
        _context = context;
        _logger = logger;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Build connectors.discovery.requested: Granted when accepted, Denied with the reason code otherwise; attributes kind, connectionId, jobId (no host: the Platform API names none).
    /// 2. Append with the ambient caller context. Required: let a failure propagate. Not required: log the exception type at Error and return.
    /// </remarks>
    public async Task RecordJobRequestAsync(Guid tenantId, Guid userId, Guid connectionId, Guid jobId, string kind, string? refusalCode, bool required, CancellationToken cancellationToken)
    {
        var record = new AuditEvent
        {
            Category = ConnectionWizardAuditEventTypes.ConnectorsCategory,
            EventType = ConnectionWizardAuditEventTypes.DiscoveryRequested,
            Outcome = refusalCode is null ? AuditOutcome.Granted : AuditOutcome.Denied,
            ReasonCode = refusalCode,
            TenantId = tenantId,
            Caller = _context.Current,
            Attributes = new Dictionary<string, object?> { ["kind"] = kind, ["connectionId"] = connectionId, ["jobId"] = jobId },
        };
        try
        {
            await _writer.AppendAsync(record, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (!required && ex is not OperationCanceledException)
        {
            _logger.LogError("The relational job request audit event could not be written ({FailureType}); the refusal stands.", ex.GetType().Name);
        }
    }
}
