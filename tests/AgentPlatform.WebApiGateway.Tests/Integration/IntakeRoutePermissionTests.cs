// File: IntakeRoutePermissionTests.cs
// The persona matrix of the email intake routes (build-email-intake; controls EI-C37, EI-C39): every route of IntakesController is covered, so PlatformRouteEnumerationTests
// proves no policy route is untested. Reads need workflows.view (intakes) or agents.view (mailbox details and jobs): every persona with a role. Intake writes need
// intake.manage (Admin only, migration 0059, Q3); the mailbox details and job requests need connectors.manage (Admin only). No token is 401 everywhere; a persona
// without the permission is 403; a persona holding it gets past authorization (random ids then reach the service's single 404).

using System.Net;
using System.Text;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace AgentPlatform.WebApiGateway.Tests.Integration;

/// <summary>EI-C39: persona matrix of the intake routes (IntakeHttpTests.PersonaMatrix).</summary>
public sealed class IntakeRoutePermissionTests : IClassFixture<AuthAndHealthIntegrationTests.GatewayFactory>, IAsyncLifetime
{
    private static readonly string[] Everyone = { "Admin", "Project Owner", "Author", "Approver", "Viewer" };
    private static readonly string[] NoneOnly = { PersonaTenant.None };
    private static readonly string[] AdminOnly = { "Admin" };
    private static readonly string[] NotAdmin = { "Project Owner", "Author", "Approver", "Viewer", PersonaTenant.None };

    private readonly WebApplicationFactory<Program> _factory;
    private PersonaTenant _tenant = null!;

    /// <summary>Creates the class.</summary>
    /// <param name="factory">The shared host.</param>
    public IntakeRoutePermissionTests(AuthAndHealthIntegrationTests.GatewayFactory factory) => _factory = factory;

    /// <inheritdoc/>
    public async Task InitializeAsync() => _tenant = await PersonaTenant.CreateAsync();

    /// <inheritdoc/>
    public Task DisposeAsync() => Task.CompletedTask;

    /// <summary>The routes with the personas admitted and refused.</summary>
    /// <returns>The rows.</returns>
    public static IEnumerable<object[]> Routes()
    {
        yield return new object[] { "GET", "/api/v1/projects/{RANDOM}/intakes", Everyone, NoneOnly };
        yield return new object[] { "POST", "/api/v1/projects/{RANDOM}/intakes", AdminOnly, NotAdmin };
        yield return new object[] { "GET", "/api/v1/projects/{RANDOM}/intakes/{RANDOM}", Everyone, NoneOnly };
        yield return new object[] { "PUT", "/api/v1/projects/{RANDOM}/intakes/{RANDOM}", AdminOnly, NotAdmin };
        yield return new object[] { "DELETE", "/api/v1/projects/{RANDOM}/intakes/{RANDOM}", AdminOnly, NotAdmin };
        yield return new object[] { "POST", "/api/v1/projects/{RANDOM}/intakes/{RANDOM}/start", AdminOnly, NotAdmin };
        yield return new object[] { "POST", "/api/v1/projects/{RANDOM}/intakes/{RANDOM}/stop", AdminOnly, NotAdmin };
        yield return new object[] { "GET", "/api/v1/projects/{RANDOM}/intakes/{RANDOM}/messages", Everyone, NoneOnly };
        yield return new object[] { "GET", "/api/v1/connections/{RANDOM}/revisions/{RANDOM}/mailbox-details", Everyone, NoneOnly };
        yield return new object[] { "PUT", "/api/v1/connections/{RANDOM}/draft/mailbox-details", AdminOnly, NotAdmin };
        yield return new object[] { "POST", "/api/v1/connections/{RANDOM}/mailbox-jobs", AdminOnly, NotAdmin };
        yield return new object[] { "GET", "/api/v1/connections/{RANDOM}/mailbox-jobs/{RANDOM}", Everyone, NoneOnly };
    }

    /// <summary>No token: 401 on every route.</summary>
    [Theory]
    [MemberData(nameof(Routes))]
    public async Task NoToken_Is401(string method, string path, string[] admitted, string[] refused)
    {
        _ = admitted;
        _ = refused;
        using var client = await _tenant.ClientAsync(_factory, null);
        Assert.Equal(HttpStatusCode.Unauthorized, await SendAsync(client, method, path));
    }

    /// <summary>A persona without the permission: 403.</summary>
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

    /// <summary>A persona holding the permission reaches the controller (random ids: the service answers its single 404 or a 400); a server error fails the test (QA-H2).</summary>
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
            Assert.True((int)status < 500, $"{method} {path} as {persona} answered {(int)status}");
            Assert.Contains(status, new[] { HttpStatusCode.NotFound, HttpStatusCode.BadRequest });
        }
    }

    /// <summary>Replaces each {RANDOM} with a fresh Guid.</summary>
    private static string Fill(string path)
    {
        while (path.Contains("{RANDOM}", StringComparison.Ordinal))
        {
            var index = path.IndexOf("{RANDOM}", StringComparison.Ordinal);
            path = path.Remove(index, "{RANDOM}".Length).Insert(index, Guid.NewGuid().ToString());
        }

        return path;
    }

    /// <summary>Sends one request with an empty JSON body for writes.</summary>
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
}
