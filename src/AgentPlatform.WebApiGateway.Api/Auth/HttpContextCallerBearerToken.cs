// File: HttpContextCallerBearerToken.cs
// The Api-layer ICallerBearerToken: reads the bearer token of the request being served, so the
// Gateway's outbound call to the Approvals API presents the CALLER's identity, not one of its own.
// The token has already been validated by the JWT bearer middleware by the time a controller runs;
// this class only hands the same compact string on. It is never logged.

using AgentPlatform.WebApiGateway.Application.Interfaces;

namespace AgentPlatform.WebApiGateway.Api.Auth;

/// <summary>Exposes the current request's bearer token to outbound calls made on the caller's behalf.</summary>
public sealed class HttpContextCallerBearerToken : ICallerBearerToken
{
    private readonly IHttpContextAccessor _accessor;

    /// <summary>Creates the accessor.</summary>
    /// <param name="accessor">The ambient HTTP context accessor.</param>
    public HttpContextCallerBearerToken(IHttpContextAccessor accessor)
    {
        _accessor = accessor;
    }

    /// <inheritdoc />
    public string? Token
    {
        get
        {
            var header = _accessor.HttpContext?.Request.Headers.Authorization.ToString();
            return header is not null && header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
                ? header["Bearer ".Length..].Trim()
                : null;
        }
    }
}
