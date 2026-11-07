// File: ICallerBearerToken.cs
// The bearer token of the request currently being served, so an outbound call to the Approvals API can
// forward the caller's OWN identity instead of presenting one of the Gateway's. The Api layer
// implements it over the request's Authorization header (Infrastructure has no HttpContext); it is
// scoped per request and holds nothing across requests.

namespace AgentPlatform.WebApiGateway.Application.Interfaces;

/// <summary>Gives the current request's validated bearer token to outbound calls made on the caller's behalf.</summary>
public interface ICallerBearerToken
{
    /// <summary>Gets the raw compact token of the current request, or null when there is none.</summary>
    string? Token { get; }
}
