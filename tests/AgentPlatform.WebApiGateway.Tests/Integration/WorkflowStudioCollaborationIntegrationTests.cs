// File: WorkflowStudioCollaborationIntegrationTests.cs
// Real-database tests (no mocks) for Studio comments, the audit feed and the tenant directory, driven
// through the real controller + real stores + real DI, the same wiring as WorkflowLayoutStoreIntegrationTests.
// Cross-tenant cases matter most: the comments table FK only proves a workflow EXISTS, not that it is the caller's.

using System.Security.Claims;
using AgentPlatform.MultiTenancy.Application.Interfaces;
using AgentPlatform.WebApiGateway.Api.Controllers;
using AgentPlatform.WebApiGateway.Application.Interfaces;
using AgentPlatform.WebApiGateway.Domain.Exceptions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AgentPlatform.WebApiGateway.Tests.Integration;

/// <summary>Real-database tests for comments, audit and directory.</summary>
public sealed class WorkflowStudioCollaborationIntegrationTests : IAsyncLifetime
{
    private ServiceProvider _root = null!;

    /// <summary>Builds the real DI container.</summary>
    public Task InitializeAsync()
    {
        _root = TestSupport.BuildServiceProvider();
        return Task.CompletedTask;
    }

    /// <summary>Disposes the container.</summary>
    public Task DisposeAsync()
    {
        _root.Dispose();
        return Task.CompletedTask;
    }

    /// <summary>Runs one raw statement against the shared test database.</summary>
    private static async Task ExecAsync(string sql, params (string, object)[] ps)
    {
        await using var c = new SqlConnection(TestSupport.ConnectionString);
        await c.OpenAsync();
        await using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        cmd.CommandTimeout = 120; // build-test-stability: the 30 s default expired on the loaded shared database (the Audit test's seed inserts).
        foreach (var (n, v) in ps) cmd.Parameters.AddWithValue(n, v);
        await cmd.ExecuteNonQueryAsync();
    }

    /// <summary>Creates a workflow row in the given tenant.</summary>
    private static async Task<Guid> CreateWorkflowAsync(Guid tenantId, Guid author)
    {
        var id = Guid.NewGuid();
        await ExecAsync("INSERT INTO registry.WorkflowDefinitions (WorkflowId, TenantId, Name, CreatedBy) VALUES (@I,@T,@N,@C);",
            ("@I", id), ("@T", tenantId), ("@N", $"collab-{id:N}"), ("@C", author));
        return id;
    }

    /// <summary>Creates a user and makes them a member of the tenant.</summary>
    private static async Task<Guid> AddMemberAsync(Guid tenantId, string name)
    {
        var uid = Guid.NewGuid();
        await ExecAsync("INSERT INTO tenancy.Users (UserId, Email, IdentityProviderSubject, DisplayName) VALUES (@U, @E, @S, @N);",
            ("@U", uid), ("@E", $"{uid:N}@collab.tests.local"), ("@S", $"collab-{uid:N}"), ("@N", name));
        await ExecAsync("INSERT INTO tenancy.TenantUsers (TenantId, UserId) VALUES (@T,@U);", ("@T", tenantId), ("@U", uid));
        return uid;
    }

