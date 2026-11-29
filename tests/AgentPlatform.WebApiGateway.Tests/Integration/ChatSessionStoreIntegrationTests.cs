// File: ChatSessionStoreIntegrationTests.cs
// Real-database integration tests for EfChatSessionStore against the real studio.ChatSessions/
// ChatMessages/ChatSessionShares tables (0020_Studio_ChatSchemaAndTables.sql) - backing the
// user's own explicit request: "store all conversations/sessions, per user, per project, to
// resume and make edits later, can be shared to different team members." Uses the same real,
// unmodified production DI wiring (TestSupport.BuildServiceProvider/RunAsTenantAsync) every other
// test in this folder already uses - never a mocked DbContext or a hand-rolled substitute for
// ApplyTenantFilters' real global query filter.

using AgentPlatform.WebApiGateway.Application.Interfaces;
using AgentPlatform.WebApiGateway.Domain.Exceptions;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AgentPlatform.WebApiGateway.Tests.Integration;

/// <summary>Real-database tests for <see cref="IChatSessionStore"/>'s EF Core implementation - see this file's own header.</summary>
public sealed class ChatSessionStoreIntegrationTests : IAsyncLifetime
{
    /// <summary>The real production DI container this test class's cases resolve services from.</summary>
    private ServiceProvider _root = null!;

    /// <summary>xUnit lifecycle hook: builds the real DI container once before this class's tests run.</summary>
    public Task InitializeAsync()
    {
        _root = TestSupport.BuildServiceProvider();
        return Task.CompletedTask;
    }

    /// <summary>xUnit lifecycle hook: disposes the DI container after this class's tests finish.</summary>
    public Task DisposeAsync()
    {
        _root.Dispose();
        return Task.CompletedTask;
    }

    /// <summary>
    /// Returns a second or third fixed Test Main user (no <c>tenancy.Users</c> row is inserted), for sharing/isolation scenarios that need
    /// different users within the SAME tenant. Slot 0 and 1 are different users; callers needing two extra users pass different slots.
    /// </summary>
    /// <param name="slot">0 for the first extra user, 1 for the second.</param>
    /// <returns>The fixed user id (Maker for slot 0, Maker Two for slot 1).</returns>
    /// <remarks>Steps: 1. Pick the fixed user for the slot. 2. Return it; the tests within this class run one at a time and assert on session ids they created.</remarks>
    private static Guid AdditionalUser(int slot) => slot == 0 ? FixedTestData.Users.MainMaker : FixedTestData.Users.MainMakerTwo;

    /// <summary>Verifies CreateSessionAsync + two AppendMessageAsync calls are readable, in order, via GetSessionAsync as the owner.</summary>
    [Fact]
    public async Task CreateSession_AppendTwoMessages_GetSessionAsyncAsOwner_ReturnsBothInOrder()
    {
        var (tenantId, ownerUserId) = await TestSupport.CreateTestTenantAsync();

        await TestSupport.RunAsTenantAsync(_root, tenantId, async scoped =>
        {
            var store = scoped.GetRequiredService<IChatSessionStore>();

            var sessionId = await store.CreateSessionAsync(tenantId, ownerUserId, null, null, "My session", CancellationToken.None);
            await store.AppendMessageAsync(sessionId, tenantId, "user", "Hello", CancellationToken.None);
            await store.AppendMessageAsync(sessionId, tenantId, "assistant", "Hi there", CancellationToken.None);

            var detail = await store.GetSessionAsync(sessionId, tenantId, ownerUserId, CancellationToken.None);

            Assert.NotNull(detail);
            Assert.True(detail!.IsOwner);
            Assert.Equal("My session", detail.Title);
            Assert.Equal(2, detail.Messages.Count);
            Assert.Equal("user", detail.Messages[0].Role);
            Assert.Equal("Hello", detail.Messages[0].Content);
            Assert.Equal("assistant", detail.Messages[1].Role);
            Assert.Equal("Hi there", detail.Messages[1].Content);
        });
    }

    /// <summary>Verifies GetSessionAsync returns null (not an exception, not the real data) for a caller who is neither the owner nor shared-with - the deliberate 404-not-403 existence-hiding IChatSessionStore.GetSessionAsync's own doc comment describes.</summary>
    [Fact]
    public async Task GetSessionAsync_CallerNeitherOwnerNorShared_ReturnsNull()
    {
        var (tenantId, ownerUserId) = await TestSupport.CreateTestTenantAsync();
        var strangerUserId = AdditionalUser(0);

        await TestSupport.RunAsTenantAsync(_root, tenantId, async scoped =>
        {
            var store = scoped.GetRequiredService<IChatSessionStore>();
            var sessionId = await store.CreateSessionAsync(tenantId, ownerUserId, null, null, "Private session", CancellationToken.None);

            var detail = await store.GetSessionAsync(sessionId, tenantId, strangerUserId, CancellationToken.None);

            Assert.Null(detail);
        });
    }

