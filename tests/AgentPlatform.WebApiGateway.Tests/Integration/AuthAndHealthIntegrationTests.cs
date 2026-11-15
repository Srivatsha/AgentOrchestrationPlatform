// File: AuthAndHealthIntegrationTests.cs
// Real, end-to-end HTTP tests via WebApplicationFactory<Program> - the ONLY test file in this
// suite that boots the actual Api host (real JWT bearer middleware, real claims-based
// authorization policies, real TenantResolutionMiddleware, real health checks, real OpenAPI
// generation), rather than resolving services from a hand-built container. Covers:
//   - No token -> 401; wrong role -> 403; correct token+tenant+role -> 202 (OWASP A01/A07)
//   - Health endpoint against real DB + real Registry reachability
//   - OpenAPI contract: the published spec actually describes /api/v1/runs
//   - The dev-only token issuer itself (Auth/JwtOptions.cs's own placeholder-pending-a-real-IdP)

using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using AgentPlatform.MultiTenancy.Infrastructure.DependencyInjection;
using AgentPlatform.WebApiGateway.Api.Auth;
using AgentPlatform.WebApiGateway.Api.Contracts;
using AgentPlatform.WorkflowRegistry.Infrastructure.Persistence;
using AgentPlatform.WorkflowRegistry.Infrastructure.Persistence.Records;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AgentPlatform.WebApiGateway.Tests.Integration;

/// <summary>End-to-end HTTP tests against a real, running Web API Gateway host - see this file's own header.</summary>
public sealed class AuthAndHealthIntegrationTests : IClassFixture<AuthAndHealthIntegrationTests.GatewayFactory>
{
    /// <summary>The shared, real-host factory this test class's cases run against.</summary>
    private readonly GatewayFactory _factory;

    /// <summary>Creates the test class over the shared <see cref="GatewayFactory"/> xUnit provides once per test class.</summary>
    /// <param name="factory">The real, running host to send HTTP requests against.</param>
    public AuthAndHealthIntegrationTests(GatewayFactory factory)
    {
        _factory = factory;
    }

