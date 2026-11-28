// File: TablePreviewController.cs
// Component: WebApiGateway.Api (build-tabular-file-reading, slice T3b; threat note control TF-C23, brief D9 and SE-T20).
// Purpose: the Studio "Try with a sample file" preview of the Read table step:
//   POST /api/v1/projects/{projectId}/table-preview     multipart/form-data with exactly two sections: "options" (JSON, at most 16 KiB) and "file" (at most 16 MiB).
// The file is read with the same ITabularFileReader and caps as the step, stored NOWHERE (this host has no artifact writer, control C49) and answered as JSON.
// Conditions, in the order the action applies them (each has a test):
//   1. User principals only (the route attribute refuses a service principal); permission workflows.author (the policy answers 403 and the request pipeline
//      audits it); the project through IProjectReader and CallerProjectAccess (IProjectAccessPolicy): a missing project and one the caller cannot reach are the
//      SAME 404.
//   2. The request body is limited to 17 MiB BEFORE it is read (TablePreviewBodyLimitAttribute: 413 PREVIEW_TOO_LARGE by Content-Length, and a byte counter
//      while reading for a body with no or a lying length).
//   3. Rate limit 20 per user AND 60 per tenant per minute: 429 PREVIEW_RATE_LIMITED. The tenant and user are the validated token's, never the request's.
//   4. One preview at a time per process: the gate is taken BEFORE the body is read (so at most one upload is buffered), waiting at most 5 s: 429 PREVIEW_BUSY.
//      The upload itself must finish within 30 s (408 PREVIEW_UPLOAD_TIMEOUT) so a slow sender cannot hold the gate.
//   5. The body is read with MultipartReader into bounded memory (no IFormFile, no form binding, no temp file; the part filename is never read or logged).
//      400 PREVIEW_BAD_REQUEST / PREVIEW_OPTIONS_TOO_LARGE / PREVIEW_OPTIONS_INVALID (with the plain messages in `errors`); 413 PREVIEW_FILE_TOO_LARGE.
//   6. The parse runs under a 15 s deadline (TABLE_READ_TIMEOUT as a result).
//   7. Audit table.preview.read: Granted is REQUIRED and written BEFORE any row is returned (if it cannot be written the answer is 503 and no row leaves);
//      refusals (404, 413, 429, 400) are Denied by the request pipeline; a file problem is an Error record with its code (best effort, written here).
//      Attributes: sizeBytes, format, rowCount, columnCount, skippedCount, errorCode. Never a file name, sheet, header or value.
// A file problem is a RESULT: 200 with `error` set. Response headers: application/json, X-Content-Type-Options: nosniff, Cache-Control: no-store.

using AgentPlatform.Audit.AspNetCore;
using AgentPlatform.Audit.Application;
using AgentPlatform.IdentityAccess.Application.Models;
using AgentPlatform.PlatformApi.Security.Authorization;
using AgentPlatform.ProjectsService.Application.Interfaces;
using AgentPlatform.WebApiGateway.Api.Audit;
using AgentPlatform.WebApiGateway.Api.Auth;
using AgentPlatform.WebApiGateway.Api.Filters;
using AgentPlatform.WebApiGateway.Application.TablePreview;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AgentPlatform.WebApiGateway.Api.Controllers;

/// <summary>The Studio table preview of the Read table step.</summary>
[ApiController]
[AuthorizeCaller(PrincipalKind.User)]
public sealed class TablePreviewController : ControllerBase
{
    private readonly ITablePreviewService _preview;
    private readonly CallerProjectAccess _access;
    private readonly IProjectReader _projects;
    private readonly EndpointAuditEventBuilder _auditBuilder;
    private readonly IAuditWriter _auditWriter;
    private readonly ILogger<TablePreviewController> _logger;

    /// <summary>Creates the controller.</summary>
    /// <param name="preview">The preview service (gate, limits, options, read).</param>
    /// <param name="access">The caller's tenant, user and project access.</param>
    /// <param name="projects">Resolves the project in the caller's tenant.</param>
    /// <param name="auditBuilder">Builds the declared audit record (used for the file-problem Error record).</param>
    /// <param name="auditWriter">The audit writer.</param>
    /// <param name="logger">Logger (ids, sizes and codes only).</param>
    public TablePreviewController(ITablePreviewService preview, CallerProjectAccess access, IProjectReader projects, EndpointAuditEventBuilder auditBuilder, IAuditWriter auditWriter, ILogger<TablePreviewController> logger)
    {
        _preview = preview;
        _access = access;
        _projects = projects;
        _auditBuilder = auditBuilder;
        _auditWriter = auditWriter;
        _logger = logger;
    }

