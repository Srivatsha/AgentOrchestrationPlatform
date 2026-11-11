// File: DevEndpointGate.cs
// The single rule for "is this dev-only endpoint served here at all", shared by the dev switch and
// dev listing endpoints. Identical to DevAuthController.IsEnabled: Development, or an explicit
// Auth:EnableDevTokenIssuer=true opt-in. Outside that the endpoint answers 404 as if it did not exist.

using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;

namespace AgentPlatform.WebApiGateway.Api.Auth;

/// <summary>Decides whether dev-only endpoints respond in the current environment.</summary>
public static class DevEndpointGate
{
    /// <summary>Whether dev-only endpoints should respond at all.</summary>
    /// <param name="environment">The host environment.</param>
    /// <param name="configuration">Read for the explicit opt-in.</param>
    /// <returns><c>true</c> in Development, or when <c>Auth:EnableDevTokenIssuer</c> is true.</returns>
    public static bool IsEnabled(IWebHostEnvironment environment, IConfiguration configuration) =>
        environment.IsDevelopment() || configuration.GetValue<bool>("Auth:EnableDevTokenIssuer");
}
