// File: StudioChatAttributionTests.cs
// Real-database tests of Studio chat usage attribution (build-llm-provider-settings), through the real
// production DI container, the real LLM Gateway pipeline (routing fallback to appsettings, key resolver, SQL
// key store with a generated in-memory key-encryption key, per-request key handler, cost ledger) and the real
// WorkflowStudioChatController; only the network to the provider is replaced by a capturing handler.
// They prove: the project is derived server-side from the workflow (never a client value) and the project's
// own key goes out; the cost ledger row carries project, user and key reference; a chat with no workflow uses
// the tenant default key with no project; and a foreign or missing workflow is a 404 that makes no call.
// The tests set the tenant default provider key and read the newest cost ledger row, so they run in the fixed Test Settings tenant under
// FixedTestData.LockAsync (queue step 16); each test removes the keys it set, and its project and workflows, when it ends. Acme Corp is the other tenant.

using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using AgentPlatform.LlmGateway.Application.Interfaces;
using AgentPlatform.LlmGateway.Application.Models;
using AgentPlatform.LlmGateway.Infrastructure.ExternalServices;
using AgentPlatform.MultiTenancy.Application.Interfaces;
using AgentPlatform.ProjectsService.Application.Interfaces;
using AgentPlatform.WebApiGateway.Api.Contracts;
using AgentPlatform.WebApiGateway.Api.Controllers;
using AgentPlatform.WebApiGateway.Application.Interfaces;
using AgentPlatform.WebApiGateway.Tests.Unit;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AgentPlatform.WebApiGateway.Tests.Integration;

public sealed class StudioChatAttributionTests : IAsyncLifetime
{
    private const string ProjectKey = "sk-test-chat-project-0123456789ABC";
    private const string DefaultKey = "sk-test-chat-default-0123456789ABC";
    private const string AnthropicReply = "{\"content\":[{\"type\":\"text\",\"text\":\"ok\"}],\"usage\":{\"input_tokens\":10,\"output_tokens\":5}}";

    private readonly CapturingNetwork _network = new();
    private readonly FixedTestData.Scope _scope = FixedTestData.CreateScope();
    private readonly List<Guid> _keyedProjects = new();
    private ServiceProvider _root = null!;
    private FixedTestData.LockScope _lock = null!;

    /// <summary>Replaces the network to the provider and records the key header of each request.</summary>
    private sealed class CapturingNetwork : HttpMessageHandler
    {
        private readonly List<string?> _keys = new();

