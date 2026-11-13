// File: WorkflowStudioChatSessionAccessTests.cs
// Real-database tests for two Agent Studio chat-session rules added alongside the chat-panel UI:
//  1. SECURITY: WorkflowStudioChatController.Chat must refuse (404) a SessionId the caller neither
//     owns nor has been shared - previously it appended into ANY session id it was handed.
//  2. ListSessionsAsync's workflowId filter, which scopes the panel's session switcher to the
//     workflow that is open.
// The store is the real EfChatSessionStore over the real dev database via production DI; only the
// LLM gateway is a small in-process double (a real provider call is neither deterministic nor free).

using System.Security.Claims;
using AgentPlatform.LlmGateway.Application.Dtos;
using AgentPlatform.LlmGateway.Domain.Enums;
using AgentPlatform.LlmGateway.Application.Interfaces;
using AgentPlatform.MultiTenancy.Application.Interfaces;
using AgentPlatform.WebApiGateway.Api.Contracts;
using AgentPlatform.WebApiGateway.Api.Controllers;
using AgentPlatform.WebApiGateway.Application.Interfaces;
using AgentPlatform.WebApiGateway.Tests.Unit;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AgentPlatform.WebApiGateway.Tests.Integration;

/// <summary>See this file's header.</summary>
public sealed class WorkflowStudioChatSessionAccessTests : IAsyncLifetime
{
    private ServiceProvider _root = null!;

