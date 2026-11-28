// File: TablePreviewBodyLimitAttribute.cs
// Component: WebApiGateway.Api (build-tabular-file-reading, slice T3b; threat note control TF-C23).
// Purpose: the 17 MiB request body limit of the table preview route ONLY, enforced BEFORE the body is read or buffered, and the removal of every form-reading
// part of the MVC pipeline for this action. A resource filter runs before model binding, so an oversized body is refused with 413 without a byte being read.
// It does three things: (1) a declared Content-Length above the limit answers 413 PREVIEW_TOO_LARGE at once (this works under any host, including the
// in-memory test host); (2) it lowers the server's MaxRequestBodySize feature to the limit when the host allows it, so a chunked body with no length is cut
// off by the server too (the multipart reader of the route also counts bytes itself, so the limit holds under any host); (3) it removes the form value
// provider factories, so nothing in MVC can read or spill a form of this request (no IFormFile, no temp file: ASP.NET would otherwise buffer form files
// over 64 KiB to disk).
using AgentPlatform.WebApiGateway.Application.TablePreview;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace AgentPlatform.WebApiGateway.Api.Filters;

/// <summary>Refuses a table preview request body above 17 MiB before it is read, and takes the form pipeline out of the action.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class TablePreviewBodyLimitAttribute : Attribute, IResourceFilter
{
    /// <summary>The machine-readable code of the 413 answer.</summary>
    public const string TooLargeCode = "PREVIEW_TOO_LARGE";

    /// <summary>Runs before model binding.</summary>
    /// <param name="context">The resource executing context.</param>
    /// <remarks>
    /// Steps:
    /// 1. Remove the form, jQuery form and form-file value provider factories of this action (nothing may read the form).
    /// 2. A declared Content-Length above 17 MiB is answered 413 and nothing is read.
    /// 3. Otherwise lower the server's body size limit to 17 MiB when the host allows it.
    /// </remarks>
    public void OnResourceExecuting(ResourceExecutingContext context)
    {
        context.ValueProviderFactories.RemoveType<FormValueProviderFactory>();
        context.ValueProviderFactories.RemoveType<JQueryFormValueProviderFactory>();
        context.ValueProviderFactories.RemoveType<FormFileValueProviderFactory>();

        if (context.HttpContext.Request.ContentLength is { } length && length > TablePreviewOptions.MaxBodyBytes)
        {
            var problem = new ProblemDetails { Status = StatusCodes.Status413PayloadTooLarge, Title = "The upload is larger than 17 MiB." };
            problem.Extensions["code"] = TooLargeCode;
            context.Result = new ObjectResult(problem) { StatusCode = StatusCodes.Status413PayloadTooLarge };
            return;
        }

        var feature = context.HttpContext.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (feature is { IsReadOnly: false })
        {
            feature.MaxRequestBodySize = TablePreviewOptions.MaxBodyBytes;
        }
    }

    /// <summary>Nothing to do after the resource executes.</summary>
    /// <param name="context">The resource executed context.</param>
    public void OnResourceExecuted(ResourceExecutedContext context)
    {
    }
}