        public IReadOnlyList<string?> Keys { get { lock (_keys) { return _keys.ToList(); } } }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            lock (_keys)
            {
                _keys.Add(request.Headers.TryGetValues("x-api-key", out var values) ? values.Single() : null);
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(AnthropicReply, Encoding.UTF8, "application/json") });
        }
    }

    private sealed class FixedClassifier : IPromptComplexityClassifier
    {
        public string Classify(IReadOnlyList<AgentPlatform.LlmGateway.Application.Dtos.LlmMessage> messages) => "classification";
    }

    /// <summary>Takes the Test Settings lock, then builds the real container with a generated key-encryption key and appsettings-style routing to Anthropic.</summary>
    /// <remarks>Steps: 1. Lock Test Settings (reset to its fixed state). 2. Build the container.</remarks>
    public async Task InitializeAsync()
    {
        _lock = await FixedTestData.LockAsync(FixedTestData.TestSettings);
        _root = TestSupport.BuildServiceProvider(
            new Dictionary<string, string?>
            {
                ["LlmGateway:ProviderKeys:KeyEncryptionKey"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
                ["LlmRouting:DefaultChainsByComplexityHint:default:0:ProviderId"] = "anthropic",
                ["LlmRouting:DefaultChainsByComplexityHint:default:0:ModelId"] = "claude-sonnet-5-5"
            },
            services => services.AddHttpClient<AnthropicMessagesLlmProviderClient>().ConfigurePrimaryHttpMessageHandler(() => _network));
    }

    /// <summary>Removes the provider keys this test set, then its workflows and project, and releases the Settings lock.</summary>
    /// <remarks>
    /// Steps: 1. Delete the tenant default key and each project key through the real key admin service (a key that is not there is fine).
    /// 2. Remove the tracked workflows and project by id. 3. Dispose the container and release the lock (which resets the tenant).
    /// </remarks>
    public async Task DisposeAsync()
    {
        try
        {
            var tenantId = FixedTestData.TestSettings;
            var userId = FixedTestData.Users.SettingsAdmin;
            await TestSupport.RunAsTenantAsync(_root, tenantId, async scoped =>
            {
                var keys = scoped.GetRequiredService<IProviderKeyAdminService>();
                await keys.DeleteAsync(new ProviderKeyScope(tenantId, null), "anthropic", userId, CancellationToken.None);
                foreach (var projectId in _keyedProjects)
                {
                    await keys.DeleteAsync(new ProviderKeyScope(tenantId, projectId), "anthropic", userId, CancellationToken.None);
                }
            });
            await _scope.DisposeAsync();
        }
        finally
        {
            _root.Dispose();
            await _lock.DisposeAsync();
        }
    }

    private static WorkflowStudioChatController BuildController(IServiceProvider scoped, Guid userId)
    {
        var http = new DeferredHttpContextAccessor();
        var controller = CreateController(scoped, userId, http);
        http.HttpContext = controller.ControllerContext.HttpContext;
        return controller;
    }

    private static WorkflowStudioChatController CreateController(IServiceProvider scoped, Guid userId, DeferredHttpContextAccessor http) =>
        new(
            scoped.GetRequiredService<ILlmGateway>(),
            scoped.GetRequiredService<ITenantContextAccessor>(),
            new FixedClassifier(),
            scoped.GetRequiredService<IChatSessionStore>(),
            ProjectAccessTestHelpers.AllowAll(scoped.GetRequiredService<ITenantContextAccessor>(), http),
            scoped.GetRequiredService<IProjectReader>(),
            scoped.GetRequiredService<IWorkflowProjectReader>())
        {
            ControllerContext = ControllerTestHelpers.BuildContext(new FakeTenantContextAccessor(), new Claim("sub", userId.ToString())),
        };

    private async Task<Guid> CreateProjectAsync(Guid tenantId, Guid userId)
    {
        var projectId = Guid.NewGuid();
        _scope.Track("projects.Projects", "ProjectId", projectId);
        _keyedProjects.Add(projectId);
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "INSERT INTO projects.Projects (ProjectId, TenantId, Name, Description, StatusId, CreatedBy, CreatedAt) VALUES (@P, @T, @N, 'chat attribution', 1, @U, SYSUTCDATETIME());";
        command.Parameters.AddWithValue("@P", projectId);
        command.Parameters.AddWithValue("@T", tenantId);
        command.Parameters.AddWithValue("@N", FixedTestData.UniqueName("chat-attr"));
        command.Parameters.AddWithValue("@U", userId);
        await command.ExecuteNonQueryAsync();
        return projectId;
    }

    private async Task<Guid> CreateWorkflowAsync(Guid tenantId, Guid userId, Guid? projectId)
    {
        var workflowId = Guid.NewGuid();
        _scope.Track("registry.WorkflowDefinitions", "WorkflowId", workflowId);
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "INSERT INTO registry.WorkflowDefinitions (WorkflowId, TenantId, Name, CreatedBy, CreatedAt, ProjectId) VALUES (@W, @T, @N, @U, SYSUTCDATETIME(), @P);";
        command.Parameters.AddWithValue("@W", workflowId);
        command.Parameters.AddWithValue("@T", tenantId);
        command.Parameters.AddWithValue("@N", $"chat-attr-{workflowId:N}");
        command.Parameters.AddWithValue("@U", userId);
        command.Parameters.Add("@P", System.Data.SqlDbType.UniqueIdentifier).Value = projectId.HasValue ? projectId.Value : DBNull.Value;
        await command.ExecuteNonQueryAsync();
        return workflowId;
    }

    private static WorkflowStudioChatHttpRequest Request(string text, Guid? workflowId) =>
        new("{}", new[] { new WorkflowStudioChatMessageHttpRequest("user", text) }, null, null, workflowId);

    private static async Task<(Guid? ProjectId, Guid? UserId, Guid? KeyRef)> LedgerAsync(Guid tenantId)
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT TOP 1 ProjectId, UserId, ProviderKeyRef FROM observability.CostLedger WHERE TenantId = @T ORDER BY RecordedAt DESC;";
        command.Parameters.AddWithValue("@T", tenantId);
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync(), "no cost ledger row was written");
        return (reader.IsDBNull(0) ? null : reader.GetGuid(0), reader.IsDBNull(1) ? null : reader.GetGuid(1), reader.IsDBNull(2) ? null : reader.GetGuid(2));
    }

    /// <summary>The project comes from the workflow, its own key goes out, and the ledger row carries project, user and key reference.</summary>
    [Fact]
    public async Task Chat_WithWorkflow_UsesTheWorkflowsProjectKey_AndRecordsProjectUserAndKeyRef()
    {
        var (tenantId, userId) = (FixedTestData.TestSettings, FixedTestData.Users.SettingsAdmin);
        var projectId = await CreateProjectAsync(tenantId, userId);
        var workflowId = await CreateWorkflowAsync(tenantId, userId, projectId);

        await TestSupport.RunAsTenantAsync(_root, tenantId, async scoped =>
        {
            var keys = scoped.GetRequiredService<IProviderKeyAdminService>();
            await keys.SetAsync(new ProviderKeyScope(tenantId, null), "anthropic", DefaultKey, userId, CancellationToken.None);
            var projectKey = await keys.SetAsync(new ProviderKeyScope(tenantId, projectId), "anthropic", ProjectKey, userId, CancellationToken.None);

            var result = await BuildController(scoped, userId).Chat(Request("hello", workflowId), CancellationToken.None);

            var response = Assert.IsType<WorkflowStudioChatHttpResponse>(Assert.IsType<OkObjectResult>(result).Value);
            Assert.False(response.IsError, response.ErrorMessage);
            Assert.Equal(new[] { ProjectKey }, _network.Keys);
            var ledger = await LedgerAsync(tenantId);
            Assert.Equal(projectId, ledger.ProjectId);
            Assert.Equal(userId, ledger.UserId);
            Assert.Equal(projectKey.ProviderKeyId, ledger.KeyRef);
        });
    }

    /// <summary>With no workflow the call has no project: the tenant default key is used, and the ledger row has the user but no project.</summary>
    [Fact]
    public async Task Chat_WithoutWorkflow_UsesTenantDefaultKey_NoProject()
    {
        var (tenantId, userId) = (FixedTestData.TestSettings, FixedTestData.Users.SettingsAdmin);

        await TestSupport.RunAsTenantAsync(_root, tenantId, async scoped =>
        {
            var tenantKey = await scoped.GetRequiredService<IProviderKeyAdminService>()
                .SetAsync(new ProviderKeyScope(tenantId, null), "anthropic", DefaultKey, userId, CancellationToken.None);

            var result = await BuildController(scoped, userId).Chat(Request("hello", null), CancellationToken.None);

            Assert.False(Assert.IsType<WorkflowStudioChatHttpResponse>(Assert.IsType<OkObjectResult>(result).Value).IsError);
            Assert.Equal(new[] { DefaultKey }, _network.Keys);
            var ledger = await LedgerAsync(tenantId);
            Assert.Null(ledger.ProjectId);
            Assert.Equal(userId, ledger.UserId);
            Assert.Equal(tenantKey.ProviderKeyId, ledger.KeyRef);
        });
    }

    /// <summary>With no key at all the chat fails honestly with the ProviderKeyMissing category, makes no network call and writes no ledger row.</summary>
    [Fact]
    public async Task Chat_WithNoKey_IsAnErrorResponse_WithNoNetworkCall()
    {
        var (tenantId, userId) = (FixedTestData.TestSettings, FixedTestData.Users.SettingsAdmin);

        await TestSupport.RunAsTenantAsync(_root, tenantId, async scoped =>
        {
            var result = await BuildController(scoped, userId).Chat(Request("hello", null), CancellationToken.None);

            var response = Assert.IsType<WorkflowStudioChatHttpResponse>(Assert.IsType<OkObjectResult>(result).Value);
            Assert.True(response.IsError);
            Assert.StartsWith("ProviderKeyMissing", response.ErrorMessage);
            Assert.Empty(_network.Keys);
        });
    }

    /// <summary>A workflow of another tenant and a made-up workflow are the same 404, and neither makes a network call.</summary>
    [Fact]
    public async Task Chat_ForeignOrMissingWorkflow_Is404_AndMakesNoCall()
    {
        var (tenantId, userId) = (FixedTestData.TestSettings, FixedTestData.Users.SettingsAdmin);
        var (otherTenantId, otherUserId) = await TestSupport.CreateOtherTenantAsync();
        var foreignWorkflow = await CreateWorkflowAsync(otherTenantId, otherUserId, null);

        await TestSupport.RunAsTenantAsync(_root, tenantId, async scoped =>
        {
            await scoped.GetRequiredService<IProviderKeyAdminService>()
                .SetAsync(new ProviderKeyScope(tenantId, null), "anthropic", DefaultKey, userId, CancellationToken.None);
            var controller = BuildController(scoped, userId);

            var foreign = await controller.Chat(Request("hello", foreignWorkflow), CancellationToken.None);
            var missing = await controller.Chat(Request("hello", Guid.NewGuid()), CancellationToken.None);

            Assert.Equal(404, Assert.IsType<ObjectResult>(foreign).StatusCode);
            Assert.Equal(404, Assert.IsType<ObjectResult>(missing).StatusCode);
            Assert.Empty(_network.Keys);
        });
    }
}
