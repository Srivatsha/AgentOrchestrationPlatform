// File: RunnerBrowserAudit.cs
// NOTE: the audit catalog allows only lower-case letters, digits, dots and dashes in an event type, so the two secure text events are browser.secure-text.used and
// browser.secure-text.refused (the threat model section 10 wrote them with an underscore).
// The Runner's platform audit for the Browser engine (build-browser-engine part 2; BE-C21, BE-C36, BE-C43, BE-C56; threat model section 10; docs/audit.md). It registers the event
// types the engine writes and implements IBrowserSessionAudit over IAuditWriter (and IAuditCoalescingWriter for outbound refusals):
//   browser.session.opened      Granted   REQUIRED, before the handle is returned
//   browser.session.closed      Granted   best effort, every close, with the fixed reason
//   browser.secure-text.asset-resolved  Granted   REQUIRED, the step's Credential asset was resolved for the run's tenant and project (asset id; build-destination-simplification)
//   browser.secure-text.lease-granted   Granted   REQUIRED, the Broker leased the asset's scope bound to the browser connection (asset id, connection, revision; never a lease id)
//   browser.secure-text.used    Granted   REQUIRED, before the first character is typed
//   browser.secure-text.refused Denied    best effort, every refusal, with the reason code
//   browser.file.uploaded       Granted   REQUIRED, before the files are set (data leaves the platform)
//   browser.download.stored     Granted / Denied   best effort, after the store
//   browser.outbound.refused    Denied    coalesced per (session, host)
// Tenant, project, run and node ride in the typed columns; the caller is the Runner's registered service client acting for the run's tenant (as the credential delivery audit does).
// The attributes are allow-listed by the catalog: connection and revision ids, the 8-character handle prefix, fixed codes, counts, the target HOST. Never a value, a URL path or
// query, a selector, a lease id, a vault path or a key id; the scope NAME is the typed ScopeName column.

namespace AgentPlatform.AgentRunner.Infrastructure.ExternalServices;

using AgentPlatform.Audit.Application;
using AgentPlatform.Audit.Domain;
using AgentPlatform.BrowserEngine.Application.Commands;
using AgentPlatform.BrowserEngine.Application.Sessions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

/// <summary>The audit event types of the Browser engine.</summary>
public sealed class BrowserAuditEventTypes : IAuditEventTypeProvider
{
    /// <summary>The category of every browser event.</summary>
    public const string Category = "browser";

    /// <summary>A session opened.</summary>
    public const string SessionOpened = "browser.session.opened";

    /// <summary>A session closed.</summary>
    public const string SessionClosed = "browser.session.closed";

    /// <summary>A secure value was (about to be) typed.</summary>
    public const string SecureTextUsed = "browser.secure-text.used";

    /// <summary>A secure typing was refused.</summary>
    public const string SecureTextRefused = "browser.secure-text.refused";

    /// <summary>The Credential asset of a secure typing step was resolved.</summary>
    public const string SecureTextAssetResolved = "browser.secure-text.asset-resolved";

    /// <summary>The Broker granted the lease of a secure typing step, bound to the browser connection.</summary>
    public const string SecureTextLeaseGranted = "browser.secure-text.lease-granted";

    /// <summary>Files were attached to a page from the artifact store.</summary>
    public const string FileUploaded = "browser.file.uploaded";

    /// <summary>A download was stored (or refused).</summary>
    public const string DownloadStored = "browser.download.stored";

    /// <summary>The first outbound refusal of a host in a session.</summary>
    public const string OutboundRefused = "browser.outbound.refused";

