// File: LoggingRelationalUsageRecorder.cs
// The local IRelationalUsageRecorder (owner scope item 2; threat model R47, section 10): until the shared IAuditWriter exists it writes each record as a
// structured log event through ILogger (NLog behind it in the hosts), event name = the audit action, fields = the record's ids, counts and codes.
// It cannot leak a value because RelationalUsageRecord has no field that can hold one (no parameter value, E7; no result value, SQL text, connection
// string, login or driver message). When build-platform-audit lands, this class forwards to the shared writer with the same names and fields.

using AgentPlatform.RelationalEngine.Application.Usage;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.RelationalEngine.Infrastructure.Usage;

/// <summary>Writes usage and audit records as structured log events.</summary>
public sealed class LoggingRelationalUsageRecorder : IRelationalUsageRecorder
{
    private readonly ILogger<LoggingRelationalUsageRecorder> _logger;

    /// <summary>Creates the recorder.</summary>
    /// <param name="logger">Logger (NLog behind ILogger).</param>
    public LoggingRelationalUsageRecorder(ILogger<LoggingRelationalUsageRecorder> logger) => _logger = logger;

    /// <inheritdoc/>
    /// <remarks>Writes one Information event named by the action; a refusal or failure outcome is logged at Warning. Never writes a value.</remarks>
    public Task RecordAsync(RelationalUsageRecord record, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(record);
        var level = string.Equals(record.Outcome, "OK", StringComparison.Ordinal) ? LogLevel.Information : LogLevel.Warning;
        _logger.Log(
            level, new EventId(0, record.Action),
            "{Action} tenantId={TenantId} projectId={ProjectId} runId={RunId} nodeKey={NodeKey} attempt={ActivityAttempt} userId={UserId} definitionVersionId={DefinitionVersionId} "
            + "operationKey={OperationKey} operationKind={OperationKind} toolVersionId={ToolVersionId} connectionId={ConnectionId} revisionId={RevisionId} rowCount={RowCount} "
            + "truncated={Truncated} truncatedBy={TruncatedBy} bytes={Bytes} durationMs={DurationMs} artifactId={ArtifactId} outcome={Outcome}",
            record.Action, record.TenantId, record.ProjectId, record.RunId, record.NodeKey, record.ActivityAttempt, record.UserId, record.DefinitionVersionId, record.OperationKey,
            record.OperationKind, record.ToolVersionId, record.ConnectionId, record.RevisionId, record.RowCount, record.Truncated, record.TruncatedBy, record.Bytes, record.DurationMs,
            record.ArtifactId, record.Outcome);
        return Task.CompletedTask;
    }
}
