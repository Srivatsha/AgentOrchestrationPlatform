// File: GatewayRouteEnumerationTests.cs
// The Gateway's route-enumeration guard, equivalent to the Registry's. It reads the real host's
// EndpointDataSource and requires every endpoint to be in exactly one of two groups:
//   1. it carries a NAMED permission policy ([Authorize(Policy = ...)]), and a persona matrix test
//      (RunOperationsPermissionTests, StudioRoutePermissionTests, AgentCatalogRoutePermissionTests or LlmSettingsHttpTests) covers it; or
//   2. it is in the explicit allow-list below, each entry with a one-line reason.
// A new route with neither fails this test. The allow-list must equal the set of non-policy routes
// exactly, so a stale entry (a route that gained a policy or was removed) fails too, and the
// service-gated entries must equal the set ServiceGatedWritePermissionTests really exercises.

using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AgentPlatform.WebApiGateway.Tests.Integration;

/// <summary>Guards that every Gateway route is permission-checked or knowingly allow-listed - see this file's header.</summary>
public sealed class GatewayRouteEnumerationTests : IClassFixture<AuthAndHealthIntegrationTests.GatewayFactory>
{
    private const string Open = "Open read: any member of the caller's own tenant; the data is tenant-scoped server-side and carries no run payloads.";
    private const string Gated = "Checked inside the Tier 4 service (it throws the authorization exception, the controller maps it to 403); tested in ServiceGatedWritePermissionTests.";

    /// <summary>Every route without a named policy, with the reason it is allowed. Key is "METHOD route" with every parameter shown as {}.</summary>
    private static readonly Dictionary<string, string> AllowList = new()
    {
        ["POST api/v1/dev-auth/token"] = "Development token issuer: anonymous by design, mints identity-only tokens, only mapped for the dev issuer.",
        ["GET api/v1/dev-auth/users"] = "Development sign-in directory: anonymous by design, answers 404 outside Development; tested in TenantSwitcherTests.",
        ["POST api/v1/dev-auth/switch-tenant"] = "Development tenant switch: needs a valid bearer token and tenancy.TenantUsers membership, 404 outside Development; tested in TenantSwitcherTests.",
        ["GET api/v1/session/tenants"] = "The caller's own tenant memberships: any authenticated user, derived from the validated sub claim only; tested in TenantSwitcherTests.",
        ["ANY health"] = "Health check for the orchestrator and load balancer: anonymous, returns no tenant data.",
        ["GET api/v1/session/me"] = "The caller's own profile and permission codes: any authenticated member; tested in RunOperationsPermissionTests.",
        ["GET api/v1/projects"] = Open,
        ["GET api/v1/projects/{}/members"] = Open,
        ["GET api/v1/queues"] = Open,
        ["GET api/v1/queues/{}/items"] = Open,
        ["GET api/v1/assets"] = Open,
        ["GET api/v1/personas"] = Open,
        ["GET api/v1/personas/assigned/{}"] = Open,
        ["POST api/v1/projects"] = Gated,
        ["PUT api/v1/projects/{}"] = Gated,
        ["POST api/v1/projects/{}/archive"] = Gated,
        ["POST api/v1/projects/{}/restore"] = Gated,
        ["POST api/v1/projects/{}/members"] = Gated,
        ["DELETE api/v1/projects/{}/members/{}"] = Gated,
        ["POST api/v1/queues"] = Gated,
        ["POST api/v1/queues/{}/items"] = Gated,
        ["POST api/v1/queues/{}/items/{}/requeue"] = Gated,
        ["PUT api/v1/assets"] = Gated,
        ["DELETE api/v1/assets/{}"] = Gated,
        ["POST api/v1/personas/assign"] = Gated,
        ["POST api/v1/personas/revoke"] = Gated,
    };

    private readonly AuthAndHealthIntegrationTests.GatewayFactory _factory;