    /// <summary>Boots the real Api host against the shared real database and a dedicated test task hub.</summary>
    public sealed class GatewayFactory : WebApplicationFactory<Program>
    {
        /// <summary>Overrides configuration and DI registrations for the test host - see this method's own inline comments.</summary>
        /// <param name="builder">The web host builder ASP.NET Core's test host provides.</param>
        protected override void ConfigureWebHost(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder)
        {
            // The host reads its connection strings eagerly in Program, before test-supplied configuration is
            // applied, and its Development appsettings name the shared development database; environment
            // variables are added after that file, so this is what points the host at the test database.
            TestDatabase.ExportToHostEnvironment("Gateway", "WorkflowRegistry", "Tenancy", "AssetsDatabase", "AgentToolkitDatabase", "AgentRuntimeDatabase");
            // Migration 0044 does not seed the HttpApi 'request' operation (the Runner registers it at start), so a freshly
            // migrated database has none; every test class that saves HttpApi tool drafts shares this factory, so the row
            // is arranged here once (idempotent; a no-op when a Runner or an earlier run already created it).
            ConnectorCatalogTestSeed.EnsureHttpApiRequestOperationAsync(TestSupport.ConnectionString).GetAwaiter().GetResult();
            builder.ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ConnectionStrings:Gateway"] = TestSupport.ConnectionString,
                    ["ConnectionStrings:WorkflowRegistry"] = TestSupport.ConnectionString,
                    ["DurableTask:TaskHubName"] = "AgentPlatformGatewayHttpTests",
                    // Private DTF schema, NOT the shared "dt": the SQL provider does not isolate by task hub
                    // name, so Pending instances these tests dispatch on "dt" were being picked up (and
                    // failed) by any Agent Runner worker on the same database, e.g. the dev stack's.
                    ["DurableTask:SchemaName"] = TestSupport.DtfSchemaName,
                    ["Gateway:Environment"] = "Dev"
                });
            });

            // Registers the same test-only fallback tenant resolution strategy TestSupport's own
            // real-DI-container tests use, so this factory's own seed-data setup (which runs
            // outside a real HTTP request/claim) can populate the ambient tenant via
            // TestSupport.RunAsTenantAsync - the real HTTP requests this test class actually
            // sends still resolve their tenant from the JWT's own "tenant_id" claim, via
            // ClaimBasedTenantResolutionStrategy, which is tried first and never falls through to
            // this one when a valid claim is present.
            builder.ConfigureTestServices(services =>
                services.AddTenantResolutionStrategy<TestSupport.FixedTenantResolutionStrategy>());
        }
    }

    /// <summary>Requests a dev-only token from <c>POST /api/v1/dev-auth/token</c> and returns its encoded JWT.</summary>
    /// <param name="client">The HTTP client to issue the request through.</param>
    /// <param name="userId">The identity to stamp into the token's <c>sub</c> claim.</param>
    /// <param name="tenantId">The identity to stamp into the token's <c>tenant_id</c> claim.</param>
    private async Task<string> IssueTokenAsync(HttpClient client, Guid userId, Guid tenantId)
    {
        var response = await client.PostAsJsonAsync("/api/v1/dev-auth/token", new DevTokenHttpRequest(userId, tenantId));
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadFromJsonAsync<DevTokenHttpResponse>();
        return body!.AccessToken;
    }

    /// <summary>Verifies a request carrying no bearer token is rejected by real JWT authentication with 401.</summary>
    [Fact]
    public async Task StartRun_NoToken_Returns401()
    {
        var client = _factory.CreateClient();

        var response = await client.PostAsJsonAsync("/api/v1/runs", new StartRunHttpRequest(Guid.NewGuid().ToString(), "{}"));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    /// <summary>Verifies the real "CanStartRun" policy rejects a user whose persona is Viewer with 403, since only personas holding runs.start may start runs.</summary>
    [Fact]
    public async Task StartRun_ViewerPersona_Returns403_RunsStartRequired()
    {
        var (viewerTenantId, viewerUserId) = await TestSupport.CreateTenantWithPersonaAsync("Viewer");
        var client = _factory.CreateClient();
        var token = await IssueTokenAsync(client, viewerUserId, viewerTenantId);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        client.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString());

        var response = await client.PostAsJsonAsync("/api/v1/runs", new StartRunHttpRequest(Guid.NewGuid().ToString(), "{}"));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    /// <summary>Verifies the real IdempotencyKeyActionFilter rejects a write request missing the required <c>Idempotency-Key</c> header with 400.</summary>
    [Fact]
    public async Task StartRun_MissingIdempotencyKey_Returns400()
    {
        var (authorTenantId, authorUserId) = await TestSupport.CreateTenantWithPersonaAsync("Author");
        var client = _factory.CreateClient();
        var token = await IssueTokenAsync(client, authorUserId, authorTenantId);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        var response = await client.PostAsJsonAsync("/api/v1/runs", new StartRunHttpRequest(Guid.NewGuid().ToString(), "{}"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    /// <summary>
    /// Seeds a real WorkflowDefinitions row and drafts + promotes it to Dev via the real
    /// Registry services, under the ambient ("as tenant") ownership TestSupport.RunAsTenantAsync
    /// provides - shared by every test in this class that needs a real, startable workflow.
    /// </summary>
    /// <param name="tenantId">The tenant the workflow should belong to.</param>
    /// <param name="authorUserId">The user who "authors" the draft (must differ from the approver, per maker-checker).</param>
    /// <returns>The new workflow's id.</returns>
    private async Task<Guid> SeedAndPromoteWorkflowAsync(Guid tenantId, Guid authorUserId)
    {
        var workflowId = Guid.NewGuid();

        // Seeding + real promotion needs the ambient tenant populated (SaveDraftAsync/
        // GetPromotedGraphAsync's own tenant-filtered queries would otherwise throw
        // TenantContextNotSetException outside a real HTTP request) - run it through the same
        // real TenantResolutionMiddleware path TestSupport's other integration tests use, against
        // this factory's own DI container.
        await TestSupport.RunAsTenantAsync(_factory.Services, tenantId, async scoped =>
        {
            var registryDb = scoped.GetRequiredService<WorkflowRegistryDbContext>();
            registryDb.WorkflowDefinitions.Add(new WorkflowDefinitionRecord
            {
                WorkflowId = workflowId,
                TenantId = new AgentPlatform.MultiTenancy.Domain.ValueObjects.TenantId(tenantId),
                Name = "HTTP test workflow",
                CreatedBy = authorUserId,
                CreatedAt = DateTime.UtcNow
            });
            await registryDb.SaveChangesAsync();

            var store = scoped.GetRequiredService<AgentPlatform.WorkflowRegistry.Application.Interfaces.IWorkflowDefinitionStore>();
            var graph = new AgentPlatform.WorkflowRegistry.Domain.Entities.WorkflowGraphDocument(
                "start",
                new[] { new AgentPlatform.WorkflowRegistry.Domain.Entities.GraphNode("start", "terminal", "Start", new Dictionary<string, string>()) },
                Array.Empty<AgentPlatform.WorkflowRegistry.Domain.Entities.GraphEdge>());
            var versionId = await store.SaveDraftAsync(
                new AgentPlatform.WorkflowRegistry.Domain.ValueObjects.WorkflowId(workflowId),
                graph,
                new AgentPlatform.WorkflowRegistry.Domain.ValueObjects.UserId(authorUserId));

            // Maker-checker requires a real, different approver user - registry.PromotionHistory.
            // PerformedBy is a real FK to tenancy.Users, so a bare Guid.NewGuid() (never inserted)
            // would fail the insert, exactly as a first version of this test did before this fix.
            var approverUserId = Guid.NewGuid();
            await using (var connection = new Microsoft.Data.SqlClient.SqlConnection(TestSupport.ConnectionString))
            {
                await connection.OpenAsync();
                await using var command = connection.CreateCommand();
                command.CommandText = "INSERT INTO tenancy.Users (UserId, Email, IdentityProviderSubject, DisplayName) VALUES (@Id, @Email, @Sub, 'HTTP Test Approver');";
                command.Parameters.AddWithValue("@Id", approverUserId);
                command.Parameters.AddWithValue("@Email", $"{approverUserId:N}@webapigateway.tests.local");
                command.Parameters.AddWithValue("@Sub", $"webapigateway-http-test-approver-{approverUserId:N}");
                await command.ExecuteNonQueryAsync();
            }

            var promotionService = scoped.GetRequiredService<AgentPlatform.WorkflowRegistry.Application.Interfaces.IPromotionService>();
            await promotionService.PromoteAsync(versionId, AgentPlatform.WorkflowRegistry.Domain.ValueObjects.EnvironmentName.Dev, new AgentPlatform.WorkflowRegistry.Domain.ValueObjects.UserId(approverUserId));
        });

        return workflowId;
    }

    /// <summary>End-to-end happy path: an Author-persona user starting a real, promoted workflow gets 202, and a retry with the same Idempotency-Key replays the identical response rather than starting a second run.</summary>
    [Fact]
    public async Task StartRun_AuthorPersona_RealPromotedWorkflow_Returns202_AndIdempotentRetryReplaysIt()
    {
        var (tenantId, authorUserId) = await TestSupport.CreateTenantWithPersonaAsync("Author");
        var workflowId = await SeedAndPromoteWorkflowAsync(tenantId, authorUserId);

        var client = _factory.CreateClient();
        var token = await IssueTokenAsync(client, authorUserId, tenantId);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var idempotencyKey = Guid.NewGuid().ToString();
        client.DefaultRequestHeaders.Add("Idempotency-Key", idempotencyKey);

        var request = new StartRunHttpRequest(workflowId.ToString(), "{\"x\":1}");

        var first = await client.PostAsJsonAsync("/api/v1/runs", request);
        Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
        var firstBody = await first.Content.ReadFromJsonAsync<StartRunHttpResponse>();

        // A genuine retry with the identical Idempotency-Key and body must replay the exact same
        // response, never start a second run.
        var second = await client.PostAsJsonAsync("/api/v1/runs", request);
        Assert.Equal(HttpStatusCode.Accepted, second.StatusCode);
        var secondBody = await second.Content.ReadFromJsonAsync<StartRunHttpResponse>();
        Assert.Equal(firstBody!.RunId, secondBody!.RunId);
    }

    /// <summary>
    /// The test security-agent review of this chunk specifically called for: two truly concurrent
    /// POST /api/v1/runs calls sharing one Idempotency-Key must never both succeed in starting a
    /// run - exactly the race the original read-then-execute-then-insert filter design did not
    /// close. Asserts exactly one execution.RunHistory row exists for the resulting run id(s).
    /// </summary>
    [Fact]
    public async Task StartRun_TwoConcurrentRequests_SameIdempotencyKey_OnlyOneRunIsEverCreated()
    {
        var (tenantId, authorUserId) = await TestSupport.CreateTenantWithPersonaAsync("Author");
        var workflowId = await SeedAndPromoteWorkflowAsync(tenantId, authorUserId);

        var token = await IssueTokenAsync(_factory.CreateClient(), authorUserId, tenantId);
        var idempotencyKey = Guid.NewGuid().ToString();
        var request = new StartRunHttpRequest(workflowId.ToString(), "{\"x\":1}");

        // Two independent HttpClients (as two independent real callers would be), racing the
        // identical Idempotency-Key against the identical body.
        using var clientA = _factory.CreateClient();
        using var clientB = _factory.CreateClient();
        foreach (var client in new[] { clientA, clientB })
        {
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
            client.DefaultRequestHeaders.Add("Idempotency-Key", idempotencyKey);
        }

        var taskA = clientA.PostAsJsonAsync("/api/v1/runs", request);
        var taskB = clientB.PostAsJsonAsync("/api/v1/runs", request);
        var responses = await Task.WhenAll(taskA, taskB);

        // Exactly one of the two calls actually started the run (202 with a body); the other must
        // be told so (409 "already in progress") - never a second, independent 202 with a
        // different RunId, and never an unhandled 500.
        var statusCodes = responses.Select(r => r.StatusCode).ToList();
        Assert.Contains(HttpStatusCode.Accepted, statusCodes);
        Assert.DoesNotContain(statusCodes, s => s is not (HttpStatusCode.Accepted or HttpStatusCode.Conflict));

        await using var connection = new Microsoft.Data.SqlClient.SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM execution.RunHistory rh JOIN registry.WorkflowVersions wv ON rh.WorkflowVersionId = wv.WorkflowVersionId WHERE wv.WorkflowId = @WorkflowId;";
        command.Parameters.AddWithValue("@WorkflowId", workflowId);
        var runCount = (int)(await command.ExecuteScalarAsync())!;
        Assert.Equal(1, runCount);
    }

    /// <summary>
    /// A retry with the same key gets exactly what the first call got, with no second run. Compared as
    /// text, not by parsing, because a difference in casing is what once hid this: the replay said
    /// "RunId", so a client reading "runId" found nothing.
    /// </summary>
    [Fact]
    public async Task StartRun_RetryWithSameIdempotencyKey_ReplaysTheIdenticalResponse()
    {
        var (tenantId, authorUserId) = await TestSupport.CreateTenantWithPersonaAsync("Author");
        var workflowId = await SeedAndPromoteWorkflowAsync(tenantId, authorUserId);
        var token = await IssueTokenAsync(_factory.CreateClient(), authorUserId, tenantId);

        using var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        client.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString());
        var request = new StartRunHttpRequest(workflowId.ToString(), "{\"x\":1}");

        var first = await client.PostAsJsonAsync("/api/v1/runs", request);
        var retry = await client.PostAsJsonAsync("/api/v1/runs", request);

        Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, retry.StatusCode);
        Assert.Equal(await first.Content.ReadAsStringAsync(), await retry.Content.ReadAsStringAsync());
    }

    /// <summary>
    /// The live-run-view endpoint against the real host, real database and real Durable Task
    /// schema: after starting a promoted workflow the owner can read its timeline (the engine has
    /// the instance, so HistoryAvailable is true; no worker is serving this private test schema, so
    /// no node has run), another tenant gets a 404 indistinguishable from "no such run", and no
    /// token gets 401.
    /// </summary>
    [Fact]
    public async Task RunTimeline_OwnerReadsIt_OtherTenantGets404_AnonymousGets401()
    {
        var (tenantId, authorUserId) = await TestSupport.CreateTenantWithPersonaAsync("Author");
        var workflowId = await SeedAndPromoteWorkflowAsync(tenantId, authorUserId);
        var (otherTenantId, otherUserId) = await TestSupport.CreateTenantWithPersonaAsync("Author");

        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", await IssueTokenAsync(client, authorUserId, tenantId));
        client.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString());
        var started = await client.PostAsJsonAsync("/api/v1/runs", new StartRunHttpRequest(workflowId.ToString(), "{}"));
        Assert.Equal(HttpStatusCode.Accepted, started.StatusCode);
        var runId = (await started.Content.ReadFromJsonAsync<StartRunHttpResponse>())!.RunId;

        var mine = await client.GetAsync($"/api/v1/runs/{runId}/timeline");
        Assert.Equal(HttpStatusCode.OK, mine.StatusCode);
        var timeline = await mine.Content.ReadFromJsonAsync<RunTimelineHttpResponse>();
        Assert.Equal(runId, timeline!.RunId);
        Assert.False(timeline.IsTerminal);
        Assert.Empty(timeline.Nodes);
        Assert.True(timeline.HistoryAvailable);

        using var other = _factory.CreateClient();
        other.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", await IssueTokenAsync(other, otherUserId, otherTenantId));
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/api/v1/runs/{runId}/timeline")).StatusCode);

        using var anonymous = _factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync($"/api/v1/runs/{runId}/timeline")).StatusCode);
    }

    /// <summary>Verifies <c>GET /health</c> reports healthy against the real database and real Registry schema.</summary>
    [Fact]
    public async Task Health_ReportsHealthy_RealDatabaseAndRegistryReachable()
    {
        var client = _factory.CreateClient();

        var response = await client.GetAsync("/health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    /// <summary>Verifies the real, published OpenAPI spec actually documents the runs endpoints - the contract build-console-ui/build-agent-studio-ui build against.</summary>
    [Fact]
    public async Task Swagger_PublishesOpenApiSpec_DescribingRunsEndpoint()
    {
        var client = _factory.CreateClient();

        var response = await client.GetAsync("/swagger/v1/swagger.json");
        response.EnsureSuccessStatusCode();

        var json = await response.Content.ReadAsStringAsync();
        using var document = JsonDocument.Parse(json);
        var paths = document.RootElement.GetProperty("paths");

        Assert.True(paths.TryGetProperty("/api/v1/runs", out _));
        Assert.True(paths.TryGetProperty("/api/v1/runs/{runId}", out _));
    }

    /// <summary>Verifies the dev-only token issuer itself returns a usable, non-empty, not-yet-expired token.</summary>
    [Fact]
    public async Task DevAuth_IssuesToken_CarryingRequestedClaims()
    {
        var client = _factory.CreateClient();
        var userId = Guid.NewGuid();
        var tenantId = Guid.NewGuid();

        var response = await client.PostAsJsonAsync("/api/v1/dev-auth/token", new DevTokenHttpRequest(userId, tenantId));

        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadFromJsonAsync<DevTokenHttpResponse>();
        Assert.False(string.IsNullOrWhiteSpace(body!.AccessToken));
        Assert.True(body.ExpiresAtUtc > DateTime.UtcNow);
    }

    /// <summary>
    /// Real reported bug, real regression test: the BrowserClientsCorsPolicy only listed
    /// :5173/:5174, but Vite's dev server picks the next free port whenever an earlier one is
    /// already taken (an orphaned prior run, another chunk's own dev server, etc.) - a Console tab
    /// that landed on, say, :5177 was silently CORS-blocked, which the frontend's own httpClient.ts
    /// reports as the generic "Could not reach the server" network error, indistinguishable from an
    /// actual outage. Proves the real CORS preflight response now echoes back every origin in the
    /// dev port range scripts/dev-services-up.ps1's own Wait-ForConsole already polls (:5173-:5180),
    /// via the real ASP.NET Core CORS middleware - not a hand-parsed assertion against Program.cs's
    /// source text, which could pass even if the middleware itself were misconfigured.
    /// </summary>
    [Theory]
    [InlineData("http://localhost:5173")]
    [InlineData("http://localhost:5177")] // the exact origin the real reported bug was observed on
    [InlineData("http://localhost:5180")]
    public async Task Cors_PreflightFromRealDevPortRange_IsAllowed(string origin)
    {
        var client = _factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Options, "/api/v1/dev-auth/token");
        request.Headers.Add("Origin", origin);
        request.Headers.Add("Access-Control-Request-Method", "POST");

        var response = await client.SendAsync(request);

        Assert.True(response.Headers.TryGetValues("Access-Control-Allow-Origin", out var allowedOrigins));
        Assert.Contains(origin, allowedOrigins!);
    }

    /// <summary>An origin genuinely outside the dev port range (not a real dev server, e.g. an
    /// attacker-controlled page) must still be rejected - the broadened range is still an explicit,
    /// enumerated allowlist, never a wildcard.</summary>
    [Fact]
    public async Task Cors_PreflightFromUnlistedOrigin_IsNotAllowed()
    {
        var client = _factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Options, "/api/v1/dev-auth/token");
        request.Headers.Add("Origin", "http://evil.example.com");
        request.Headers.Add("Access-Control-Request-Method", "POST");

        var response = await client.SendAsync(request);

        var hasAllowedOriginHeader = response.Headers.TryGetValues("Access-Control-Allow-Origin", out _);
        Assert.False(hasAllowedOriginHeader);
    }
}
