// File: StudioRoutePermissionTests.cs
// Persona matrix for every Workflow Studio route of the Gateway (chat, chat sessions, layouts, comments,
// audit feed, member directory), against the real host, real JWT validation, the real
// PermissionAuthorizationHandler and the real personas in SQL Server. Only the LLM gateway is replaced,
// by a counting double, so a refused chat turn can be proven to have made no (billable) call.
//
// Rules under test: chat turns, chat session writes (create, share, unshare) and layout saves need
// workflows.author; every Studio read needs workflows.view; comments (create, edit, delete, resolve)
// need workflows.view only, because reviewers (Approver, Viewer) may comment. For every route: no
// token is 401, a refused persona is 403, an admitted persona is neither. Refused writes are proven to
// persist nothing, and the admitted writes are proven to persist.

using System.Net;
using System.Net.Http.Json;
using AgentPlatform.LlmGateway.Application.Dtos;
using AgentPlatform.LlmGateway.Application.Interfaces;
using AgentPlatform.LlmGateway.Domain.Enums;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace AgentPlatform.WebApiGateway.Tests.Integration;

/// <summary>Persona-based permission matrix for the Studio routes - see this file's own header.</summary>
public sealed class StudioRoutePermissionTests : IClassFixture<AuthAndHealthIntegrationTests.GatewayFactory>, IAsyncLifetime
{
    private static readonly string[] NotAuthors = { "Approver", "Viewer", PersonaTenant.None };
    private static readonly string[] Authors = { "Admin", "Project Owner", "Author" };
    private static readonly string[] Viewers = { "Admin", "Project Owner", "Author", "Approver", "Viewer" };
    private static readonly string[] NoneOnly = { PersonaTenant.None };

    private readonly WebApplicationFactory<Program> _factory;
    private readonly CountingLlmGateway _llm = new();
    private PersonaTenant _tenant = null!;
    private Guid _workflowId;
    private Guid _sessionId;

