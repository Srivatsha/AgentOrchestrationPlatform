// File: ApprovalPagingIntegrationTests.cs
// build-console-pagination: real-database proof that EfApprovalTaskQuery cuts a page INSIDE the database query. One
// throwaway tenant with an Approver who is a member of 2,300 projects. 150 pending and 150 closed tasks are visible to the
// caller (a mix of direct "user:" rules and "role:Approver" rules), and the tenant also holds tasks the caller must not see:
// tasks in a project the caller does not belong to and tasks assigned to somebody else. Page 2 of size 25 must return
// exactly 25 rows with a total of 150 (so the project and assignee filters ran BEFORE the count), the size is capped at 100,
// pages do not overlap, a past-the-end page is empty, and the total equals what the old full-list query returns.

namespace AgentPlatform.ApprovalsHitl.Tests.Integration;

using Microsoft.Data.SqlClient;

using AgentPlatform.ApprovalsHitl.Domain.ValueObjects;
using AgentPlatform.ApprovalsHitl.Infrastructure.Persistence;

using Xunit;

/// <summary>Query-level paging of the approval task lists; see this file's header.</summary>
public sealed class ApprovalPagingIntegrationTests : IAsyncLifetime
{
    private MassMembershipSeed _seed = null!;
    private Guid _user;
    private readonly Guid _otherUser = Guid.NewGuid();

    /// <summary>Seeds the tenant and the visible and invisible pending and closed tasks.</summary>
    /// <remarks>
    /// Steps:
    /// 1. Create the tenant, 2,300 member projects and an Approver member.
    /// 2. Visible pending: 100 tasks assigned to the user and 50 to the Approver role, in a member project.
    /// 3. Invisible pending: 10 assigned to another user (member project) and 40 role tasks in the non-member project.
    /// 4. Visible closed: 100 resolved by the user and 50 resolved by someone else under the Approver rule.
    /// 5. Invisible closed: 10 assigned to and resolved by someone else, and 30 resolved by the user in the non-member project.
    /// </remarks>
    public async Task InitializeAsync()
    {
        var (seed, users) = await MassMembershipSeed.CreateAsync(TestSupport.ConnectionString, "Approver");
        _seed = seed;
        _user = users["Approver"];
        await using (var grant = new SqlConnection(TestSupport.ConnectionString))
        {
            await grant.OpenAsync();
            await using var grantCommand = grant.CreateCommand();
            grantCommand.CommandText = "INSERT INTO tenancy.TenantUserRoles (TenantId, UserId, RoleId) SELECT @T, @U, RoleId FROM tenancy.Roles WHERE Name = 'Approver';";
            grantCommand.Parameters.AddWithValue("@T", _seed.TenantId);
            grantCommand.Parameters.AddWithValue("@U", _user);
            await grantCommand.ExecuteNonQueryAsync();
        }

        var member = _seed.MemberProjectIds[0];
        await AddTasksAsync(member, 100, "Pending", $"user:{_user}", null);
        await AddTasksAsync(member, 50, "Pending", "role:Approver", null);
        await AddTasksAsync(member, 10, "Pending", $"user:{_otherUser}", null);
        await AddTasksAsync(_seed.NonMemberProjectId, 40, "Pending", "role:Approver", null);
        await AddTasksAsync(member, 100, "Resolved", "role:Author", _user);
        await AddTasksAsync(member, 50, "Resolved", "role:Approver", null);
        await AddTasksAsync(member, 10, "Resolved", $"user:{_otherUser}", null);
        await AddTasksAsync(_seed.NonMemberProjectId, 30, "Resolved", "role:Author", _user);
    }