    /// <inheritdoc />
    public Task InitializeAsync()
    {
        _root = TestSupport.BuildServiceProvider();
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task DisposeAsync()
    {
        _root.Dispose();
        return Task.CompletedTask;
    }

    /// <summary>Counts calls so tests can prove a rejected request never reaches the (billable) LLM.</summary>
    private sealed class CountingLlmGateway : ILlmGateway
    {
        public int Calls { get; private set; }

        /// <inheritdoc />
        public Task<LlmResponse> CompleteAsync(LlmRequest request, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult(new LlmResponse("test", "test-model", "assistant reply", 1, 1, TimeSpan.Zero, 0m, BudgetStatus.Ok));
        }
    }

    private sealed class FixedClassifier : IPromptComplexityClassifier
    {
        /// <inheritdoc />
        public string Classify(IReadOnlyList<LlmMessage> messages) => "classification";
    }

    /// <summary>Creates a second real user, so access rules can be tested between two people.</summary>
    private static async Task<Guid> CreateAdditionalUserAsync()
    {
        var userId = Guid.NewGuid();
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync().ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "INSERT INTO tenancy.Users (UserId, Email, IdentityProviderSubject, DisplayName) VALUES (@UserId, @Email, @Subject, 'ChatAccess Test User');";
        command.Parameters.AddWithValue("@UserId", userId);
        command.Parameters.AddWithValue("@Email", $"{userId:N}@chataccess.tests.local");
        command.Parameters.AddWithValue("@Subject", $"chataccess-test-{userId:N}");
        await command.ExecuteNonQueryAsync().ConfigureAwait(false);
        return userId;
    }

    /// <summary>Inserts a real registry.WorkflowDefinitions row - studio.ChatSessions.WorkflowId is a real FK, so a session can only be scoped to a workflow that exists.</summary>
    private static async Task<Guid> CreateWorkflowAsync(Guid tenantId, Guid authorUserId)
    {
        var workflowId = Guid.NewGuid();
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync().ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "INSERT INTO registry.WorkflowDefinitions (WorkflowId, TenantId, Name, CreatedBy) VALUES (@WorkflowId, @TenantId, @Name, @CreatedBy);";
        command.Parameters.AddWithValue("@WorkflowId", workflowId);
        command.Parameters.AddWithValue("@TenantId", tenantId);
        command.Parameters.AddWithValue("@Name", $"chat-access-{workflowId:N}");
        command.Parameters.AddWithValue("@CreatedBy", authorUserId);
        await command.ExecuteNonQueryAsync().ConfigureAwait(false);
        return workflowId;
    }

    /// <summary>Builds the controller as a given user, so the identity comes from claims as in production.</summary>
    private static WorkflowStudioChatController BuildController(IServiceProvider scoped, Guid callerUserId, CountingLlmGateway gateway)
    {
        var http = new DeferredHttpContextAccessor();
        var controller = new WorkflowStudioChatController(
            gateway,
            scoped.GetRequiredService<ITenantContextAccessor>(),
            new FixedClassifier(),
            scoped.GetRequiredService<IChatSessionStore>(),
            ProjectAccessTestHelpers.AllowAll(scoped.GetRequiredService<ITenantContextAccessor>(), http))
        {
            ControllerContext = ControllerTestHelpers.BuildContext(new FakeTenantContextAccessor(), new Claim("sub", callerUserId.ToString())),
        };
        http.HttpContext = controller.ControllerContext.HttpContext;
        return controller;
    }

    /// <summary>Builds a chat request for a session.</summary>
    private static WorkflowStudioChatHttpRequest Request(Guid sessionId, string text) =>
        new("{}", new[] { new WorkflowStudioChatMessageHttpRequest("user", text) }, null, sessionId);

    /// <summary>A stranger who knows a session id must get 404, must not write into the transcript, and must not trigger an LLM call.</summary>
    [Fact]
    public async Task Chat_SessionOwnedBySomeoneElse_Returns404_AndWritesNothing()
    {
        var (tenantId, ownerUserId) = await TestSupport.CreateTestTenantAsync();
        var strangerUserId = await CreateAdditionalUserAsync();

        await TestSupport.RunAsTenantAsync(_root, tenantId, async scoped =>
        {
            var store = scoped.GetRequiredService<IChatSessionStore>();
            var sessionId = await store.CreateSessionAsync(tenantId, ownerUserId, null, null, "Private", CancellationToken.None);
            var gateway = new CountingLlmGateway();

            var result = await BuildController(scoped, strangerUserId, gateway).Chat(Request(sessionId, "injected"), CancellationToken.None);

            var problem = Assert.IsType<ObjectResult>(result);
            Assert.Equal(404, problem.StatusCode);
            Assert.Equal(0, gateway.Calls);
            var detail = await store.GetSessionAsync(sessionId, tenantId, ownerUserId, CancellationToken.None);
            Assert.Empty(detail!.Messages);
        });
    }

    /// <summary>The owner can chat into their own session, and both turns are persisted.</summary>
    [Fact]
    public async Task Chat_SessionOwnedByCaller_PersistsBothTurns()
    {
        var (tenantId, ownerUserId) = await TestSupport.CreateTestTenantAsync();

        await TestSupport.RunAsTenantAsync(_root, tenantId, async scoped =>
        {
            var store = scoped.GetRequiredService<IChatSessionStore>();
            var sessionId = await store.CreateSessionAsync(tenantId, ownerUserId, null, null, "Mine", CancellationToken.None);
            var gateway = new CountingLlmGateway();

            var result = await BuildController(scoped, ownerUserId, gateway).Chat(Request(sessionId, "hello"), CancellationToken.None);

            Assert.IsType<OkObjectResult>(result);
            var detail = await store.GetSessionAsync(sessionId, tenantId, ownerUserId, CancellationToken.None);
            Assert.Equal(new[] { "user", "assistant" }, detail!.Messages.Select(m => m.Role));
        });
    }

    /// <summary>A user the session was shared with may chat into it; after revoke they are rejected again.</summary>
    [Fact]
    public async Task Chat_SharedWithCaller_Allowed_ThenRejectedAfterRevoke()
    {
        var (tenantId, ownerUserId) = await TestSupport.CreateTestTenantAsync();
        var sharedUserId = await CreateAdditionalUserAsync();

        await TestSupport.RunAsTenantAsync(_root, tenantId, async scoped =>
        {
            var store = scoped.GetRequiredService<IChatSessionStore>();
            var sessionId = await store.CreateSessionAsync(tenantId, ownerUserId, null, null, "Shared", CancellationToken.None);
            await store.ShareSessionAsync(sessionId, tenantId, ownerUserId, sharedUserId, CancellationToken.None);

            var allowed = await BuildController(scoped, sharedUserId, new CountingLlmGateway()).Chat(Request(sessionId, "hi"), CancellationToken.None);
            Assert.IsType<OkObjectResult>(allowed);

            await store.RevokeShareAsync(sessionId, tenantId, ownerUserId, sharedUserId, CancellationToken.None);
            var denied = await BuildController(scoped, sharedUserId, new CountingLlmGateway()).Chat(Request(sessionId, "again"), CancellationToken.None);
            Assert.Equal(404, Assert.IsType<ObjectResult>(denied).StatusCode);
        });
    }

    /// <summary>A session id that does not exist is indistinguishable from a foreign one: 404.</summary>
    [Fact]
    public async Task Chat_NonexistentSession_Returns404()
    {
        var (tenantId, ownerUserId) = await TestSupport.CreateTestTenantAsync();

        await TestSupport.RunAsTenantAsync(_root, tenantId, async scoped =>
        {
            var result = await BuildController(scoped, ownerUserId, new CountingLlmGateway()).Chat(Request(Guid.NewGuid(), "x"), CancellationToken.None);
            Assert.Equal(404, Assert.IsType<ObjectResult>(result).StatusCode);
        });
    }

    /// <summary>The workflowId filter returns only that workflow's sessions, and summaries carry the owner id; the share list is owner-only on detail.</summary>
    [Fact]
    public async Task ListSessions_WorkflowFilter_ScopesToWorkflow_AndExposesOwner()
    {
        var (tenantId, ownerUserId) = await TestSupport.CreateTestTenantAsync();
        var sharedUserId = await CreateAdditionalUserAsync();
        var workflowA = await CreateWorkflowAsync(tenantId, ownerUserId);
        var workflowB = await CreateWorkflowAsync(tenantId, ownerUserId);

        await TestSupport.RunAsTenantAsync(_root, tenantId, async scoped =>
        {
            var store = scoped.GetRequiredService<IChatSessionStore>();
            var a = await store.CreateSessionAsync(tenantId, ownerUserId, null, workflowA, "A", CancellationToken.None);
            var b = await store.CreateSessionAsync(tenantId, ownerUserId, null, workflowB, "B", CancellationToken.None);
            await store.ShareSessionAsync(a, tenantId, ownerUserId, sharedUserId, CancellationToken.None);

            var onlyA = await store.ListSessionsAsync(tenantId, ownerUserId, null, CancellationToken.None, workflowA);
            Assert.Equal(new[] { a }, onlyA.Select(s => s.SessionId));
            Assert.Equal(ownerUserId, onlyA[0].OwnerUserId);

            var all = await store.ListSessionsAsync(tenantId, ownerUserId, null, CancellationToken.None);
            Assert.Contains(b, all.Select(s => s.SessionId));

            var sharedView = await store.ListSessionsAsync(tenantId, sharedUserId, null, CancellationToken.None, workflowA);
            Assert.Single(sharedView);
            Assert.False(sharedView[0].IsOwner);

            Assert.Equal(new[] { sharedUserId }, (await store.GetSessionAsync(a, tenantId, ownerUserId, CancellationToken.None))!.SharedWithUserIds);
            Assert.Empty((await store.GetSessionAsync(a, tenantId, sharedUserId, CancellationToken.None))!.SharedWithUserIds!);
        });
    }
}