    /// <inheritdoc/>
    public IEnumerable<AuditEventTypeDefinition> Definitions { get; } = new[]
    {
        AuditEventTypeDefinition.Of(SessionOpened, Category, AuditAttributeSpec.Text("capability", 20, true), AuditAttributeSpec.Identifier("connectionId", true), AuditAttributeSpec.Identifier("revisionId", true), AuditAttributeSpec.Text("browserKind", 20, true), AuditAttributeSpec.Text("sessionMode", 20, true), AuditAttributeSpec.Text("handlePrefix", 8, true)),
        AuditEventTypeDefinition.Of(SessionClosed, Category, AuditAttributeSpec.Text("capability", 20, true), AuditAttributeSpec.Identifier("connectionId", true), AuditAttributeSpec.Text("handlePrefix", 8, true), AuditAttributeSpec.Text("reason", 20, true), AuditAttributeSpec.Integer("durationMs", true), AuditAttributeSpec.Integer("pageCount", true), AuditAttributeSpec.Integer("refusedRequestCount", true)),
        AuditEventTypeDefinition.Of(SecureTextUsed, Category, AuditAttributeSpec.Text("capability", 20, true), AuditAttributeSpec.Identifier("connectionId", true), AuditAttributeSpec.Identifier("revisionId", true), AuditAttributeSpec.Text("targetHost", 253, true), AuditAttributeSpec.Text("fieldKind", 20, true), AuditAttributeSpec.Integer("frameDepth", true)),
        AuditEventTypeDefinition.Of(SecureTextRefused, Category, AuditAttributeSpec.Text("capability", 20, true), AuditAttributeSpec.Identifier("connectionId", true), AuditAttributeSpec.Text("targetHost", 253, true), AuditAttributeSpec.Text("reasonCode", 60, true)),
        AuditEventTypeDefinition.Of(SecureTextAssetResolved, Category, AuditAttributeSpec.Text("capability", 20, true), AuditAttributeSpec.Identifier("connectionId", true), AuditAttributeSpec.Identifier("revisionId", true), AuditAttributeSpec.Identifier("assetId", true)),
        AuditEventTypeDefinition.Of(SecureTextLeaseGranted, Category, AuditAttributeSpec.Text("capability", 20, true), AuditAttributeSpec.Identifier("connectionId", true), AuditAttributeSpec.Identifier("revisionId", true), AuditAttributeSpec.Identifier("assetId", true), AuditAttributeSpec.Identifier("linkId", true), AuditAttributeSpec.Identifier("linkRevisionId", true)),
        AuditEventTypeDefinition.Of(FileUploaded, Category, AuditAttributeSpec.Text("capability", 20, true), AuditAttributeSpec.Identifier("connectionId", true), AuditAttributeSpec.Integer("fileCount", true), AuditAttributeSpec.Integer("totalBytes", true), AuditAttributeSpec.Text("targetHost", 253, true)),
        AuditEventTypeDefinition.Of(DownloadStored, Category, AuditAttributeSpec.Text("capability", 20, true), AuditAttributeSpec.Identifier("connectionId", true), AuditAttributeSpec.Identifier("artifactId", true), AuditAttributeSpec.Integer("sizeBytes", true), AuditAttributeSpec.Text("sourceHost", 253, true), AuditAttributeSpec.Text("reasonCode", 60, true)),
        AuditEventTypeDefinition.Of(OutboundRefused, Category, AuditAttributeSpec.Text("capability", 20, true), AuditAttributeSpec.Identifier("connectionId", true), AuditAttributeSpec.Text("handlePrefix", 8, true), AuditAttributeSpec.Text("host", 253, true), AuditAttributeSpec.Text("reasonCode", 60, true), AuditAttributeSpec.Integer("count", true)),
    };
}

/// <summary>Writes the Browser engine's audit events through the shared audit writer.</summary>
public sealed class RunnerBrowserAudit : IBrowserSessionAudit
{
    private readonly IAuditWriter _writer;
    private readonly IAuditCoalescingWriter? _coalescing;
    private readonly AuditCallerContextBuilder _contexts;
    private readonly string _clientId;
    private readonly ILogger<RunnerBrowserAudit> _logger;

    /// <summary>Creates the audit.</summary>
    /// <param name="writer">The shared audit writer.</param>
    /// <param name="contexts">Builds the explicit caller context (no HTTP request exists in the worker).</param>
    /// <param name="serviceAuth">The Runner's service-auth settings (the registered client id).</param>
    /// <param name="logger">Logs a failed best-effort write (event type and exception type only).</param>
    /// <param name="coalescing">The coalescing writer for outbound refusals; a plain write when absent.</param>
    public RunnerBrowserAudit(IAuditWriter writer, AuditCallerContextBuilder contexts, IOptions<ServiceAuthOptions> serviceAuth, ILogger<RunnerBrowserAudit> logger, IAuditCoalescingWriter? coalescing = null)
    {
        _writer = writer;
        _coalescing = coalescing;
        _contexts = contexts;
        _clientId = serviceAuth.Value.ClientId;
        _logger = logger;
    }