    /// <summary>Verifies the owner-only sharing rule end to end: the real owner's ShareSessionAsync succeeds and makes GetSessionAsync visible to the shared-with user, while a non-owner's attempt throws ChatSessionShareNotAuthorizedException rather than silently succeeding or no-op'ing.</summary>
    [Fact]
    public async Task ShareSessionAsync_ByOwner_Succeeds_AndGrantsVisibility_ByNonOwner_Throws()
    {
        var (tenantId, ownerUserId) = await TestSupport.CreateTestTenantAsync();
        var sharedWithUserId = AdditionalUser(0);
        var otherNonOwnerUserId = AdditionalUser(1);

        await TestSupport.RunAsTenantAsync(_root, tenantId, async scoped =>
        {
            var store = scoped.GetRequiredService<IChatSessionStore>();
            var sessionId = await store.CreateSessionAsync(tenantId, ownerUserId, null, null, "Shared session", CancellationToken.None);

            // Before sharing, the target user cannot see it.
            Assert.Null(await store.GetSessionAsync(sessionId, tenantId, sharedWithUserId, CancellationToken.None));

            // The real owner shares successfully.
            await store.ShareSessionAsync(sessionId, tenantId, ownerUserId, sharedWithUserId, CancellationToken.None);

            var detailForSharedUser = await store.GetSessionAsync(sessionId, tenantId, sharedWithUserId, CancellationToken.None);
            Assert.NotNull(detailForSharedUser);
            Assert.False(detailForSharedUser!.IsOwner);

            // A non-owner attempting to share the same session is a real authorization failure.
            await Assert.ThrowsAsync<ChatSessionShareNotAuthorizedException>(() =>
                store.ShareSessionAsync(sessionId, tenantId, otherNonOwnerUserId, sharedWithUserId, CancellationToken.None));
        });
    }

    /// <summary>Verifies ListSessionsAsync returns exactly the union of sessions a user owns and sessions shared with them - never another tenant member's unrelated session.</summary>
    [Fact]
    public async Task ListSessionsAsync_ReturnsOwnedAndSharedSessions_AndNothingElse()
    {
        var (tenantId, _) = await TestSupport.CreateTestTenantAsync();
        var otherOwnerUserId = AdditionalUser(1);
        var callerUserId = AdditionalUser(0);

        await TestSupport.RunAsTenantAsync(_root, tenantId, async scoped =>
        {
            var store = scoped.GetRequiredService<IChatSessionStore>();

            var ownedSessionId = await store.CreateSessionAsync(tenantId, callerUserId, null, null, "Owned by caller", CancellationToken.None);
            var sharedSessionId = await store.CreateSessionAsync(tenantId, otherOwnerUserId, null, null, "Shared with caller", CancellationToken.None);
            var unrelatedSessionId = await store.CreateSessionAsync(tenantId, otherOwnerUserId, null, null, "Unrelated to caller", CancellationToken.None);

            await store.ShareSessionAsync(sharedSessionId, tenantId, otherOwnerUserId, callerUserId, CancellationToken.None);

            var sessions = await store.ListSessionsAsync(tenantId, callerUserId, projectId: null, CancellationToken.None);
            var sessionIds = sessions.Select(s => s.SessionId).ToHashSet();

            Assert.Contains(ownedSessionId, sessionIds);
            Assert.Contains(sharedSessionId, sessionIds);
            Assert.DoesNotContain(unrelatedSessionId, sessionIds);

            Assert.True(sessions.Single(s => s.SessionId == ownedSessionId).IsOwner);
            Assert.False(sessions.Single(s => s.SessionId == sharedSessionId).IsOwner);
        });
    }

    /// <summary>Verifies AppendMessageAsync against a session id that does not exist for this tenant throws ChatSessionNotFoundException - never a silent no-op, per that method's own doc comment.</summary>
    [Fact]
    public async Task AppendMessageAsync_NonexistentSession_Throws()
    {
        var (tenantId, _) = await TestSupport.CreateTestTenantAsync();

        await TestSupport.RunAsTenantAsync(_root, tenantId, async scoped =>
        {
            var store = scoped.GetRequiredService<IChatSessionStore>();

            await Assert.ThrowsAsync<ChatSessionNotFoundException>(() =>
                store.AppendMessageAsync(Guid.NewGuid(), tenantId, "user", "This session does not exist", CancellationToken.None));
        });
    }
}
