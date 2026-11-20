// File: ArtifactsController.cs
// The artifact routes of the Platform API (build-connector-framework D10; controls C2, C47, C48, C49). The Platform API only READS artifacts: its
// dependency graph holds a read-only backend reader, never a writer or deleter.
//
//   GET /api/v1/artifacts/{id}/content   artifacts.download + project access; tenant Admin only for a project-less artifact. Decrypt and verify fully
//                                        in memory, write the audit row, THEN send the bytes with fixed headers (attachment, nosniff, no-store, sandbox).
//   GET /api/v1/artifacts/{id}           metadata only; runs.view + the same project access.
//   GET /api/v1/artifacts/settings       the tenant's retention (personas.manage, tenant Admin).
//   PUT /api/v1/artifacts/settings       set the retention, 1 to 365 days (personas.manage). Lowering applies to artifacts that already exist.
//
// Every case in which the caller may not read the artifact (missing, another tenant's, a project the caller cannot reach, Pending, Deleted, expired)
// returns the SAME 404 as an id that never existed: the tenant is the validated token's, the artifact is looked up by tenant in SQL, so a foreign id is
// simply absent. Tenant and user come from the validated principal only. No byte is sent unless decryption succeeded AND the audit row was written.

using AgentPlatform.Audit.AspNetCore;
using AgentPlatform.WebApiGateway.Api.Audit;
using AgentPlatform.Artifacts.Application.Interfaces;
using AgentPlatform.Artifacts.Domain;
using AgentPlatform.IdentityAccess.Application.Models;
using AgentPlatform.PlatformApi.Security.Authorization;
using AgentPlatform.WebApiGateway.Api.Auth;
using AgentPlatform.WebApiGateway.Api.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.WebApiGateway.Api.Controllers;

/// <summary>Download, metadata and retention settings of result artifacts.</summary>
[ApiController]
[Route("api/v1/artifacts")]
[AuthorizeCaller(PrincipalKind.User)]
public sealed class ArtifactsController : ControllerBase
{
    private readonly IArtifactContentReader _content;
    private readonly IArtifactAccessLog _log;
    private readonly IArtifactSettingsStore _settings;
    private readonly CallerProjectAccess _access;
    private readonly ILogger<ArtifactsController> _logger;

    /// <summary>Creates the controller.</summary>
    /// <param name="content">Finds readable artifacts and decrypts them (read ports only).</param>
    /// <param name="log">The append-only download audit.</param>
    /// <param name="settings">The tenant's retention setting.</param>
    /// <param name="access">The caller's tenant, user and project access (the one membership seam).</param>
    /// <param name="logger">Logger (artifact ids and outcomes only).</param>
    public ArtifactsController(IArtifactContentReader content, IArtifactAccessLog log, IArtifactSettingsStore settings, CallerProjectAccess access, ILogger<ArtifactsController> logger)
    {
        _content = content;
        _log = log;
        _settings = settings;
        _access = access;
        _logger = logger;
    }

