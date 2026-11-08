// File: ConnectorCatalogIntegrationTests.cs
// Real, end-to-end HTTP tests for GET /api/v1/connector-catalog via WebApplicationFactory<Program>
// against the real local SQL Server instance (.\SRI/the test database) - per build-agent-studio-ui's
// dispatch brief, Architect decision (3): this endpoint must be covered by a real-DB integration
// test proving the real seeded rows come back, never a fake. The rows asserted here
// (HttpApi/BrowserAutomation/Mainframe3270/Slack and their capabilities) are exactly
// build-data-model-migrations' own dev seed (Scripts/DevSeed/0002_DevConnectorRegistry.sql) - if
// this test passes, the endpoint is reading the real connectors.ConnectorRegistry/
// ConnectorCapabilities tables through the Agent Toolkit's own EfConnectorCatalogStore, not a
// hardcoded list.

using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using AgentPlatform.WebApiGateway.Api.Auth;
using AgentPlatform.WebApiGateway.Api.Contracts;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace AgentPlatform.WebApiGateway.Tests.Integration;

/// <summary>End-to-end HTTP tests for the connector-catalog endpoint against the real, running Web API Gateway host - see this file's own header.</summary>
public sealed class ConnectorCatalogIntegrationTests : IClassFixture<AuthAndHealthIntegrationTests.GatewayFactory>
{
    /// <summary>The shared, real-host factory this test class's cases run against (reuses AuthAndHealthIntegrationTests' own factory - identical real wiring, no need for a second one).</summary>
    private readonly AuthAndHealthIntegrationTests.GatewayFactory _factory;

    /// <summary>Creates the test class over the shared <see cref="AuthAndHealthIntegrationTests.GatewayFactory"/>.</summary>
    /// <param name="factory">The real, running host to send HTTP requests against.</param>
    public ConnectorCatalogIntegrationTests(AuthAndHealthIntegrationTests.GatewayFactory factory)
    {
        _factory = factory;
    }

    /// <summary>Requests a dev-only token, identical to <see cref="AuthAndHealthIntegrationTests"/>'s own helper (duplicated rather than shared across test classes, since it is a three-line HTTP call, not shared production logic).</summary>
    private async Task<string> IssueTokenAsync(HttpClient client, Guid userId, Guid tenantId)
    {
        var response = await client.PostAsJsonAsync("/api/v1/dev-auth/token", new DevTokenHttpRequest(userId, tenantId));
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadFromJsonAsync<DevTokenHttpResponse>();
        return body!.AccessToken;
    }

    /// <summary>Verifies a request carrying no bearer token is rejected with 401 - the catalog is not anonymously readable.</summary>
    [Fact]
    public async Task GetCatalog_NoToken_Returns401()
    {
        var client = _factory.CreateClient();

        var response = await client.GetAsync("/api/v1/connector-catalog");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    /// <summary>
    /// The core proof: a user holding the Viewer persona (the least-privileged persona that holds workflows.view)
    /// gets back the REAL seeded connectors.ConnectorRegistry/ConnectorCapabilities rows - not a
    /// fake, not an empty list. Asserts on the exact rows build-data-model-migrations' own dev
    /// seed script inserts, including a connector with no capabilities (HttpApi) and one with
    /// several (BrowserAutomation), proving both branches of the capability mapping.
    /// </summary>
    [Fact]
    public async Task GetCatalog_ViewerPersona_ReturnsRealSeededConnectorRows()
    {
        var (tenantId, userId) = await TestSupport.CreateTenantWithPersonaAsync("Viewer");
        var client = _factory.CreateClient();
        var token = await IssueTokenAsync(client, userId, tenantId);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        var response = await client.GetAsync("/api/v1/connector-catalog");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<ConnectorCatalogHttpResponse>();
        Assert.NotNull(body);

        var httpApi = Assert.Single(body!.Connectors, c => c.ConnectorType == "HttpApi");
        Assert.Equal("Generic HTTP/REST API", httpApi.DisplayName);
        Assert.Empty(httpApi.Capabilities);

        var browserAutomation = Assert.Single(body.Connectors, c => c.ConnectorType == "BrowserAutomation");
        Assert.Contains("Screenshot", browserAutomation.Capabilities);
        Assert.Contains("ScreenRecording", browserAutomation.Capabilities);
        Assert.Contains("FileUpload", browserAutomation.Capabilities);

        var mainframe = Assert.Single(body.Connectors, c => c.ConnectorType == "Mainframe3270");
        Assert.Contains("ScreenRecording", mainframe.Capabilities);

        var slack = Assert.Single(body.Connectors, c => c.ConnectorType == "Slack");
        Assert.Contains("FileUpload", slack.Capabilities);
    }

    /// <summary>Verifies the real, published OpenAPI spec documents this endpoint too, alongside /api/v1/runs - the contract Studio builds against.</summary>
    [Fact]
    public async Task Swagger_PublishesOpenApiSpec_DescribingConnectorCatalogEndpoint()
    {
        var client = _factory.CreateClient();

        var response = await client.GetAsync("/swagger/v1/swagger.json");
        response.EnsureSuccessStatusCode();

        var json = await response.Content.ReadAsStringAsync();
        using var document = System.Text.Json.JsonDocument.Parse(json);
        var paths = document.RootElement.GetProperty("paths");

        Assert.True(paths.TryGetProperty("/api/v1/connector-catalog", out _));
    }
}
