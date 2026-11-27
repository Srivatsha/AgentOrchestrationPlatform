// File: ConnectionWizardRoutePermissionTests.cs
// The persona matrix of the connection wizard's authoring routes (build-connection-wizard part A2; controls W17 to W19): every route of ConnectionWizardController and the import-by-URL
// routes of ConnectorDefinitionsController is covered, so PlatformRouteEnumerationTests can prove no policy route is untested. Reads need agents.view (every persona with a role);
// the save, submit, withdraw, import and test routes need connectors.manage (Admin only, migration 0045) and approve needs connectors.publish (Admin and, since 0062, Approver); draft tool generation needs
// tools.manage (Admin, Project Owner, Author). No token is 401 everywhere; a persona without the permission is 403; a persona holding it gets past authorization.

using System.Net;
using System.Text;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace AgentPlatform.WebApiGateway.Tests.Integration;

/// <summary>The persona matrix of the wizard routes.</summary>
public sealed class ConnectionWizardRoutePermissionTests : IClassFixture<AuthAndHealthIntegrationTests.GatewayFactory>, IAsyncLifetime
{
    private static readonly string[] Everyone = { "Admin", "Project Owner", "Author", "Approver", "Viewer" };
    private static readonly string[] NoneOnly = { PersonaTenant.None };
    private static readonly string[] AdminOnly = { "Admin" };
    private static readonly string[] NotAdmin = { "Project Owner", "Author", "Approver", "Viewer", PersonaTenant.None };
    private static readonly string[] ToolManagers = { "Admin", "Project Owner", "Author" };
    private static readonly string[] NotToolManagers = { "Approver", "Viewer", PersonaTenant.None };

    // Migration 0062: the Approver persona holds connectors.publish (approve) but never connectors.manage.
    private static readonly string[] AdminAndApprover = { "Admin", "Approver" };
    private static readonly string[] NotAdminOrApprover = { "Project Owner", "Author", "Viewer", PersonaTenant.None };

    private readonly WebApplicationFactory<Program> _factory;
    private PersonaTenant _tenant = null!;

    /// <summary>Creates the class over the shared real host.</summary>
    /// <param name="factory">The real, running Gateway host.</param>
    public ConnectionWizardRoutePermissionTests(AuthAndHealthIntegrationTests.GatewayFactory factory) => _factory = factory;

    /// <summary>Seeds the tenant with one user per persona.</summary>
    public async Task InitializeAsync() => _tenant = await PersonaTenant.CreateAsync();

    /// <summary>Nothing to clean up: every row belongs to a throwaway tenant.</summary>
    public Task DisposeAsync() => Task.CompletedTask;

