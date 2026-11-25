// File: LoggingBrowserSessionAudit.cs
// The FALLBACK IBrowserSessionAudit for a host that composes no platform audit writer: the lifecycle facts as operational log lines through ILogger (NLog), ids and counts only
// (BE-C26). It is NOT the platform audit trail (CLAUDE.md: NLog is operational telemetry); the Runner registers the IAuditWriter implementation (RunnerBrowserAudit, BE-C56)
// before the engine, so this class is only what is left when it is absent. It is deliberately NOT good enough for the paths whose audit is REQUIRED because data or a secret
// leaves the platform: a secure typing and an upload throw here, so without a durable audit nothing is typed or sent (fail closed, BE-C21, BE-C43). It never logs a URL, selector,
// text, scope name or a handle beyond its first 8 characters.

using AgentPlatform.BrowserEngine.Application.Commands;
using AgentPlatform.BrowserEngine.Application.Sessions;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.BrowserEngine.Infrastructure.Sessions;

/// <summary>Logs session opens and closes; refuses the required audits of secure text and uploads.</summary>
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

    /// <inheritdoc/>
    public Task SecureTextAssetResolvedAsync(BrowserAuditContext context, Application.Execution.CredentialAssetPointer asset, CancellationToken cancellationToken)
    {
        _logger.LogError("No platform audit writer is composed, so run {RunId} cannot resolve a Credential asset for secure text; nothing was leased.", context.RunId);
        throw new InvalidOperationException("No platform audit writer is composed.");
    }

    /// <inheritdoc/>
    public Task SecureTextLeaseGrantedAsync(BrowserAuditContext context, Application.Execution.CredentialAssetPointer asset, CancellationToken cancellationToken)
    {
        _logger.LogError("No platform audit writer is composed, so run {RunId} cannot use a secure text lease; nothing was typed.", context.RunId);
        throw new InvalidOperationException("No platform audit writer is composed.");
    }

    /// <inheritdoc/>
    public Task SecureTextUsedAsync(BrowserAuditContext context, string scopeName, SecureTextFacts facts, CancellationToken cancellationToken)
    {
        _logger.LogError("No platform audit writer is composed, so run {RunId} cannot type a secure value; nothing was typed.", context.RunId);
        throw new InvalidOperationException("No platform audit writer is composed.");
    }

    /// <inheritdoc/>
    public Task SecureTextRefusedAsync(BrowserAuditContext context, string scopeName, string targetHost, string reasonCode)
    {
        _logger.LogWarning("Secure text for run {RunId} was refused ({Code}).", context.RunId, reasonCode);
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public Task FileUploadedAsync(BrowserAuditContext context, int fileCount, long totalBytes, string targetHost, CancellationToken cancellationToken)
    {
        _logger.LogError("No platform audit writer is composed, so run {RunId} cannot upload files; nothing was sent.", context.RunId);
        throw new InvalidOperationException("No platform audit writer is composed.");
    }

    /// <inheritdoc/>
    public Task DownloadStoredAsync(BrowserAuditContext context, Guid? artifactId, long sizeBytes, string sourceHost, string? reasonCode)
    {
        _logger.LogInformation("A download of run {RunId} was {Outcome} ({Bytes} bytes).", context.RunId, reasonCode is null ? "stored" : "refused (" + reasonCode + ")", sizeBytes);
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public Task OutboundRefusedAsync(BrowserOutboundRefusal refusal)
    {
        _logger.LogInformation("Browser session {Session} refused outbound requests to host {Host} ({Reason}).", refusal.HandlePrefix, refusal.Host, refusal.ReasonCode);
        return Task.CompletedTask;
    }
}