    /// <summary>Removes the tasks, runs, workflows and the seeded tenant data.</summary>
    public async Task DisposeAsync()
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = @"
            DELETE FROM tenancy.TenantUserRoles WHERE TenantId = @T;
            DELETE FROM hitl.ApprovalTasks WHERE RunId IN (SELECT RunId FROM execution.RunHistory WHERE TenantId = @T);
            DELETE FROM execution.RunHistory WHERE TenantId = @T;
            DELETE FROM registry.WorkflowVersions WHERE WorkflowId IN (SELECT WorkflowId FROM registry.WorkflowDefinitions WHERE TenantId = @T);
            DELETE FROM registry.WorkflowDefinitions WHERE TenantId = @T;";
        command.Parameters.AddWithValue("@T", _seed.TenantId);
        await command.ExecuteNonQueryAsync();
        await _seed.CleanupAsync(new[] { _user });
    }

    /// <summary>Pending: page 2 of size 25 is 25 rows of a 150 total, with the scope and the assignee rule applied before the count.</summary>
    [Fact]
    public async Task Pending_Page2Size25_Returns25Rows_Total150_FiltersBeforeCount()
    {
        var query = BuildQuery(out var db);
        await using var _ = db;

        var page1 = await query.GetPendingForAssigneePageAsync(new UserId(_user), 1, 25);
        var page2 = await query.GetPendingForAssigneePageAsync(new UserId(_user), 2, 25);

        Assert.Equal(25, page1.Items.Count);
        Assert.Equal(25, page2.Items.Count);
        Assert.Equal(150, page1.TotalCount);
        Assert.Equal(150, page2.TotalCount);
        Assert.Empty(page1.Items.Select(i => i.ApprovalTaskId.Value).Intersect(page2.Items.Select(i => i.ApprovalTaskId.Value)));
        Assert.True(page1.Items.Last().CreatedAt >= page2.Items.First().CreatedAt, "newest first across pages");

        // Same total as the full-list query: the page query applies exactly the same visibility rules.
        Assert.Equal(150, (await query.GetPendingForAssigneeAsync(new UserId(_user))).Count);
    }

    /// <summary>Pending: the size is capped at 100 and a page past the end is empty with the same total.</summary>
    [Fact]
    public async Task Pending_SizeCappedAt100_PastEndIsEmpty()
    {
        var query = BuildQuery(out var db);
        await using var _ = db;

        var big = await query.GetPendingForAssigneePageAsync(new UserId(_user), 1, 1000);
        var past = await query.GetPendingForAssigneePageAsync(new UserId(_user), 50, 25);

        Assert.Equal(100, big.Items.Count);
        Assert.Equal(150, big.TotalCount);
        Assert.Empty(past.Items);
        Assert.Equal(150, past.TotalCount);
    }

    /// <summary>
    /// Team scope: the caller's 150 own tasks plus the 10 pending tasks assigned to somebody else in a project the caller belongs to
    /// (160); the 40 tasks of the non-member project stay hidden; the page is cut in the query with the total taken before the page.
    /// </summary>
    [Fact]
    public async Task PendingTeam_AddsReachableProjectTasksOfOthers_ExcludesUnreachableProject_PagedInQuery()
    {
        var query = BuildQuery(out var db);
        await using var _ = db;

        var page1 = await query.GetPendingTeamPageAsync(new UserId(_user), 1, 100);
        var page2 = await query.GetPendingTeamPageAsync(new UserId(_user), 2, 100);

        Assert.Equal(160, page1.TotalCount);
        Assert.Equal(160, page2.TotalCount);
        Assert.Equal(100, page1.Items.Count);
        Assert.Equal(60, page2.Items.Count);
        Assert.Empty(page1.Items.Select(i => i.ApprovalTaskId.Value).Intersect(page2.Items.Select(i => i.ApprovalTaskId.Value)));

        // The "mine" list is unchanged and is a subset of the team list.
        var mine = (await query.GetPendingForAssigneeAsync(new UserId(_user))).Select(i => i.ApprovalTaskId.Value).ToHashSet();
        Assert.Equal(150, mine.Count);
        var team = page1.Items.Concat(page2.Items).Select(i => i.ApprovalTaskId.Value).ToHashSet();
        Assert.True(mine.IsSubsetOf(team));
    }

    /// <summary>Closed: page 2 of size 25 is 25 rows of a 150 total; tasks in the non-member project and tasks of other assignees are not counted.</summary>
    [Fact]
    public async Task Closed_Page2Size25_Returns25Rows_Total150_FiltersBeforeCount()
    {
        var query = BuildQuery(out var db);
        await using var _ = db;

        var page1 = await query.GetClosedVisibleToPageAsync(new UserId(_user), 1, 25);
        var page2 = await query.GetClosedVisibleToPageAsync(new UserId(_user), 2, 25);
        var capped = await query.GetClosedVisibleToPageAsync(new UserId(_user), 1, 1000);

        Assert.Equal(25, page1.Items.Count);
        Assert.Equal(25, page2.Items.Count);
        Assert.Equal(150, page1.TotalCount);
        Assert.Equal(100, capped.Items.Count);
        Assert.Empty(page1.Items.Select(i => i.ApprovalTaskId.Value).Intersect(page2.Items.Select(i => i.ApprovalTaskId.Value)));
        Assert.Equal(150, (await query.GetClosedVisibleToAsync(new UserId(_user), 200)).Count);
    }

    /// <summary>Builds the real query over a tenant-scoped context.</summary>
    /// <param name="db">The context, for the caller to dispose.</param>
    private EfApprovalTaskQuery BuildQuery(out AgentPlatform.ApprovalsHitl.Infrastructure.Persistence.ApprovalsHitlDbContext db)
    {
        db = TestSupport.BuildTenantScopedContext(_seed.TenantId);
        return new EfApprovalTaskQuery(db, new EfAssigneeResolutionService(db), RealApprovalProjectAccess.Build());
    }

    /// <summary>Inserts one workflow, version and run in a project, then a set of tasks on that run with spread-out timestamps.</summary>
    /// <param name="projectId">The workflow's project.</param>
    /// <param name="count">How many tasks to insert.</param>
    /// <param name="status">Pending or Resolved.</param>
    /// <param name="rule">The assignee rule text.</param>
    /// <param name="resolvedBy">The resolver, or null.</param>
    /// <remarks>
    /// Steps:
    /// 1. Insert the workflow, its version and a run.
    /// 2. Insert <paramref name="count"/> tasks in one set-based statement, each one second older than the previous.
    /// </remarks>
    private async Task AddTasksAsync(Guid projectId, int count, string status, string rule, Guid? resolvedBy)
    {
        Guid w = Guid.NewGuid(), v = Guid.NewGuid(), r = Guid.NewGuid();
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = @"
            INSERT INTO registry.WorkflowDefinitions (WorkflowId, TenantId, Name, Description, CreatedBy, CreatedAt, ProjectId)
            VALUES (@W, @T, @N, 'paging test', @C, SYSUTCDATETIME(), @P);
            INSERT INTO registry.WorkflowVersions (WorkflowVersionId, WorkflowId, VersionNumber, GraphDocument, ContentHash, Status, AuthorId, CreatedAt)
            VALUES (@V, @W, 1, '{}', HASHBYTES('SHA2_256', '{}'), 'Draft', @C, SYSUTCDATETIME());
            INSERT INTO execution.RunHistory (RunId, TenantId, WorkflowVersionId, TriggerId, Status, DtfInstanceId, StartedAt, CompletedAt)
            VALUES (@R, @T, @V, NULL, 'Running', @Rs, SYSUTCDATETIME(), NULL);
            INSERT INTO hitl.ApprovalTasks (ApprovalTaskId, RunId, NodeId, Status, AssigneeRule, SlaDeadline, ResolvedBy, Decision, ResolvedAt, CreatedAt)
            SELECT NEWID(), @R, CONCAT('gate', n.n), @S, @Rule, DATEADD(hour, 1, SYSUTCDATETIME()), @RB,
                   CASE WHEN @S = 'Resolved' THEN 'Approved' END,
                   CASE WHEN @S = 'Resolved' THEN DATEADD(second, -n.n, SYSUTCDATETIME()) END,
                   DATEADD(second, -n.n, SYSUTCDATETIME())
            FROM (SELECT TOP (@Count) ROW_NUMBER() OVER (ORDER BY (SELECT NULL)) AS n FROM sys.all_objects a CROSS JOIN sys.all_objects b) n;";
        command.Parameters.AddWithValue("@S", status);
        command.Parameters.AddWithValue("@Rule", rule);
        command.Parameters.AddWithValue("@RB", resolvedBy is null ? DBNull.Value : resolvedBy.Value);
        command.Parameters.AddWithValue("@Count", count);
        command.Parameters.AddWithValue("@W", w);
        command.Parameters.AddWithValue("@T", _seed.TenantId);
        command.Parameters.AddWithValue("@N", $"paging-{w:N}");
        command.Parameters.AddWithValue("@C", _seed.CreatedBy);
        command.Parameters.AddWithValue("@P", projectId);
        command.Parameters.AddWithValue("@V", v);
        command.Parameters.AddWithValue("@R", r);
        command.Parameters.AddWithValue("@Rs", r.ToString());
        await command.ExecuteNonQueryAsync();
    }
}
