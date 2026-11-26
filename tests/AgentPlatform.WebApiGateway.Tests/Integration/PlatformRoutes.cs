// File: PlatformRoutes.cs
// Reads every endpoint of the real Platform API host (controllers, Registry and Approvals minimal APIs, health) from the
// EndpointDataSource and decodes each one's DECLARATION: explicitly anonymous, or a caller policy naming the principal kind
// and the permission (or "any authenticated user"). The route-enumeration test and the principal-kind tests both build on
// this single reading, so they can never disagree about what the host actually maps.

namespace AgentPlatform.WebApiGateway.Tests.Integration;

using System.Text.RegularExpressions;

using AgentPlatform.IdentityAccess.Application.Models;
using AgentPlatform.PlatformApi.Security.Authorization;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

/// <summary>One mapped endpoint (one HTTP method) and what it declares.</summary>
/// <param name="Method">The HTTP method, or ANY.</param>
/// <param name="Template">The raw route template.</param>
/// <param name="Key">"METHOD route" with every parameter shown as {} (no leading slash).</param>
/// <param name="Anonymous">Whether the endpoint is explicitly anonymous.</param>
/// <param name="Kinds">The distinct principal kinds its caller policies name.</param>
/// <param name="Permission">The most specific permission code declared, or null.</param>
/// <param name="HasAuthorizeData">Whether the endpoint carries any authorization metadata at all.</param>
/// <param name="AllCallerPolicies">True when every authorize attribute on the endpoint is a well-formed caller policy.</param>
public sealed record RouteInfo(string Method, string Template, string Key, bool Anonymous, IReadOnlyList<PrincipalKind> Kinds, string? Permission, bool HasAuthorizeData, bool AllCallerPolicies)
{
    /// <summary>Gets the single principal kind, or null when none or inconsistent.</summary>
    public PrincipalKind? Kind => Kinds.Count == 1 ? Kinds[0] : null;

    /// <summary>Gets whether it is a user route open to any signed-in user (no persona permission).</summary>
    public bool AuthenticatedOnly => !Anonymous && Kind == PrincipalKind.User && Permission is null;

    /// <summary>Gets the concrete path with a fresh GUID for each route parameter.</summary>
    public string SamplePath => "/" + Regex.Replace(Template.Split('?')[0].TrimStart('/'), @"\{[^}]+\}", _ => Guid.NewGuid().ToString());
}

/// <summary>Reads the host's mapped endpoints.</summary>
public static class PlatformRoutes
{
    /// <summary>Reduces a route to "METHOD route": no leading slash, no query, every {parameter} or placeholder token shown as {}.</summary>
    /// <param name="method">The HTTP method.</param>
    /// <param name="route">The route text.</param>
    /// <returns>The normalized key.</returns>
    public static string Normalize(string method, string route)
    {
        var path = route.Split('?')[0].TrimStart('/');
        path = path.Replace("PLACEHOLDER", "{}", StringComparison.Ordinal)
            .Replace("{WF}", "{}", StringComparison.Ordinal)
            .Replace("{SESSION}", "{}", StringComparison.Ordinal)
            .Replace("{RANDOM}", "{}", StringComparison.Ordinal);
        // A purely numeric segment (e.g. a tool-call index sent as 0) is a route parameter too.
        path = Regex.Replace(path, @"(?<=/)\d+(?=/|$)", "{}");
        return $"{method} {Regex.Replace(path, @"\{[^}]+\}", "{}")}";
    }

    /// <summary>Lists every mapped endpoint, one entry per HTTP method.</summary>
    /// <param name="services">The running host's services.</param>
    /// <returns>The decoded endpoints.</returns>
    public static List<RouteInfo> Describe(IServiceProvider services) =>
        services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .SelectMany(e =>
            {
                var anonymous = e.Metadata.GetMetadata<IAllowAnonymous>() is not null;
                var policies = e.Metadata.GetOrderedMetadata<IAuthorizeData>().Select(a => a.Policy).ToList();
                var kinds = new List<PrincipalKind>();
                string? permission = null;
                var allCaller = policies.Count > 0;
                foreach (var policy in policies)
                {
                    if (CallerPolicy.TryParse(policy, out var kind, out var code))
                    {
                        if (!kinds.Contains(kind))
                        {
                            kinds.Add(kind);
                        }

                        permission ??= code;
                    }
                    else
                    {
                        allCaller = false;
                    }
                }

                var methods = e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? new List<string>();
                var template = e.RoutePattern.RawText ?? string.Empty;
                var names = methods.Count == 0 ? new[] { "ANY" } : methods.ToArray();
                return names.Select(m => new RouteInfo(m, template, Normalize(m, template), anonymous, kinds, permission, policies.Count > 0, allCaller));
            })
            .ToList();
}