    /// <summary>Downloads the full stored document of one artifact as an attachment.</summary>
    /// <param name="id">The artifact id.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    /// <returns>200 with the JSON document; 404 (the same for every unreachable case); 500 with an empty body when verification or the audit write fails.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Find the artifact in the caller's tenant, readable (Committed, not expired); anything else is the common 404.
    /// 2. Require project access (tenant Admin only when the artifact has no project); otherwise log a Denied row and answer the common 404.
    /// 3. Read, verify the hash and tag, and decrypt in memory; a failure logs IntegrityFailed and answers 500 with no body.
    /// 4. Write the required platform audit record (a failure answers 503 and sends nothing), then the Granted legacy access row; if that fails send nothing (500, empty body).
    /// 5. Send the document with the fixed headers.
    /// </remarks>
    [Audited(GatewayAuditEventTypes.ArtifactDownloaded, IdAttribute = "artifactId", Required = true)]
    [HttpGet("{id:guid}/content")]
    [Authorize(Policy = AuthorizationPolicyNames.CanDownloadArtifact)]
    public async Task<IActionResult> Download(Guid id, CancellationToken cancellationToken)
    {
        var (metadata, userId) = await ReachableAsync(id, audit: true, cancellationToken).ConfigureAwait(false);
        if (metadata is null || userId is null)
        {
            return NotFoundProblem();
        }

        // BE-C35: a Playwright trace (application/zip) carries request headers and cookies; it is served to a tenant Admin only, and anyone else gets the common 404.
        if (string.Equals(metadata.ContentType, ArtifactContentTypes.Zip, StringComparison.Ordinal) && !await _access.IsAdministratorAsync(cancellationToken).ConfigureAwait(false))
        {
            await TryAuditAsync(metadata, userId.Value, "Denied", cancellationToken).ConfigureAwait(false);
            return NotFoundProblem();
        }

        byte[] plaintext;
        try
        {
            plaintext = await _content.ReadPlaintextAsync(metadata, cancellationToken).ConfigureAwait(false);
        }
        catch (ArtifactException ex)
        {
            _logger.LogError("Artifact {ArtifactId}: download refused, {Code}.", id, ex.Code);
            await TryAuditAsync(metadata, userId.Value, ex.Code == ArtifactErrorCodes.Unavailable ? "Unavailable" : "IntegrityFailed", cancellationToken).ConfigureAwait(false);
            return FailWithNoBody();
        }

        // build-platform-audit (T5, T11): the platform record is REQUIRED and written first (a failure propagates: 503, nothing sent); the legacy
        // artifacts.ArtifactAccessLog row stays as the domain view (dual write).
        HttpContext.AuditFacts().Set("projectId", metadata.ProjectId);
        await HttpContext.RequireAuditAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await _log.AppendAsync(metadata.TenantId, metadata.ArtifactId, userId.Value, "Granted", cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Artifact {ArtifactId}: the audit row could not be written, so nothing was sent.", id);
            return FailWithNoBody();
        }

        // BE-C38 and build-email-intake EI-C40: every artifact keeps its stored type (a browser evidence type or an email attachment's canonical sniffed type, enforced by
        // the table CHECK) and is always sent as an attachment with nosniff and a sandbox policy, never inline. A type outside the list (impossible past the CHECK) is opaque bytes.
        var contentType = ArtifactContentTypes.IsAllowed(metadata.ContentType) ? metadata.ContentType : ArtifactContentTypes.OctetStream;
        Response.Headers.ContentDisposition = $"attachment; filename=\"artifact-{id:D}.{ArtifactContentTypes.Extension(contentType)}\"";
        Response.Headers["X-Content-Type-Options"] = "nosniff";
        Response.Headers.CacheControl = "no-store";
        Response.Headers["Content-Security-Policy"] = "sandbox";
        return new FileContentResult(plaintext, contentType);
    }

    /// <summary>Reads the metadata of one readable artifact.</summary>
    /// <param name="id">The artifact id.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    /// <returns>200 with the metadata; 404 (the same for every unreachable case).</returns>
    [HttpGet("{id:guid}")]
    [Authorize(Policy = AuthorizationPolicyNames.CanReadRun)]
    public async Task<IActionResult> GetMetadata(Guid id, CancellationToken cancellationToken)
    {
        var (metadata, _) = await ReachableAsync(id, audit: false, cancellationToken).ConfigureAwait(false);
        return metadata is null
            ? NotFoundProblem()
            : Ok(new ArtifactHttpResponse(metadata.ArtifactId, metadata.RunId, metadata.ProjectId, metadata.RecordCount, metadata.SizeBytes, metadata.CreatedAt, metadata.EffectiveExpiresAt));
    }