    /// <summary>Creates the class over the shared real host.</summary>
    /// <param name="factory">The real, running Gateway host.</param>
    public GatewayRouteEnumerationTests(AuthAndHealthIntegrationTests.GatewayFactory factory)
    {
        _factory = factory;
    }

    /// <summary>Reduces a route to "METHOD route": no leading slash, no query, every {parameter} or placeholder token shown as {}.</summary>
    private static string Normalize(string method, string route)
    {
        var path = route.Split('?')[0].TrimStart('/');
        path = path.Replace("PLACEHOLDER", "{}", StringComparison.Ordinal)
            .Replace("{WF}", "{}", StringComparison.Ordinal)
            .Replace("{SESSION}", "{}", StringComparison.Ordinal)
            .Replace("{RANDOM}", "{}", StringComparison.Ordinal);
        return $"{method} {Regex.Replace(path, @"\{[^}]+\}", "{}")}";
    }

    /// <summary>Lists every mapped endpoint as (key, hasNamedPolicy), one entry per HTTP method.</summary>
    private List<(string Key, bool HasPolicy)> MappedEndpoints() =>
        _factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .SelectMany(e =>
            {
                var hasPolicy = e.Metadata.GetOrderedMetadata<IAuthorizeData>().Any(a => !string.IsNullOrEmpty(a.Policy));
                var methods = e.Metadata.GetMetadata<Microsoft.AspNetCore.Routing.IHttpMethodMetadata>()?.HttpMethods ?? new List<string>();
                var route = e.RoutePattern.RawText ?? string.Empty;
                return methods.Count == 0
                    ? new[] { (Normalize("ANY", route), hasPolicy) }
                    : methods.Select(m => (Normalize(m, route), hasPolicy)).ToArray();
            })
            .ToList();

    /// <summary>Every mapped route has a named permission policy or is allow-listed, and the allow-list holds nothing else.</summary>
    [Fact]
    public void EveryMappedRoute_HasANamedPermissionPolicy_OrIsAllowListedWithAReason()
    {
        var mapped = MappedEndpoints();

        var withoutPolicy = mapped.Where(m => !m.HasPolicy).Select(m => m.Key).OrderBy(k => k, StringComparer.Ordinal).ToList();
        var allowed = AllowList.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList();
        Assert.Equal(allowed, withoutPolicy);
        Assert.All(AllowList, entry => Assert.False(string.IsNullOrWhiteSpace(entry.Value), $"{entry.Key} has no reason"));
    }

    /// <summary>The persona matrices cover every policy route (no policy route is untested), and nothing else.</summary>
    [Fact]
    public void EveryPolicyRoute_IsCoveredByAPersonaMatrix()
    {
        var policyRoutes = MappedEndpoints().Where(m => m.HasPolicy).Select(m => m.Key).Distinct().OrderBy(k => k, StringComparer.Ordinal).ToList();

        var covered = RunOperationsPermissionTests.Routes().Concat(StudioRoutePermissionTests.Routes()).Concat(AgentCatalogRoutePermissionTests.Routes()).Concat(LlmSettingsHttpTests.Routes()).Concat(AdminUsersHttpTests.Routes())
            .Select(r => Normalize((string)r[0], (string)r[1]))
            .Where(key => !AllowList.ContainsKey(key))
            .Distinct().OrderBy(k => k, StringComparer.Ordinal).ToList();

        Assert.Equal(policyRoutes, covered);
    }

    /// <summary>The service-gated allow-list entries are exactly the routes ServiceGatedWritePermissionTests exercises.</summary>
    [Fact]
    public void ServiceGatedAllowListEntries_AreExactlyThoseTestedOverHttp()
    {
        var gated = AllowList.Where(e => ReferenceEquals(e.Value, Gated)).Select(e => e.Key).OrderBy(k => k, StringComparer.Ordinal).ToList();

        Assert.Equal(ServiceGatedWritePermissionTests.CoveredRoutes.OrderBy(k => k, StringComparer.Ordinal).ToList(), gated);
    }
}