    /// <inheritdoc/>
    public Task OpenedAsync(BrowserSessionOpened record, CancellationToken cancellationToken) =>
        AppendAsync(
            new BrowserAuditContext(record.TenantId, record.ProjectId, record.RunId, record.NodeId, record.ConnectionId, record.RevisionId, record.Capability), BrowserAuditEventTypes.SessionOpened, AuditOutcome.Granted, null, null,
            new Dictionary<string, object?> { ["connectionId"] = record.ConnectionId, ["revisionId"] = record.RevisionId, ["browserKind"] = "chromium", ["sessionMode"] = record.Mode.ToString(), ["handlePrefix"] = record.HandlePrefix },
            required: true, cancellationToken);

    /// <inheritdoc/>
    public Task ClosedAsync(BrowserSessionClosed record) =>
        AppendAsync(
            new BrowserAuditContext(record.TenantId, record.ProjectId, record.RunId, "session", record.ConnectionId, Guid.Empty), BrowserAuditEventTypes.SessionClosed, AuditOutcome.Granted, null, null,
            new Dictionary<string, object?> { ["connectionId"] = record.ConnectionId, ["handlePrefix"] = record.HandlePrefix, ["reason"] = record.Reason, ["durationMs"] = (int)Math.Min(record.DurationMs, int.MaxValue), ["pageCount"] = record.PageCount, ["refusedRequestCount"] = (int)Math.Min(record.RefusedRequestCount, int.MaxValue) },
            required: false, CancellationToken.None);

    /// <inheritdoc/>
    public Task SecureTextAssetResolvedAsync(BrowserAuditContext context, AgentPlatform.BrowserEngine.Application.Execution.CredentialAssetPointer asset, CancellationToken cancellationToken) =>
        AppendAsync(
            context, BrowserAuditEventTypes.SecureTextAssetResolved, AuditOutcome.Granted, null, asset.ScopeName,
            new Dictionary<string, object?> { ["connectionId"] = context.ConnectionId, ["revisionId"] = context.RevisionId, ["assetId"] = asset.AssetId },
            required: true, cancellationToken);

    /// <inheritdoc/>
    public Task SecureTextLeaseGrantedAsync(BrowserAuditContext context, AgentPlatform.BrowserEngine.Application.Execution.CredentialAssetPointer asset, CancellationToken cancellationToken) =>
        AppendAsync(
            context, BrowserAuditEventTypes.SecureTextLeaseGranted, AuditOutcome.Granted, null, asset.ScopeName,
            LeaseGrantedAttributes(context, asset),
            required: true, cancellationToken);

    /// <summary>The attributes of a lease-granted record: ids only, plus the project link and its revision when a link chose the login (SE-P12; the scope column holds the ISSUED scope name).</summary>
    /// <param name="context">Who and where.</param>
    /// <param name="asset">The asset pointer (with the link ids when a link decided the lease).</param>
    /// <returns>The attribute bag.</returns>
    private static Dictionary<string, object?> LeaseGrantedAttributes(BrowserAuditContext context, AgentPlatform.BrowserEngine.Application.Execution.CredentialAssetPointer asset)
    {
        var attributes = new Dictionary<string, object?> { ["connectionId"] = context.ConnectionId, ["revisionId"] = context.RevisionId, ["assetId"] = asset.AssetId };
        if (asset.LinkId is { } linkId)
        {
            attributes["linkId"] = linkId;
        }

        if (asset.LinkRevisionId is { } linkRevisionId)
        {
            attributes["linkRevisionId"] = linkRevisionId;
        }

        return attributes;
    }

    /// <inheritdoc/>
    public Task SecureTextUsedAsync(BrowserAuditContext context, string scopeName, SecureTextFacts facts, CancellationToken cancellationToken) =>
        AppendAsync(
            context, BrowserAuditEventTypes.SecureTextUsed, AuditOutcome.Granted, null, scopeName,
            new Dictionary<string, object?> { ["connectionId"] = context.ConnectionId, ["revisionId"] = context.RevisionId, ["targetHost"] = facts.TargetHost, ["fieldKind"] = facts.FieldKind, ["frameDepth"] = facts.FrameDepth },
            required: true, cancellationToken);

    /// <inheritdoc/>
    public Task SecureTextRefusedAsync(BrowserAuditContext context, string scopeName, string targetHost, string reasonCode) =>
        AppendAsync(
            context, BrowserAuditEventTypes.SecureTextRefused, AuditOutcome.Denied, reasonCode, scopeName,
            new Dictionary<string, object?> { ["connectionId"] = context.ConnectionId, ["targetHost"] = targetHost, ["reasonCode"] = reasonCode },
            required: false, CancellationToken.None);

