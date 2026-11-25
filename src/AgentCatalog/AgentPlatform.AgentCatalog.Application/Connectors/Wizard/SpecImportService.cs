// File: SpecImportService.cs
// ISpecImportService: "import a spec by URL" on the Platform API side (build-connection-wizard, connection-wizard.md section 5.4, control W16). The Platform API NEVER fetches (C27):
// it validates the URL (fast feedback; the Runner repeats every rule), inserts a Pending row of connectors.SpecImportJobs under the per-user and per-tenant limits and audits the
// request. The Runner's SpecImportWorker fetches (fixed outbound protections, no credential, no redirects, 2 MiB, 15 s, content-type allow-list) and converts with the offline importer. Later
// this service reads the metadata-only proposal back, and ACCEPT turns it into a Draft definition version AS THE REQUESTING USER through the existing import pipeline (the same
// validator, the same key and engine rules, C4: the importer is the author). No raw document is ever stored here or by the Runner.

using AgentPlatform.AgentCatalog.Application.Services;
using AgentPlatform.AgentCatalog.Domain.Exceptions;
using AgentPlatform.AgentToolkit.Application.Definitions;
using AgentPlatform.AgentToolkit.Application.Manifests;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.AgentCatalog.Application.Connectors.Wizard;

/// <summary>Request, read and accept an import by URL.</summary>
public interface ISpecImportService
{
    /// <summary>Validates the URL and queues a job for the Runner. Needs connectors.manage. 400 for a bad format or URL (IMPORT_URL_INVALID, IMPORT_URL_SIGNED), 409 while a job is open, 429 above the limits.</summary>
    Task<SpecImportJobView> RequestAsync(SpecImportRequest request, CancellationToken cancellationToken);

    /// <summary>Reads the caller's own job (another user's is the same not-found). Needs connectors.manage.</summary>
    Task<SpecImportJobView> GetAsync(Guid jobId, CancellationToken cancellationToken);

    /// <summary>Turns a Completed job's proposal into a Draft definition version as the requester, then removes the job. Needs connectors.manage.</summary>
    Task<ConnectorImportResult> AcceptAsync(Guid jobId, ImportTarget target, CancellationToken cancellationToken);

    /// <summary>Parses an OpenAPI, Postman or manifest file and returns the proposal, storing nothing (the wizard's file import). Audited as a discovery request. Needs connectors.manage.</summary>
    Task<ConnectorImportPreview> PreviewFileAsync(string format, string content, CancellationToken cancellationToken);
}

/// <summary>Implements <see cref="ISpecImportService"/>.</summary>
public sealed class SpecImportService : ISpecImportService
{
    private readonly ISpecImportStore _store;
    private readonly IConnectionStore _connections;
    private readonly IConnectorDefinitionService _definitions;
    private readonly BaseUrlPolicy _baseUrlPolicy;
    private readonly CatalogCallerGuard _guard;
    private readonly IConnectionWizardAudit? _audit;
    private readonly ILogger<SpecImportService> _logger;