    /// <summary>Reads an uploaded sample file with the step's options and returns the first rows, the columns and the file facts.</summary>
    /// <param name="projectId">The project the author is working in.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    /// <returns>200 with the preview document (a file problem is `error` set); 400, 404, 408, 413, 429 or 503 as described in the file header.</returns>
    /// <remarks>
    /// Steps:
    /// 1. The project must exist in the caller's tenant and be reachable by the caller, else the common 404.
    /// 2. Count the preview against the user's and tenant's limits (429 PREVIEW_RATE_LIMITED).
    /// 3. Take the gate (429 PREVIEW_BUSY after 5 s), then read the two sections in bounded memory under the upload deadline.
    /// 4. Parse the options (400 with plain messages), then read the file under the parse deadline.
    /// 5. A file problem: write the Error record best effort and answer 200 with `error`.
    /// 6. A table: write the REQUIRED Granted record first (503 and no rows when it cannot be written), then answer 200 with the preview.
    /// </remarks>
    [Audited(GatewayAuditEventTypes.TablePreviewRead, Required = true)]
    [HttpPost("api/v1/projects/{projectId:guid}/table-preview")]
    [Authorize(Policy = AuthorizationPolicyNames.CanAuthorWorkflow)]
    [TablePreviewBodyLimit]
    public async Task<IActionResult> Preview(Guid projectId, CancellationToken cancellationToken)
    {
        var facts = HttpContext.AuditFacts();
        if (_access.UserId is not { } userId
            || await _projects.FindAsync(projectId).ConfigureAwait(false) is null
            || !await _access.CanAccessAsync(projectId, cancellationToken).ConfigureAwait(false))
        {
            facts.Deny(AuditReasonCodes.ProjectNotAccessible);
            return Problem(statusCode: StatusCodes.Status404NotFound, title: "The specified project was not found.");
        }

        if (!_preview.TryAdmit(_access.TenantId, userId))
        {
            facts.Deny("PREVIEW_RATE_LIMITED");
            _logger.LogInformation("Table preview refused for project {ProjectId}: PREVIEW_RATE_LIMITED.", projectId);
            Response.Headers.RetryAfter = "60";
            return Refusal(StatusCodes.Status429TooManyRequests, "PREVIEW_RATE_LIMITED", "Too many previews. Wait a minute and try again.");
        }

        using var lease = await _preview.AcquireAsync(cancellationToken).ConfigureAwait(false);
        if (lease is null)
        {
            facts.Deny("PREVIEW_BUSY");
            _logger.LogInformation("Table preview refused for project {ProjectId}: PREVIEW_BUSY.", projectId);
            Response.Headers.RetryAfter = "5";
            return Refusal(StatusCodes.Status429TooManyRequests, "PREVIEW_BUSY", "Another preview is running. Try again in a few seconds.");
        }

        TablePreviewUpload upload;
        using (var uploadDeadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
        {
            uploadDeadline.CancelAfter(_preview.UploadTimeout);
            try
            {
                upload = await TablePreviewMultipartReader.ReadAsync(Request, uploadDeadline.Token).ConfigureAwait(false);
            }
            catch (TablePreviewUploadException ex)
            {
                facts.Deny(ex.Code);
                _logger.LogInformation("Table preview refused for project {ProjectId}: {Code}.", projectId, ex.Code);
                return Refusal(ex.StatusCode, ex.Code, ex.Message);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                facts.Deny("PREVIEW_UPLOAD_TIMEOUT");
                _logger.LogInformation("Table preview refused for project {ProjectId}: PREVIEW_UPLOAD_TIMEOUT.", projectId);
                return Refusal(StatusCodes.Status408RequestTimeout, "PREVIEW_UPLOAD_TIMEOUT", "The upload took too long.");
            }
        }

        facts.Set("sizeBytes", upload.File.Length);
        var parsed = _preview.ParseOptions(upload.Options.Span);
        if (parsed.Options is null)
        {
            facts.Deny("PREVIEW_OPTIONS_INVALID");
            var problem = ProblemDetailsFactory.CreateProblemDetails(HttpContext, statusCode: StatusCodes.Status400BadRequest, title: "The options are not valid.");
            problem.Extensions["code"] = "PREVIEW_OPTIONS_INVALID";
            problem.Extensions["errors"] = parsed.Errors;
            return new ObjectResult(problem) { StatusCode = StatusCodes.Status400BadRequest };
        }

        var result = _preview.Read(upload.File, parsed.Options, cancellationToken);
        if (result.Facts is not { } read)
        {
            await WriteFileErrorAuditAsync(result.ErrorCode ?? "FILE_INVALID", upload.File.Length).ConfigureAwait(false);
            return Json(result.Json);
        }

        facts.Set("format", read.Format).Set("rowCount", read.RowCount).Set("columnCount", read.ColumnCount).Set("skippedCount", read.SkippedCount);
        await HttpContext.RequireAuditAsync(cancellationToken).ConfigureAwait(false);
        return Json(result.Json);
    }

    /// <summary>Writes the Error record of a file problem, best effort; the answer is never changed by a failure here.</summary>
    /// <param name="code">The file failure code.</param>
    /// <param name="sizeBytes">The file size.</param>
    /// <remarks>Steps: mark the request's facts as handled (the pipeline writes nothing more), build the declared event as an Error with the code as its reason, append it, and log a failure by exception type.</remarks>
    private async Task WriteFileErrorAuditAsync(string code, int sizeBytes)
    {
        var facts = HttpContext.AuditFacts();
        facts.Set("sizeBytes", sizeBytes).Set("errorCode", code);
        facts.Handled = true;
        try
        {
            var metadata = HttpContext.GetEndpoint()!.Metadata.GetMetadata<IAuditedEndpointMetadata>()!;
            var auditEvent = await _auditBuilder.BuildAsync(HttpContext, metadata, StatusCodes.Status500InternalServerError, code, CancellationToken.None).ConfigureAwait(false);
            await _auditWriter.AppendAsync(auditEvent, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError("The table preview Error audit record could not be written ({FailureType}).", ex.GetType().Name);
        }
    }

    /// <summary>The preview document with its fixed headers.</summary>
    private ContentResult Json(string json)
    {
        Response.Headers["X-Content-Type-Options"] = "nosniff";
        Response.Headers.CacheControl = "no-store";
        return new ContentResult { Content = json, ContentType = "application/json; charset=utf-8", StatusCode = StatusCodes.Status200OK };
    }

    /// <summary>A refusal problem document with its machine-readable code.</summary>
    private IActionResult Refusal(int status, string code, string text)
    {
        var problem = ProblemDetailsFactory.CreateProblemDetails(HttpContext, statusCode: status, title: text);
        problem.Extensions["code"] = code;
        return new ObjectResult(problem) { StatusCode = status };
    }
}