    /// <inheritdoc/>
    public Task FileUploadedAsync(BrowserAuditContext context, int fileCount, long totalBytes, string targetHost, CancellationToken cancellationToken) =>
        AppendAsync(
            context, BrowserAuditEventTypes.FileUploaded, AuditOutcome.Granted, null, null,
            new Dictionary<string, object?> { ["connectionId"] = context.ConnectionId, ["fileCount"] = fileCount, ["totalBytes"] = (int)Math.Min(totalBytes, int.MaxValue), ["targetHost"] = targetHost },
            required: true, cancellationToken);

    /// <inheritdoc/>
    public Task DownloadStoredAsync(BrowserAuditContext context, Guid? artifactId, long sizeBytes, string sourceHost, string? reasonCode)
    {
        var attributes = new Dictionary<string, object?> { ["connectionId"] = context.ConnectionId, ["sizeBytes"] = (int)Math.Min(sizeBytes, int.MaxValue), ["sourceHost"] = sourceHost };
        if (artifactId is { } id)
        {
            attributes["artifactId"] = id;
        }

        if (reasonCode is not null)
        {
            attributes["reasonCode"] = reasonCode;
        }

        return AppendAsync(context, BrowserAuditEventTypes.DownloadStored, reasonCode is null ? AuditOutcome.Granted : AuditOutcome.Denied, reasonCode, null, attributes, required: false, CancellationToken.None);
    }

    /// <inheritdoc/>
    public async Task OutboundRefusedAsync(BrowserOutboundRefusal refusal)
    {
        var auditEvent = Build(
            refusal.Context, BrowserAuditEventTypes.OutboundRefused, AuditOutcome.Denied, refusal.ReasonCode, null,
            new Dictionary<string, object?> { ["connectionId"] = refusal.Context.ConnectionId, ["handlePrefix"] = refusal.HandlePrefix, ["host"] = refusal.Host, ["reasonCode"] = refusal.ReasonCode, ["count"] = 1 });
        try
        {
            if (_coalescing is not null)
            {
                await _coalescing.AppendCoalescedAsync(auditEvent, refusal.HandlePrefix + "|" + refusal.Host).ConfigureAwait(false);
            }
            else
            {
                await _writer.AppendAsync(auditEvent).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning("The browser outbound refusal audit event could not be written ({FailureType}).", ex.GetType().Name);
        }
    }

    /// <summary>Builds one event with the typed columns and the allow-listed attributes.</summary>
    private AuditEvent Build(BrowserAuditContext context, string eventType, AuditOutcome outcome, string? reason, string? scopeName, Dictionary<string, object?> attributes)
    {
        // build-capabilities-17b: a capability action carries its capability key on every browser event of the call (a key, never a value); a tool call carries none.
        if (context.Capability is { Length: > 0 } capability)
        {
            attributes["capability"] = capability;
        }

        return BuildEvent(context, eventType, outcome, reason, scopeName, attributes);
    }

    /// <summary>Builds the audit event from the typed columns and the attribute bag.</summary>
    private AuditEvent BuildEvent(BrowserAuditContext context, string eventType, AuditOutcome outcome, string? reason, string? scopeName, Dictionary<string, object?> attributes) => new()
    {
        Category = BrowserAuditEventTypes.Category,
        EventType = eventType,
        Outcome = outcome,
        ReasonCode = reason,
        TenantId = context.TenantId,
        ProjectId = context.ProjectId == Guid.Empty ? null : context.ProjectId,
        RunId = context.RunId,
        NodeId = context.NodeId,
        TargetSystem = "browser",
        ScopeName = scopeName,
        Caller = _contexts.ForService(_clientId, context.TenantId, context.RunId.ToString("D")),
        Attributes = attributes,
    };

    /// <summary>Appends one event; a failure throws when required, else it is logged by type and swallowed.</summary>
    private async Task AppendAsync(BrowserAuditContext context, string eventType, AuditOutcome outcome, string? reason, string? scopeName, Dictionary<string, object?> attributes, bool required, CancellationToken cancellationToken)
    {
        try
        {
            await _writer.AppendAsync(Build(context, eventType, outcome, reason, scopeName, attributes), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (!required && ex is not OperationCanceledException)
        {
            _logger.LogWarning("The browser audit event {EventType} could not be written ({FailureType}).", eventType, ex.GetType().Name);
        }
    }
}