    /// <summary>Builds the controller as a given user, so the identity comes from claims as in production.</summary>
    private static WorkflowStudioCollaborationController Controller(IServiceProvider scoped, Guid userId)
    {
        var http = new AgentPlatform.WebApiGateway.Tests.Unit.DeferredHttpContextAccessor();
        var controller = new WorkflowStudioCollaborationController(scoped.GetRequiredService<IWorkflowCommentStore>(), scoped.GetRequiredService<IWorkflowAuditReader>(),
            scoped.GetRequiredService<ITenantUserDirectory>(), scoped.GetRequiredService<ITenantContextAccessor>(),
            AgentPlatform.WebApiGateway.Tests.Unit.ProjectAccessTestHelpers.AllowAll(scoped.GetRequiredService<ITenantContextAccessor>(), http),
            scoped.GetRequiredService<IWorkflowProjectReader>(), scoped.GetRequiredService<IProjectScopeReader>())
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim("sub", userId.ToString()) }, "test")) }
            }
        };
        http.HttpContext = controller.ControllerContext.HttpContext;
        return controller;
    }

    /// <summary>Reads the HTTP status from an action result.</summary>
    private static int Status(IActionResult r) => r switch
    {
        ObjectResult o => o.StatusCode ?? 200,
        StatusCodeResult s => s.StatusCode,
        _ => 200
    };

    /// <summary>Add, reply (inherits node), list with author names, resolve, reopen.</summary>
    [Fact]
    public async Task Comments_AddReplyListResolve_RoundTrip()
    {
        var (tenant, author) = await TestSupport.CreateTestTenantAsync();
        var wf = await CreateWorkflowAsync(tenant, author);
        var other = await AddMemberAsync(tenant, "Other Member");

        await TestSupport.RunAsTenantAsync(_root, tenant, async s =>
        {
            var store = s.GetRequiredService<IWorkflowCommentStore>();
            var root = await store.AddAsync(wf, tenant, author, "node-1", null, "  Looks risky  ", CancellationToken.None);
            Assert.Equal("Looks risky", root.Body);
            Assert.Equal("WebApiGateway Test Author", root.AuthorName);
            var reply = await store.AddAsync(wf, tenant, other, "ignored-node", root.CommentId, "Agreed", CancellationToken.None);
            Assert.Equal("node-1", reply.NodeId);
            Assert.Equal("Other Member", reply.AuthorName);
            await store.AddAsync(wf, tenant, author, null, null, "whole workflow", CancellationToken.None);

            var list = await store.ListAsync(wf, tenant, CancellationToken.None);
            Assert.Equal(3, list.Count);

            var resolved = await store.SetResolvedAsync(root.CommentId, tenant, other, true, CancellationToken.None);
            Assert.NotNull(resolved.ResolvedAt);
            Assert.Equal(other, resolved.ResolvedBy);
            var reopened = await store.SetResolvedAsync(root.CommentId, tenant, other, false, CancellationToken.None);
            Assert.Null(reopened.ResolvedAt);
            await Assert.ThrowsAsync<ArgumentException>(() => store.SetResolvedAsync(reply.CommentId, tenant, other, true, CancellationToken.None));
        });
    }

    /// <summary>Validation: blank/oversized body, reply to a reply, reply to a foreign-workflow comment.</summary>
    [Fact]
    public async Task Comments_Validation()
    {
        var (tenant, author) = await TestSupport.CreateTestTenantAsync();
        var wf = await CreateWorkflowAsync(tenant, author);
        var wf2 = await CreateWorkflowAsync(tenant, author);

        await TestSupport.RunAsTenantAsync(_root, tenant, async s =>
        {
            var store = s.GetRequiredService<IWorkflowCommentStore>();
            await Assert.ThrowsAsync<ArgumentException>(() => store.AddAsync(wf, tenant, author, null, null, "   ", CancellationToken.None));
            await Assert.ThrowsAsync<ArgumentException>(() => store.AddAsync(wf, tenant, author, null, null, new string('x', 4001), CancellationToken.None));
            var root = await store.AddAsync(wf, tenant, author, null, null, "root", CancellationToken.None);
            var reply = await store.AddAsync(wf, tenant, author, null, root.CommentId, "reply", CancellationToken.None);
            await Assert.ThrowsAsync<ArgumentException>(() => store.AddAsync(wf, tenant, author, null, reply.CommentId, "nested", CancellationToken.None));
            await Assert.ThrowsAsync<ArgumentException>(() => store.AddAsync(wf2, tenant, author, null, root.CommentId, "cross-workflow", CancellationToken.None));
        });
    }

    /// <summary>Only the author may edit or delete; others get Forbidden and the row is unchanged. Deleting a root removes its replies.</summary>
    [Fact]
    public async Task Comments_EditDelete_AuthorOnly()
    {
        var (tenant, author) = await TestSupport.CreateTestTenantAsync();
        var wf = await CreateWorkflowAsync(tenant, author);
        var other = await AddMemberAsync(tenant, "Intruder");

        await TestSupport.RunAsTenantAsync(_root, tenant, async s =>
        {
            var store = s.GetRequiredService<IWorkflowCommentStore>();
            var root = await store.AddAsync(wf, tenant, author, "n", null, "original", CancellationToken.None);
            var reply = await store.AddAsync(wf, tenant, other, null, root.CommentId, "reply", CancellationToken.None);

            await Assert.ThrowsAsync<WorkflowCommentForbiddenException>(() => store.EditAsync(root.CommentId, tenant, other, "hijack", CancellationToken.None));
            await Assert.ThrowsAsync<WorkflowCommentForbiddenException>(() => store.DeleteAsync(root.CommentId, tenant, other, CancellationToken.None));
            Assert.Equal(2, (await store.ListAsync(wf, tenant, CancellationToken.None)).Count);

            var edited = await store.EditAsync(root.CommentId, tenant, author, "edited", CancellationToken.None);
            Assert.Equal("edited", edited.Body);
            Assert.NotNull(edited.EditedAt);

            // a reply can be deleted by its own author without touching the root
            await store.DeleteAsync(reply.CommentId, tenant, other, CancellationToken.None);
            Assert.Single(await store.ListAsync(wf, tenant, CancellationToken.None));

            var reply2 = await store.AddAsync(wf, tenant, other, null, root.CommentId, "again", CancellationToken.None);
            await store.DeleteAsync(root.CommentId, tenant, author, CancellationToken.None);
            Assert.Empty(await store.ListAsync(wf, tenant, CancellationToken.None));
            await Assert.ThrowsAsync<WorkflowCommentNotFoundException>(() => store.DeleteAsync(reply2.CommentId, tenant, other, CancellationToken.None));
        });
    }

    /// <summary>A foreign tenant cannot list, add to, edit, delete or resolve; its attempts leave tenant A's data intact.</summary>
    [Fact]
    public async Task Comments_OtherTenant_Denied()
    {
        var (tenantA, userA) = await TestSupport.CreateTestTenantAsync();
        var (tenantB, userB) = await TestSupport.CreateTestTenantAsync();
        var wf = await CreateWorkflowAsync(tenantA, userA);
        Guid commentId = Guid.Empty;

        await TestSupport.RunAsTenantAsync(_root, tenantA, async s =>
            commentId = (await s.GetRequiredService<IWorkflowCommentStore>().AddAsync(wf, tenantA, userA, null, null, "secret", CancellationToken.None)).CommentId);

        await TestSupport.RunAsTenantAsync(_root, tenantB, async s =>
        {
            var store = s.GetRequiredService<IWorkflowCommentStore>();
            await Assert.ThrowsAsync<StudioWorkflowNotFoundException>(() => store.ListAsync(wf, tenantB, CancellationToken.None));
            await Assert.ThrowsAsync<StudioWorkflowNotFoundException>(() => store.AddAsync(wf, tenantB, userB, null, null, "evil", CancellationToken.None));
            await Assert.ThrowsAsync<WorkflowCommentNotFoundException>(() => store.EditAsync(commentId, tenantB, userB, "evil", CancellationToken.None));
            await Assert.ThrowsAsync<WorkflowCommentNotFoundException>(() => store.DeleteAsync(commentId, tenantB, userB, CancellationToken.None));
            await Assert.ThrowsAsync<WorkflowCommentNotFoundException>(() => store.SetResolvedAsync(commentId, tenantB, userB, true, CancellationToken.None));

            // Through the HTTP layer the same cases are 404, not 403 (existence hiding).
            var c = Controller(s, userB);
            Assert.Equal(404, Status(await c.ListComments(wf, CancellationToken.None)));
            Assert.Equal(404, Status(await c.EditComment(commentId, new EditWorkflowCommentHttpRequest("x"), CancellationToken.None)));
            Assert.Equal(404, Status(await c.Audit(wf, CancellationToken.None)));
        });

        await TestSupport.RunAsTenantAsync(_root, tenantA, async s =>
        {
            var list = await s.GetRequiredService<IWorkflowCommentStore>().ListAsync(wf, tenantA, CancellationToken.None);
            Assert.Equal("secret", Assert.Single(list).Body);
        });
    }

    /// <summary>The HTTP layer maps outcomes to 200/204/400/403 and reads identity from claims.</summary>
    [Fact]
    public async Task Controller_StatusCodes()
    {
        var (tenant, author) = await TestSupport.CreateTestTenantAsync();
        var wf = await CreateWorkflowAsync(tenant, author);
        var other = await AddMemberAsync(tenant, "Other");

        await TestSupport.RunAsTenantAsync(_root, tenant, async s =>
        {
            var asAuthor = Controller(s, author);
            var added = Assert.IsType<OkObjectResult>(await asAuthor.AddComment(wf, new AddWorkflowCommentHttpRequest("hi", "n1", null), CancellationToken.None));
            var dto = Assert.IsType<WorkflowCommentDto>(added.Value);
            Assert.Equal(author, dto.AuthorId);
            Assert.Equal(400, Status(await asAuthor.AddComment(wf, new AddWorkflowCommentHttpRequest("", null, null), CancellationToken.None)));

            var asOther = Controller(s, other);
            Assert.Equal(403, Status(await asOther.EditComment(dto.CommentId, new EditWorkflowCommentHttpRequest("x"), CancellationToken.None)));
            Assert.Equal(403, Status(await asOther.DeleteComment(dto.CommentId, CancellationToken.None)));
            Assert.Equal(200, Status(await asOther.Resolve(dto.CommentId, new ResolveWorkflowCommentHttpRequest(true), CancellationToken.None)));
            Assert.IsType<NoContentResult>(await asAuthor.DeleteComment(dto.CommentId, CancellationToken.None));
        });
    }

    /// <summary>Audit feed comes from real rows: creation, a saved version, a promotion; and is tenant-scoped.</summary>
    [Fact]
    public async Task Audit_BuildsFromRealRecords_AndIsTenantScoped()
    {
        var (tenant, author) = await TestSupport.CreateTestTenantAsync();
        var promoter = await AddMemberAsync(tenant, "Promoter Pat");
        var wf = await CreateWorkflowAsync(tenant, author);
        var v1 = Guid.NewGuid();
        await ExecAsync(@"INSERT INTO registry.WorkflowVersions (WorkflowVersionId, WorkflowId, VersionNumber, GraphDocument, ContentHash, Status, AuthorId)
                          VALUES (@V,@W,1,'{}',0x0000000000000000000000000000000000000000000000000000000000000001,'Draft',@A);",
            ("@V", v1), ("@W", wf), ("@A", author));
        await ExecAsync(@"INSERT INTO registry.PromotionHistory (WorkflowId, Environment, FromVersionId, ToVersionId, PerformedBy, Action)
                          VALUES (@W,'Dev',NULL,@V,@P,'Promote');", ("@W", wf), ("@V", v1), ("@P", promoter));

        await TestSupport.RunAsTenantAsync(_root, tenant, async s =>
        {
            var events = await s.GetRequiredService<IWorkflowAuditReader>().ListAsync(wf, tenant, CancellationToken.None);
            Assert.Contains(events, e => e.Kind == "WorkflowCreated" && e.ActorId == author);
            Assert.Contains(events, e => e.Kind == "VersionSaved" && e.VersionNumber == 1 && e.ActorId == author);
            Assert.Contains(events, e => e.Kind == "Promoted" && e.Environment == "Dev" && e.ActorName == "Promoter Pat");
            Assert.Equal(events.OrderByDescending(e => e.At).Select(e => e.Kind), events.Select(e => e.Kind));
        });

        var (tenantB, _) = await TestSupport.CreateTestTenantAsync();
        await TestSupport.RunAsTenantAsync(_root, tenantB, async s =>
            await Assert.ThrowsAsync<StudioWorkflowNotFoundException>(() => s.GetRequiredService<IWorkflowAuditReader>().ListAsync(wf, tenantB, CancellationToken.None)));
    }

    /// <summary>The directory lists only the caller's tenant members, with id + name only.</summary>
    [Fact]
    public async Task Directory_IsTenantScoped()
    {
        var (tenantA, _) = await TestSupport.CreateTestTenantAsync();
        var (tenantB, _) = await TestSupport.CreateTestTenantAsync();
        var a = await AddMemberAsync(tenantA, "Alice Alpha");
        var b = await AddMemberAsync(tenantB, "Bob Beta");

        await TestSupport.RunAsTenantAsync(_root, tenantA, async s =>
        {
            var ok = Assert.IsType<OkObjectResult>(await Controller(s, a).Members(CancellationToken.None));
            var members = Assert.IsAssignableFrom<IReadOnlyList<TenantMemberDto>>(ok.Value);
            Assert.Contains(members, m => m.UserId == a && m.DisplayName == "Alice Alpha");
            Assert.DoesNotContain(members, m => m.UserId == b);
        });
    }
}