    /// <summary>Reads the tenant's artifact retention.</summary>
    /// <param name="cancellationToken">Request cancellation.</param>
    /// <returns>200 with retentionDays (30 until an Admin sets it).</returns>
    [HttpGet("settings")]
    [Authorize(Policy = AuthorizationPolicyNames.CanManagePersonas)]
    public async Task<IActionResult> GetSettings(CancellationToken cancellationToken) =>
        Ok(new ArtifactSettingsHttpDto(await _settings.GetRetentionDaysAsync(_access.TenantId, cancellationToken).ConfigureAwait(false)));

    /// <summary>Sets the tenant's artifact retention.</summary>
    /// <param name="request">The new retention in days (1 to 365).</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    /// <returns>204; 400 when the value is outside 1 to 365. The user is the validated token's.</returns>
    [Audited(GatewayAuditEventTypes.ArtifactSettingsUpdated)]
    [HttpPut("settings")]
    [Authorize(Policy = AuthorizationPolicyNames.CanManagePersonas)]
    public async Task<IActionResult> PutSettings([FromBody] ArtifactSettingsHttpDto request, CancellationToken cancellationToken)
    {
        if (request.RetentionDays is < 1 or > 365 || _access.UserId is not { } userId)
        {
            return Problem(statusCode: StatusCodes.Status400BadRequest, title: "The request is invalid.", detail: "retentionDays must be between 1 and 365.");
        }

        await _settings.SetRetentionDaysAsync(_access.TenantId, userId, request.RetentionDays, cancellationToken).ConfigureAwait(false);
        return NoContent();
    }

    /// <summary>Finds the artifact when the caller may read it.</summary>
    /// <param name="id">The artifact id.</param>
    /// <param name="audit">True to write a Denied audit row when the artifact exists in the tenant but its project is out of reach.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    /// <returns>The row and the caller's user id, or nulls (one answer for every unreachable case).</returns>
    private async Task<(ArtifactMetadata? Metadata, Guid? UserId)> ReachableAsync(Guid id, bool audit, CancellationToken cancellationToken)
    {
        var userId = _access.UserId;
        var metadata = userId is null ? null : await _content.FindReadableAsync(_access.TenantId, id, cancellationToken).ConfigureAwait(false);
        if (metadata is null || userId is null)
        {
            return (null, null);
        }

        var allowed = metadata.ProjectId is null
            ? await _access.IsAdministratorAsync(cancellationToken).ConfigureAwait(false)
            : await _access.CanAccessAsync(metadata.ProjectId, cancellationToken).ConfigureAwait(false);
        if (!allowed)
        {
            // build-platform-audit (T2): the platform record says why, while the answer stays the common 404.
            HttpContext.AuditFacts().Set("projectId", metadata.ProjectId).Deny(metadata.ProjectId is null ? "ADMIN_ONLY" : AgentPlatform.Audit.Application.AuditReasonCodes.ProjectNotAccessible);
            if (audit)
            {
                await TryAuditAsync(metadata, userId.Value, "Denied", cancellationToken).ConfigureAwait(false);
            }

            return (null, null);
        }

        return (metadata, userId);
    }

    /// <summary>Writes an audit row for a refusal; a failure is logged and never changes the response.</summary>
    private async Task TryAuditAsync(ArtifactMetadata metadata, Guid userId, string outcome, CancellationToken cancellationToken)
    {
        try
        {
            await _log.AppendAsync(metadata.TenantId, metadata.ArtifactId, userId, outcome, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Artifact {ArtifactId}: the {Outcome} audit row could not be written.", metadata.ArtifactId, outcome);
        }
    }

    /// <summary>A 500 with a truly empty body: no problem document, nothing that could carry content (C47, C48).</summary>
    private IActionResult FailWithNoBody()
    {
        Response.StatusCode = StatusCodes.Status500InternalServerError;
        return new EmptyResult();
    }

    private IActionResult NotFoundProblem() => Problem(statusCode: StatusCodes.Status404NotFound, title: "The requested item was not found.");
}