    /// <summary>Creates the service.</summary>
    /// <param name="store">Import job persistence.</param>
    /// <param name="connections">Checks that a named connection is in the caller's tenant.</param>
    /// <param name="definitions">The existing definition import pipeline (validator, author rules).</param>
    /// <param name="baseUrlPolicy">The platform URL policy (scheme tolerance and the fixed destination protections; no host list).</param>
    /// <param name="guard">Resolves the caller and checks permissions.</param>
    /// <param name="logger">Audit log (host only, C17).</param>
    /// <param name="audit">The platform audit seam; null refuses a request (it would be unaudited).</param>
    public SpecImportService(
        ISpecImportStore store, IConnectionStore connections, IConnectorDefinitionService definitions, BaseUrlPolicy baseUrlPolicy, CatalogCallerGuard guard,
        ILogger<SpecImportService> logger, IConnectionWizardAudit? audit = null)
    {
        _store = store;
        _connections = connections;
        _definitions = definitions;
        _baseUrlPolicy = baseUrlPolicy;
        _guard = guard;
        _logger = logger;
        _audit = audit;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Require connectors.manage; the format is openapi or postman (400 IMPORT_FORMAT_INVALID).
    /// 2. The URL rule: https, no userinfo or fragment, the platform's allowed port and host, and NO signed or credentialed link (400 IMPORT_URL_INVALID or IMPORT_URL_SIGNED). Each refusal is audited Denied with its code and the host only.
    /// 3. A named connection must be in the caller's tenant (same not-found).
    /// 4. Write the REQUIRED Granted audit record (kind ImportByUrl, host only) under a pre-generated job id BEFORE any row exists (WA-F09); if it cannot be written nothing is inserted.
    /// 5. The store inserts the Pending row under that id and the limits (one open per user 409, 10 per user per 10 minutes and 30 per tenant per hour 429); a limit refusal follows the Granted record with a Denied record.
    /// </remarks>
    public async Task<SpecImportJobView> RequestAsync(SpecImportRequest request, CancellationToken cancellationToken)
    {
        var (tenantId, userId) = await _guard.RequireAsync(CatalogCallerGuard.ConnectorsManage).ConfigureAwait(false);
        var host = ImportUrlRule.HostOnly(request.Url);
        string? refusal = null;
        string message = string.Empty;
        if (request.Format is not ("openapi" or "postman"))
        {
            refusal = "IMPORT_FORMAT_INVALID";
            message = "The format must be openapi or postman.";
        }
        else if (ImportUrlRule.Check(request.Url, _baseUrlPolicy) is { } problem)
        {
            refusal = problem.Code;
            message = problem.Message;
        }

        if (refusal is not null)
        {
            await AuditAsync(Event(false, refusal, tenantId, request.ConnectionId, null, host), required: false, cancellationToken).ConfigureAwait(false);
            throw new AgentCatalogValidationException(refusal, message);
        }

        if (request.ConnectionId is { } connectionId && await _connections.FindAsync(tenantId, connectionId, cancellationToken).ConfigureAwait(false) is null)
        {
            throw new AgentCatalogNotFoundException();
        }

        // WA-F09: the REQUIRED Granted record is written BEFORE the row exists, under the id the row will carry. If it cannot be written nothing is inserted; a crash after it can over-record, never leave an unaudited row.
        var jobId = Guid.NewGuid();
        await AuditAsync(Event(true, null, tenantId, request.ConnectionId, jobId, host), required: true, cancellationToken).ConfigureAwait(false);
        try
        {
            await _store.InsertAsync(tenantId, userId, request, jobId, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is ConnectorRateLimitedException or AgentCatalogConflictException)
        {
            await AuditAsync(Event(false, ex is ConnectorRateLimitedException ? "IMPORT_RATE_LIMITED" : "IMPORT_ALREADY_OPEN", tenantId, request.ConnectionId, jobId, host), required: false, cancellationToken).ConfigureAwait(false);
            throw;
        }

        _logger.LogInformation("Connection wizard: import job {JobId} requested by {UserId} in tenant {TenantId} (host {Host}).", jobId, userId, tenantId, host ?? "none");
        return await _store.FindAsync(tenantId, userId, jobId, cancellationToken).ConfigureAwait(false) ?? throw new AgentCatalogNotFoundException();
    }

    /// <inheritdoc/>
    public async Task<SpecImportJobView> GetAsync(Guid jobId, CancellationToken cancellationToken)
    {
        var (tenantId, userId) = await _guard.RequireAsync(CatalogCallerGuard.ConnectorsManage).ConfigureAwait(false);
        return await _store.FindAsync(tenantId, userId, jobId, cancellationToken).ConfigureAwait(false) ?? throw new AgentCatalogNotFoundException();
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Require connectors.manage; read the caller's own job; it must be Completed with a manifest (409 IMPORT_NOT_READY).
    /// 2. Run the existing manifest import pipeline with the proposed manifest: the shared validator, the key and engine rules, and the CALLER becomes the Draft's author.
    /// 3. Delete the job (the proposal has served its purpose) and return the import result with the importer's hint, skipped list and warnings.
    /// </remarks>
    public async Task<ConnectorImportResult> AcceptAsync(Guid jobId, ImportTarget target, CancellationToken cancellationToken)
    {
        var (tenantId, userId) = await _guard.RequireAsync(CatalogCallerGuard.ConnectorsManage).ConfigureAwait(false);
        var job = await _store.FindAsync(tenantId, userId, jobId, cancellationToken).ConfigureAwait(false) ?? throw new AgentCatalogNotFoundException();
        if (!string.Equals(job.Status, "Completed", StringComparison.Ordinal) || job.ManifestJson is null)
        {
            throw new AgentCatalogConflictException("IMPORT_NOT_READY", "The import has not completed successfully.");
        }

        var result = await _definitions.ImportManifestAsync(job.ManifestJson, target, cancellationToken).ConfigureAwait(false);
        await _store.DeleteAsync(tenantId, userId, jobId, cancellationToken).ConfigureAwait(false);
        return result with
        {
            Hint = new ConnectionHint(job.ServerUrl, job.AuthType),
            Skipped = job.Skipped,
            Warnings = job.Warnings,
        };
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Require connectors.manage. Write the REQUIRED Granted discovery record (kind ImportFile; no host, no content) before anything is parsed; if it cannot be written nothing happens.
    /// 2. Run the same importer and limits as a file import through the definition service, WITHOUT saving: nothing is persisted.
    /// 3. A refusal (format, size, parser or validator) is followed by a best-effort Denied discovery record with its code and then thrown.
    /// </remarks>
    public async Task<ConnectorImportPreview> PreviewFileAsync(string format, string content, CancellationToken cancellationToken)
    {
        var (tenantId, userId) = await _guard.RequireAsync(CatalogCallerGuard.ConnectorsManage).ConfigureAwait(false);
        var previewId = Guid.NewGuid();
        await AuditAsync(
            new WizardAuditEvent(WizardAuditAction.DiscoveryRequested, WizardAuditOutcome.Granted, null, tenantId, JobId: previewId, Kind: "ImportFile"), required: true, cancellationToken).ConfigureAwait(false);
        try
        {
            var preview = await _definitions.PreviewImportAsync(format, content, cancellationToken).ConfigureAwait(false);
            _logger.LogInformation("Connection wizard: file import preview {PreviewId} for {UserId} in tenant {TenantId} ({Skipped} operations skipped).", previewId, userId, tenantId, preview.Skipped.Count);
            return preview;
        }
        catch (AgentCatalogValidationException ex)
        {
            await AuditAsync(
                new WizardAuditEvent(WizardAuditAction.DiscoveryRequested, WizardAuditOutcome.Denied, ex.Code ?? "IMPORT_INVALID", tenantId, JobId: previewId, Kind: "ImportFile"), required: false, cancellationToken).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Builds the discovery audit event of an import by URL (kind ImportByUrl, host only).</summary>
    private static WizardAuditEvent Event(bool granted, string? code, Guid tenantId, Guid? connectionId, Guid? jobId, string? host) =>
        new(WizardAuditAction.DiscoveryRequested, granted ? WizardAuditOutcome.Granted : WizardAuditOutcome.Denied, code, tenantId, connectionId, JobId: jobId, Kind: "ImportByUrl", Host: host);

    /// <summary>Writes one import audit record: a REQUIRED write that fails (or has no audit seam) throws so nothing is applied; a best-effort failure is logged by exception type only.</summary>
    private async Task AuditAsync(WizardAuditEvent auditEvent, bool required, CancellationToken cancellationToken)
    {
        if (_audit is null)
        {
            if (required)
            {
                throw new InvalidOperationException("No audit writer is composed for spec imports.");
            }

            return;
        }

        try
        {
            await _audit.RecordAsync(auditEvent, required, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (!required && ex is not OperationCanceledException)
        {
            _logger.LogError("Connection wizard: an audit record could not be written ({FailureType}); the refusal stands.", ex.GetType().Name);
        }
    }
}
