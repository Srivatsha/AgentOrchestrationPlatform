// File: MembershipScaleIntegrationTests.cs
// build-membership-hardening, "no parameter ceiling": real-database proof that EfApprovalTaskQuery's project-scope
// filter works for a caller who is a member of MORE than 2,100 projects (SQL Server's per-command parameter limit is
// about 2,100). The filter passes the caller's accessible project ids into the query; EF Core 8 sends a captured list
// as ONE OPENJSON parameter, and this test pins that so a later change cannot reintroduce one parameter per project.
// One throwaway tenant: a user in 2,300 projects (set-based seed), and a resolved task in a workflow of a member
// project and one in a workflow of the non-member project. The user resolved both tasks, so only the project scope
// decides what GetClosedVisibleToAsync returns: the member project's task yes, the non-member project's task no.

namespace AgentPlatform.ApprovalsHitl.Tests.Integration;

using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Options;

using AgentPlatform.ApprovalsHitl.Application.Models;
using AgentPlatform.ApprovalsHitl.Domain.ValueObjects;
using AgentPlatform.ApprovalsHitl.Infrastructure.Persistence;
using AgentPlatform.ApprovalsHitl.Tests.Fakes;

using Xunit;

/// <summary>Approvals project-scope filter for a caller in more than 2,100 projects; see this file's header.</summary>
public sealed class MembershipScaleIntegrationTests : IAsyncLifetime
{
    private MassMembershipSeed _seed = null!;
    private Guid _user;
    private Guid _memberTask;
    private Guid _hiddenTask;
    private Guid _memberPendingTask;
    private Guid _hiddenPendingTask;

    /// <summary>Seeds the tenant, the 2,300 member projects, and resolved and pending tasks in a member and in the non-member project.</summary>
    public async Task InitializeAsync()
    {
        var (seed, users) = await MassMembershipSeed.CreateAsync(TestSupport.ConnectionString, "Approver");
        _seed = seed;
        _user = users["Approver"];
        _memberTask = await NewTaskAsync(_seed.MemberProjectIds[0], resolved: true);
        _hiddenTask = await NewTaskAsync(_seed.NonMemberProjectId, resolved: true);
        _memberPendingTask = await NewTaskAsync(_seed.MemberProjectIds[0], resolved: false);
        _hiddenPendingTask = await NewTaskAsync(_seed.NonMemberProjectId, resolved: false);
    }

