// File: LoggingBrowserSessionAudit.cs
// The default IBrowserSessionAudit of this part: the lifecycle facts as operational log lines through ILogger (NLog), ids and counts only (BE-C26). It is NOT the platform
// audit trail (CLAUDE.md: NLog is operational telemetry); part 2 replaces it with the IAuditWriter implementation (BE-C56). It never logs a URL, selector, text, scope name or a
// handle beyond its first 8 characters.

using AgentPlatform.BrowserEngine.Application.Sessions;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.BrowserEngine.Infrastructure.Sessions;

/// <summary>Logs session opens and closes.</summary>
public sealed class LoggingBrowserSessionAudit : IBrowserSessionAudit
{
    private readonly ILogger<LoggingBrowserSessionAudit> _logger;

    /// <summary>Creates the logging audit.</summary>
    /// <param name="logger">The logger.</param>
    public LoggingBrowserSessionAudit(ILogger<LoggingBrowserSessionAudit> logger) => _logger = logger;

    /// <inheritdoc/>
    public Task OpenedAsync(BrowserSessionOpened record, CancellationToken cancellationToken)
    {
        _logger.LogInformation(
            "Browser session {Session} opened for run {RunId} node {NodeId} connection {ConnectionId} revision {RevisionId} mode {Mode}.",
            record.HandlePrefix, record.RunId, record.NodeId, record.ConnectionId, record.RevisionId, record.Mode);
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public Task ClosedAsync(BrowserSessionClosed record)
    {
        _logger.LogInformation(
            "Browser session {Session} of run {RunId} closed ({Reason}) after {DurationMs} ms with {PageCount} page(s) and {Refused} refused outbound request(s).",
            record.HandlePrefix, record.RunId, record.Reason, record.DurationMs, record.PageCount, record.RefusedRequestCount);
        return Task.CompletedTask;
    }
}