    /// <summary>Every wizard route: method, path ({RANDOM} tokens), personas admitted, personas refused.</summary>
    public static IEnumerable<object[]> Routes()
    {
        yield return new object[] { "GET", "/api/v1/connection-types", Everyone, NoneOnly };
        yield return new object[] { "GET", "/api/v1/connections/{RANDOM}/submission", Everyone, NoneOnly };
        yield return new object[] { "GET", "/api/v1/connections/submissions/{RANDOM}", Everyone, NoneOnly };
        yield return new object[] { "POST", "/api/v1/connections/wizard", AdminOnly, NotAdmin };
        yield return new object[] { "PUT", "/api/v1/connections/{RANDOM}/wizard", AdminOnly, NotAdmin };
        yield return new object[] { "POST", "/api/v1/connections/{RANDOM}/submit", AdminOnly, NotAdmin };
        yield return new object[] { "POST", "/api/v1/connections/submissions/{RANDOM}/approve", AdminAndApprover, NotAdminOrApprover };
        yield return new object[] { "POST", "/api/v1/connections/submissions/{RANDOM}/withdraw", AdminOnly, NotAdmin };
        yield return new object[] { "POST", "/api/v1/connections/{RANDOM}/draft-tools", ToolManagers, NotToolManagers };
        yield return new object[] { "POST", "/api/v1/connector-definitions/import/preview", AdminOnly, NotAdmin };
        yield return new object[] { "POST", "/api/v1/connector-definitions/import/url", AdminOnly, NotAdmin };
        yield return new object[] { "GET", "/api/v1/connector-definitions/import/url/{RANDOM}", AdminOnly, NotAdmin };
        yield return new object[] { "POST", "/api/v1/connector-definitions/import/url/{RANDOM}/accept", AdminOnly, NotAdmin };

        // build-connection-wizard part B (W39, W40): the relational details and the Test and Discover jobs.
        yield return new object[] { "GET", "/api/v1/connections/{RANDOM}/revisions/{RANDOM}/relational-details", Everyone, NoneOnly };
        yield return new object[] { "PUT", "/api/v1/connections/{RANDOM}/draft/relational-details", AdminOnly, NotAdmin };
        yield return new object[] { "POST", "/api/v1/connections/{RANDOM}/relational-jobs", AdminOnly, NotAdmin };
        yield return new object[] { "GET", "/api/v1/connections/{RANDOM}/relational-jobs/{RANDOM}", Everyone, NoneOnly };

        // build-project-connections-b B3a (D3, D4): the Data tab routes and the query tests. Reads of data items need agents.view; every write, the pure check and the query tests need connectors.manage (Admin only).
        yield return new object[] { "GET", "/api/v1/connections/{RANDOM}/data-items", Everyone, NoneOnly };
        yield return new object[] { "POST", "/api/v1/connections/{RANDOM}/queries/check", AdminOnly, NotAdmin };
        yield return new object[] { "PUT", "/api/v1/connections/{RANDOM}/data-items/queries", AdminOnly, NotAdmin };
        yield return new object[] { "POST", "/api/v1/connections/{RANDOM}/data-items/tables", AdminOnly, NotAdmin };
        yield return new object[] { "DELETE", "/api/v1/connections/{RANDOM}/data-items/{RANDOM}", AdminOnly, NotAdmin };
        yield return new object[] { "POST", "/api/v1/connections/{RANDOM}/query-tests", AdminOnly, NotAdmin };
        yield return new object[] { "GET", "/api/v1/connections/{RANDOM}/query-tests/{RANDOM}", AdminOnly, NotAdmin };
    }

    /// <summary>Replaces every {RANDOM} token of a path with a new GUID.</summary>
    private static string Fill(string path)
    {
        while (path.Contains("{RANDOM}", StringComparison.Ordinal))
        {
            var index = path.IndexOf("{RANDOM}", StringComparison.Ordinal);
            path = path.Remove(index, "{RANDOM}".Length).Insert(index, Guid.NewGuid().ToString());
        }

        return path;
    }

    /// <summary>Sends the request (an empty JSON body for POST and PUT) and returns only the status.</summary>
    private static async Task<HttpStatusCode> SendAsync(HttpClient client, string method, string path)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), Fill(path));
        if (method is "POST" or "PUT")
        {
            request.Content = new StringContent("{}", Encoding.UTF8, "application/json");
        }

        using var response = await client.SendAsync(request);
        return response.StatusCode;
    }

    /// <summary>No token is 401 on every wizard route.</summary>
    [Theory]
    [MemberData(nameof(Routes))]
    public async Task NoToken_Is401(string method, string path, string[] admitted, string[] refused)
    {
        _ = admitted;
        _ = refused;
        using var client = await _tenant.ClientAsync(_factory, null);
        Assert.Equal(HttpStatusCode.Unauthorized, await SendAsync(client, method, path));
    }

    /// <summary>A persona without the route's permission is 403.</summary>
    [Theory]
    [MemberData(nameof(Routes))]
    public async Task RefusedPersonas_Are403(string method, string path, string[] admitted, string[] refused)
    {
        _ = admitted;
        foreach (var persona in refused)
        {
            using var client = await _tenant.ClientAsync(_factory, persona);
            Assert.Equal(HttpStatusCode.Forbidden, await SendAsync(client, method, path));
        }
    }

    /// <summary>A persona holding the permission gets past authorization (neither 401 nor 403).</summary>
    [Theory]
    [MemberData(nameof(Routes))]
    public async Task AdmittedPersonas_ReachTheController(string method, string path, string[] admitted, string[] refused)
    {
        _ = refused;
        foreach (var persona in admitted)
        {
            using var client = await _tenant.ClientAsync(_factory, persona);
            var status = await SendAsync(client, method, path);
            Assert.NotEqual(HttpStatusCode.Unauthorized, status);
            Assert.NotEqual(HttpStatusCode.Forbidden, status);
        }
    }
}