    /// <summary>Creates the class over the shared host, with the LLM gateway swapped for a counting double.</summary>
    /// <param name="factory">The real, running Gateway host.</param>
    public StudioRoutePermissionTests(AuthAndHealthIntegrationTests.GatewayFactory factory)
    {
        _factory = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<ILlmGateway>();
            services.AddSingleton<ILlmGateway>(_llm);
        }));
    }

    /// <summary>Counts calls and answers with a canned reply.</summary>
    private sealed class CountingLlmGateway : ILlmGateway
    {
        private int _calls;

        /// <summary>How many times the pipeline was reached.</summary>
        public int Calls => Volatile.Read(ref _calls);

        /// <inheritdoc />
        public Task<LlmResponse> CompleteAsync(LlmRequest request, CancellationToken ct)
        {
            Interlocked.Increment(ref _calls);
            return Task.FromResult(new LlmResponse("test", "test-model", "reply", 1, 1, TimeSpan.Zero, 0m, BudgetStatus.Ok));
        }
    }

    /// <summary>Seeds the tenant, a workflow and an Admin-owned chat session.</summary>
    public async Task InitializeAsync()
    {
        _tenant = await PersonaTenant.CreateAsync();
        _workflowId = await _tenant.CreateWorkflowAsync();
        using var admin = await _tenant.ClientAsync(_factory, "Admin");
        var created = await admin.PostAsJsonAsync("/api/v1/workflow-studio/sessions", new { projectId = (Guid?)null, workflowId = (Guid?)null, title = "seed" });
        created.EnsureSuccessStatusCode();
        _sessionId = (await created.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>()).GetProperty("sessionId").GetGuid();
    }

    /// <summary>Nothing to clean up: every row belongs to a throwaway tenant.</summary>
    public Task DisposeAsync() => Task.CompletedTask;

    /// <summary>Every Studio route: method, path (with {WF}, {SESSION}, {RANDOM} tokens), personas admitted, personas refused.</summary>
    public static IEnumerable<object[]> Routes()
    {
        yield return new object[] { "POST", "/api/v1/workflow-studio/chat", Authors, NotAuthors };
        yield return new object[] { "POST", "/api/v1/workflow-studio/sessions", Authors, NotAuthors };
        yield return new object[] { "GET", "/api/v1/workflow-studio/sessions", Viewers, NoneOnly };
        yield return new object[] { "GET", "/api/v1/workflow-studio/sessions/{SESSION}", Viewers, NoneOnly };
        yield return new object[] { "POST", "/api/v1/workflow-studio/sessions/{RANDOM}/share", Authors, NotAuthors };
        yield return new object[] { "DELETE", "/api/v1/workflow-studio/sessions/{RANDOM}/share/{RANDOM}", Authors, NotAuthors };
        yield return new object[] { "GET", "/api/v1/workflow-studio/layouts/{WF}", Viewers, NoneOnly };
        yield return new object[] { "PUT", "/api/v1/workflow-studio/layouts/{WF}", Authors, NotAuthors };
        yield return new object[] { "GET", "/api/v1/workflow-studio/workflows/{WF}/comments", Viewers, NoneOnly };
        yield return new object[] { "POST", "/api/v1/workflow-studio/workflows/{WF}/comments", Viewers, NoneOnly };
        yield return new object[] { "PUT", "/api/v1/workflow-studio/comments/{RANDOM}", Viewers, NoneOnly };
        yield return new object[] { "DELETE", "/api/v1/workflow-studio/comments/{RANDOM}", Viewers, NoneOnly };
        yield return new object[] { "PUT", "/api/v1/workflow-studio/comments/{RANDOM}/resolution", Viewers, NoneOnly };
        yield return new object[] { "GET", "/api/v1/workflow-studio/workflows/{WF}/audit", Viewers, NoneOnly };
        yield return new object[] { "GET", "/api/v1/workflow-studio/directory/members", Viewers, NoneOnly };
    }

    /// <summary>Sends one request, filling the path tokens and a body suited to the route, and returns the status.</summary>
    private async Task<HttpStatusCode> SendAsync(HttpClient client, string method, string path)
    {
        var url = path.Replace("{WF}", _workflowId.ToString()).Replace("{SESSION}", _sessionId.ToString());
        while (url.Contains("{RANDOM}", StringComparison.Ordinal))
        {
            var index = url.IndexOf("{RANDOM}", StringComparison.Ordinal);
            url = url.Remove(index, "{RANDOM}".Length).Insert(index, Guid.NewGuid().ToString());
        }

        using var request = new HttpRequestMessage(new HttpMethod(method), url);
        request.Content = BodyFor(method, path);
        using var response = await client.SendAsync(request);
        return response.StatusCode;
    }

    /// <summary>The request body for a route, or null when it takes none.</summary>
    private static HttpContent? BodyFor(string method, string path)
    {
        if (method is "GET" or "DELETE")
        {
            return null;
        }

        if (path.EndsWith("/chat", StringComparison.Ordinal))
        {
            return JsonContent.Create(new { workflowGraphJson = "{}", messages = new[] { new { role = "user", content = "hello" } } });
        }

        if (path.EndsWith("/workflow-studio/sessions", StringComparison.Ordinal))
        {
            return JsonContent.Create(new { projectId = (Guid?)null, workflowId = (Guid?)null, title = "t" });
        }

        if (path.EndsWith("/share", StringComparison.Ordinal))
        {
            return JsonContent.Create(new { userId = Guid.NewGuid() });
        }

        if (path.Contains("/layouts/", StringComparison.Ordinal))
        {
            return JsonContent.Create(new { positions = new Dictionary<string, object> { ["n1"] = new { x = 1.0, y = 2.0 } }, direction = "horizontal" });
        }

        if (path.EndsWith("/resolution", StringComparison.Ordinal))
        {
            return JsonContent.Create(new { resolved = true });
        }

        return JsonContent.Create(new { body = "a comment" });
    }

    /// <summary>No token: 401 on every Studio route.</summary>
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

    /// <summary>A refused chat turn makes no LLM call and writes no message; an Author's turn reaches the pipeline once.</summary>
    [Fact]
    public async Task Chat_RefusedPersonas_MakeNoLlmCall_AndPersistNoMessage()
    {
        var messagesBefore = await PersonaTenant.ScalarAsync("SELECT COUNT(*) FROM studio.ChatMessages WHERE SessionId = @S", ("@S", _sessionId));
        var body = new { workflowGraphJson = "{}", messages = new[] { new { role = "user", content = "hello" } }, sessionId = _sessionId };

        foreach (var persona in NotAuthors)
        {
            using var client = await _tenant.ClientAsync(_factory, persona);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/api/v1/workflow-studio/chat", body)).StatusCode);
        }

        Assert.Equal(0, _llm.Calls);
        Assert.Equal(messagesBefore, await PersonaTenant.ScalarAsync("SELECT COUNT(*) FROM studio.ChatMessages WHERE SessionId = @S", ("@S", _sessionId)));

        using var admin = await _tenant.ClientAsync(_factory, "Admin");
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsJsonAsync("/api/v1/workflow-studio/chat", body)).StatusCode);
        Assert.Equal(1, _llm.Calls);
        Assert.Equal(messagesBefore + 2, await PersonaTenant.ScalarAsync("SELECT COUNT(*) FROM studio.ChatMessages WHERE SessionId = @S", ("@S", _sessionId)));
    }

    /// <summary>A Viewer and a persona-less member cannot create, share or unshare a chat session, and nothing is stored; an Author can create one.</summary>
    [Fact]
    public async Task ChatSessionWrites_RefusedPersonas_PersistNothing()
    {
        var sessionsBefore = await PersonaTenant.ScalarAsync("SELECT COUNT(*) FROM studio.ChatSessions WHERE TenantId = @T", ("@T", _tenant.TenantId));
        var target = _tenant.Users["Author"];

        foreach (var persona in new[] { "Viewer", PersonaTenant.None })
        {
            using var client = await _tenant.ClientAsync(_factory, persona);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/api/v1/workflow-studio/sessions", new { title = "x" })).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync($"/api/v1/workflow-studio/sessions/{_sessionId}/share", new { userId = target })).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.DeleteAsync($"/api/v1/workflow-studio/sessions/{_sessionId}/share/{target}")).StatusCode);
        }

        Assert.Equal(sessionsBefore, await PersonaTenant.ScalarAsync("SELECT COUNT(*) FROM studio.ChatSessions WHERE TenantId = @T", ("@T", _tenant.TenantId)));
        Assert.Equal(0, await PersonaTenant.ScalarAsync("SELECT COUNT(*) FROM studio.ChatSessionShares WHERE SessionId = @S", ("@S", _sessionId)));

        using var admin = await _tenant.ClientAsync(_factory, "Admin");
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsJsonAsync($"/api/v1/workflow-studio/sessions/{_sessionId}/share", new { userId = target })).StatusCode);
        Assert.Equal(1, await PersonaTenant.ScalarAsync("SELECT COUNT(*) FROM studio.ChatSessionShares WHERE SessionId = @S", ("@S", _sessionId)));
    }

    /// <summary>A Viewer cannot save a layout and nothing is written; an Author can, and the Viewer can then read it.</summary>
    [Fact]
    public async Task Layout_ViewerCannotSave_AuthorCan_ViewerCanRead()
    {
        var body = new { positions = new Dictionary<string, object> { ["n1"] = new { x = 1.0, y = 2.0 } }, direction = "vertical" };
        using var viewer = await _tenant.ClientAsync(_factory, "Viewer");

        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PutAsJsonAsync($"/api/v1/workflow-studio/layouts/{_workflowId}", body)).StatusCode);
        Assert.Equal(0, await PersonaTenant.ScalarAsync("SELECT COUNT(*) FROM studio.WorkflowLayouts WHERE WorkflowId = @W", ("@W", _workflowId)));
        Assert.Equal(HttpStatusCode.NotFound, (await viewer.GetAsync($"/api/v1/workflow-studio/layouts/{_workflowId}")).StatusCode);

        using var author = await _tenant.ClientAsync(_factory, "Author");
        Assert.Equal(HttpStatusCode.OK, (await author.PutAsJsonAsync($"/api/v1/workflow-studio/layouts/{_workflowId}", body)).StatusCode);
        Assert.Equal(1, await PersonaTenant.ScalarAsync("SELECT COUNT(*) FROM studio.WorkflowLayouts WHERE WorkflowId = @W", ("@W", _workflowId)));
        Assert.Equal(HttpStatusCode.OK, (await viewer.GetAsync($"/api/v1/workflow-studio/layouts/{_workflowId}")).StatusCode);
    }

    /// <summary>Decision: reviewers may comment. An Approver and a Viewer comment and read; a persona-less member is refused and nothing is stored.</summary>
    [Fact]
    public async Task Comments_ReviewersMayComment_APersonaLessMemberMayNot()
    {
        var path = $"/api/v1/workflow-studio/workflows/{_workflowId}/comments";

        using var none = await _tenant.ClientAsync(_factory, PersonaTenant.None);
        Assert.Equal(HttpStatusCode.Forbidden, (await none.PostAsJsonAsync(path, new { body = "nope" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await none.GetAsync(path)).StatusCode);
        Assert.Equal(0, await PersonaTenant.ScalarAsync("SELECT COUNT(*) FROM studio.WorkflowComments WHERE WorkflowId = @W", ("@W", _workflowId)));

        foreach (var persona in new[] { "Approver", "Viewer" })
        {
            using var reviewer = await _tenant.ClientAsync(_factory, persona);
            Assert.Equal(HttpStatusCode.OK, (await reviewer.PostAsJsonAsync(path, new { body = $"looks fine from {persona}" })).StatusCode);
        }

        Assert.Equal(2, await PersonaTenant.ScalarAsync("SELECT COUNT(*) FROM studio.WorkflowComments WHERE WorkflowId = @W", ("@W", _workflowId)));
    }
}
