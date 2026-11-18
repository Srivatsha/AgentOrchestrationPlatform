// File: ImportBodyLimitAttribute.cs
// The 2 MiB body limit of the connector import routes (build-connector-framework, C14). A resource filter runs BEFORE model binding, so an
// oversized body is refused with 413 without being read or parsed. It does two things: it answers 413 at once when the declared
// Content-Length is above the limit (this works under any host, including the in-memory test host, which does not enforce the Kestrel
// feature), and it lowers the host's MaxRequestBodySize feature to the limit when the host exposes a writable one, so a chunked body with
// no Content-Length is cut off by the server as well.

using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace AgentPlatform.WebApiGateway.Api.Filters;

/// <summary>Refuses a request body larger than <see cref="MaxBytes"/> with 413 before model binding.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class ImportBodyLimitAttribute : Attribute, IResourceFilter
{
    /// <summary>The largest accepted request body in bytes (2 MiB).</summary>
    public const long MaxBytes = 2 * 1024 * 1024;

    /// <summary>Runs before model binding.</summary>
    /// <param name="context">The resource executing context.</param>
    /// <remarks>
    /// Steps:
    /// 1. A declared Content-Length above the limit is answered 413 and nothing is read.
    /// 2. Otherwise lower the server's body size limit to the limit when the host allows it (a body with no length is then cut off at 2 MiB).
    /// </remarks>
    public void OnResourceExecuting(ResourceExecutingContext context)
    {
        if (context.HttpContext.Request.ContentLength is { } length && length > MaxBytes)
        {
            context.Result = new ObjectResult(new ProblemDetails { Status = StatusCodes.Status413PayloadTooLarge, Title = "The import body is larger than 2 MiB." })
            {
                StatusCode = StatusCodes.Status413PayloadTooLarge,
            };
            return;
        }

        var feature = context.HttpContext.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (feature is { IsReadOnly: false })
        {
            feature.MaxRequestBodySize = MaxBytes;
        }
    }

    /// <summary>Nothing to do after the resource executes.</summary>
    /// <param name="context">The resource executed context.</param>
    public void OnResourceExecuted(ResourceExecutedContext context)
    {
    }
}