    /// <summary>Removes the tasks, runs, workflows, projects, members, users and tenant.</summary>
    public async Task DisposeAsync()
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = @"
            DELETE FROM hitl.ApprovalTasks WHERE RunId IN (SELECT RunId FROM execution.RunHistory WHERE TenantId = @T);
            DELETE FROM execution.RunHistory WHERE TenantId = @T;
            DELETE FROM registry.WorkflowVersions WHERE WorkflowId IN (SELECT WorkflowId FROM registry.WorkflowDefinitions WHERE TenantId = @T);
            DELETE FROM registry.WorkflowDefinitions WHERE TenantId = @T;";
        command.Parameters.AddWithValue("@T", _seed.TenantId);
        await command.ExecuteNonQueryAsync();
        await _seed.CleanupAsync(new[] { _user });
    }

    /// <summary>With a scope of 2,300 projects, the closed-task list returns the member project's task and not the non-member project's task.</summary>
    [Fact]
    public async Task ClosedTasks_With2300ProjectScope_IncludesMemberTask_ExcludesHiddenTask()
    {
        await using var db = TestSupport.BuildTenantScopedContext(_seed.TenantId);
        var query = new EfApprovalTaskQuery(db, new EfAssigneeResolutionService(db), RealApprovalProjectAccess.Build());

        var closed = await query.GetClosedVisibleToAsync(new UserId(_user), 50);

        Assert.Contains(closed, t => t.ApprovalTaskId.Value == _memberTask);
        Assert.DoesNotContain(closed, t => t.ApprovalTaskId.Value == _hiddenTask);
    }

    /// <summary>The pending-list path is a separate query: with the real policy and 2,300 projects it returns the member project's pending task and not the hidden one.</summary>
    [Fact]
    public async Task PendingTasks_With2300ProjectScope_IncludesMemberTask_ExcludesHiddenTask()
    {
        await using var db = TestSupport.BuildTenantScopedContext(_seed.TenantId);
        var query = new EfApprovalTaskQuery(db, new EfAssigneeResolutionService(db), RealApprovalProjectAccess.Build());

        var pending = await query.GetPendingForAssigneeAsync(new UserId(_user));

        Assert.Contains(pending, t => t.ApprovalTaskId.Value == _memberPendingTask);
        Assert.DoesNotContain(pending, t => t.ApprovalTaskId.Value == _hiddenPendingTask);
    }

    /// <summary>Inserts a workflow in a project with a run and a task: Resolved (resolved by the seeded user) or Pending (assigned to the seeded user).</summary>
    /// <param name="projectId">The workflow's project.</param>
    /// <param name="resolved">True for a Resolved task, false for a Pending one.</param>
    /// <returns>The task id.</returns>
    private async Task<Guid> NewTaskAsync(Guid projectId, bool resolved)
    {
        Guid w = Guid.NewGuid(), v = Guid.NewGuid(), r = Guid.NewGuid(), task = Guid.NewGuid();
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = @"
            INSERT INTO registry.WorkflowDefinitions (WorkflowId, TenantId, Name, Description, CreatedBy, CreatedAt, ProjectId)
            VALUES (@W, @T, @N, 'membership scale test', @C, SYSUTCDATETIME(), @P);
            INSERT INTO registry.WorkflowVersions (WorkflowVersionId, WorkflowId, VersionNumber, GraphDocument, ContentHash, Status, AuthorId, CreatedAt)
            VALUES (@V, @W, 1, '{}', HASHBYTES('SHA2_256', '{}'), 'Draft', @C, SYSUTCDATETIME());
            INSERT INTO execution.RunHistory (RunId, TenantId, WorkflowVersionId, TriggerId, Status, DtfInstanceId, StartedAt, CompletedAt)
            VALUES (@R, @T, @V, NULL, 'Running', @Rs, SYSUTCDATETIME(), NULL);
            INSERT INTO hitl.ApprovalTasks (ApprovalTaskId, RunId, NodeId, Status, AssigneeRule, SlaDeadline, ResolvedBy, Decision, ResolvedAt, CreatedAt)
            VALUES (@K, @R, 'gate', @S, @Rule, DATEADD(hour, 1, SYSUTCDATETIME()), @RB, @D, @RA, SYSUTCDATETIME());";
        command.Parameters.AddWithValue("@S", resolved ? "Resolved" : "Pending");
        command.Parameters.AddWithValue("@Rule", $"user:{_user}");
        command.Parameters.AddWithValue("@RB", resolved ? (object)_user : DBNull.Value);
        command.Parameters.AddWithValue("@D", resolved ? (object)"Approved" : DBNull.Value);
        command.Parameters.AddWithValue("@RA", resolved ? (object)DateTime.UtcNow : DBNull.Value);
        command.Parameters.AddWithValue("@W", w);
        command.Parameters.AddWithValue("@T", _seed.TenantId);
        command.Parameters.AddWithValue("@N", $"scale-{w:N}");
        command.Parameters.AddWithValue("@C", _seed.CreatedBy);
        command.Parameters.AddWithValue("@P", projectId);
        command.Parameters.AddWithValue("@V", v);
        command.Parameters.AddWithValue("@R", r);
        command.Parameters.AddWithValue("@Rs", r.ToString());
        command.Parameters.AddWithValue("@K", task);
        command.Parameters.AddWithValue("@U", _user);
        await command.ExecuteNonQueryAsync();
        return task;
    }
}
