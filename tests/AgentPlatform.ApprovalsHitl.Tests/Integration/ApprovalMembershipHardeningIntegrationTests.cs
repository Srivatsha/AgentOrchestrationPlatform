// File: ApprovalMembershipHardeningIntegrationTests.cs
// Real-database proofs for build-membership-hardening items 3 and 6, wired through the SAME policy seam production uses
// (ApprovalsProjectAccess over SqlProjectAccessPolicy over the database personas):
//   * Item 3 - an approval assigned to a role notifies only approvers who are members of the run's project or tenant
//     Admins (personas.manage); a run whose workflow has no project keeps tenant-wide behaviour; another tenant's role
//     holders are never notified.
//   * Item 6 - the single Admin check is personas.manage: an Admin may resolve a task that is not assigned to them, an
//     ordinary non-assignee may not, and SLA escalation recipients are the tenant's personas.manage holders.
// Seeded rows are removed in DisposeAsync. Tenants and users are the fixed Test Settings (main) and Test Isolation (other) tenants and their fixed users,
// held under the locks; the two CUSTOM PERSONAS of item 6 (Q4) are the one thing still inserted: LEFT (queue step 16) - tenancy.Roles has no fixed custom
// role, the test proves that a custom persona with personas.manage is an Admin and a look-alike name is not, so it must create (and delete) those two roles.

namespace AgentPlatform.ApprovalsHitl.Tests.Integration;

using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging.Abstractions;

using AgentPlatform.ApprovalsHitl.Api.Auth;
using AgentPlatform.ApprovalsHitl.Application.Interfaces;
using AgentPlatform.ApprovalsHitl.Application.Models;
using AgentPlatform.ApprovalsHitl.Application.Services;
using AgentPlatform.ApprovalsHitl.Domain.Entities;
using AgentPlatform.ApprovalsHitl.Domain.ValueObjects;
using AgentPlatform.ApprovalsHitl.Infrastructure.Persistence;
using AgentPlatform.ApprovalsHitl.Tests.Fakes;
using AgentPlatform.ProjectsService.Infrastructure.Persistence;

using Xunit;

/// <summary>Seeds a tenant with a project, a member approver, a non-member approver and an Admin, plus a foreign tenant approver.</summary>
public sealed class ApprovalMembershipHardeningIntegrationTests : IAsyncLifetime
{
    private Guid _tenant, _otherTenant, _project, _memberUser, _nonMemberUser, _adminUser, _otherTenantUser;
    private Guid _projectRun, _noProjectRun, _otherTenantProjectRun;
    private Guid _customAdminUser, _lookalikeUser;
    private string _customRoleName = "", _lookalikeRoleName = "";

    private IAsyncDisposable? _hold;

    /// <summary>Deletes orphan temporary roles (named Admin-&lt;8 hex&gt; or mh-ops-&lt;8 hex&gt;, held by no user and no project member) with their permissions, in one transaction.</summary>
    /// <param name="connection">An open connection.</param>
    /// <returns>A task that completes when the cleanup transaction committed.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Begin a transaction. 2. Delete the RolePermissions of orphan temporary roles; the pattern is eight hex characters after the exact prefix, so none of the six real personas
    /// (Admin, Project Owner, Author, Approver, Viewer, Operator) can match. 3. Delete the orphan roles themselves. 4. Commit.
    /// Callers hold Test Settings, so no concurrent hardening test owns a role that is "orphan" only because it is still being built.
    /// </remarks>
    private static async Task DeleteOrphanTemporaryRolesAsync(SqlConnection connection)
    {
        const string orphans = @"SELECT r.RoleId FROM tenancy.Roles r
            WHERE (r.Name LIKE 'Admin-[0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f]' OR r.Name LIKE 'mh-ops-[0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f]')
              AND NOT EXISTS (SELECT 1 FROM tenancy.TenantUserRoles x WHERE x.RoleId = r.RoleId)
              AND NOT EXISTS (SELECT 1 FROM projects.ProjectMembers m WHERE m.RoleId = r.RoleId)";
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync();
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"DELETE FROM tenancy.RolePermissions WHERE RoleId IN ({orphans}); DELETE FROM tenancy.Roles WHERE RoleId IN ({orphans});";
        await command.ExecuteNonQueryAsync();
        await transaction.CommitAsync();
    }

    /// <inheritdoc />
    /// <remarks>Steps: 1. Take the tenant holds. 2. Heal stale orphan temporary roles of killed runs. 3. Seed; on any failure run the same cleanup (this fixture's own roles then have grants removed by the hold) and rethrow.</remarks>
    public async Task InitializeAsync()
    {
        _hold = await TestSupport.HoldTenantsAsync(withOther: true);
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        await DeleteOrphanTemporaryRolesAsync(connection);
        try
        {
            await SeedAsync(connection);
        }
        catch
        {
            try
            {
                await DisposeAsync();
            }
            catch (Exception)
            {
                // The original seeding failure is the one to report.
            }

            throw;
        }
    }

    /// <summary>Seeds the tenants' users, grants, the two custom roles, the project and the runs.</summary>
    /// <param name="connection">An open connection.</param>
    private async Task SeedAsync(SqlConnection connection)
    {
        var tag = Guid.NewGuid().ToString("N")[..8];
        _tenant = await TestSupport.SeedTenantAsync(connection, "mh-" + tag);
        _otherTenant = await TestSupport.SeedOtherTenantAsync(connection);
        _memberUser = await TestSupport.SeedUserAsync(connection, _tenant, "Member Approver");
        _nonMemberUser = await TestSupport.SeedUserAsync(connection, _tenant, "Non-member Approver");
        _adminUser = await TestSupport.SeedUserAsync(connection, _tenant, "Tenant Admin");
        _otherTenantUser = await TestSupport.SeedUserAsync(connection, _otherTenant, "Other Tenant Approver");
        foreach (var user in new[] { _memberUser, _nonMemberUser, _adminUser })
        {
            await TestSupport.GrantRoleAsync(connection, _tenant, user, "Approver");
        }

        await TestSupport.GrantRoleAsync(connection, _tenant, _adminUser, "Admin");
        await TestSupport.GrantRoleAsync(connection, _otherTenant, _otherTenantUser, "Approver");

        // Q4: two custom personas. One holds personas.manage under a non-Admin name; the lookalike is named like Admin but holds nothing.
        _customAdminUser = await TestSupport.SeedUserAsync(connection, _tenant, "Custom Persona Admin");
        _lookalikeUser = await TestSupport.SeedUserAsync(connection, _tenant, "Admin Lookalike");
        _customRoleName = "mh-ops-" + tag;
        _lookalikeRoleName = "Admin-" + tag;
        await using (var roleCommand = connection.CreateCommand())
        {
            roleCommand.CommandText = @"
                INSERT INTO tenancy.Roles (Name) VALUES (@Custom), (@Lookalike);
                INSERT INTO tenancy.RolePermissions (RoleId, PermissionId)
                SELECT r.RoleId, p.PermissionId FROM tenancy.Roles r CROSS JOIN tenancy.Permissions p
                WHERE r.Name = @Custom AND p.Code = 'personas.manage';";
            roleCommand.Parameters.AddWithValue("@Custom", _customRoleName);
            roleCommand.Parameters.AddWithValue("@Lookalike", _lookalikeRoleName);
            await roleCommand.ExecuteNonQueryAsync();
        }

        await TestSupport.GrantRoleAsync(connection, _tenant, _customAdminUser, _customRoleName);
        await TestSupport.GrantRoleAsync(connection, _tenant, _lookalikeUser, _lookalikeRoleName);

        _project = Guid.NewGuid();
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = @"
                INSERT INTO projects.Projects (ProjectId, TenantId, Name, StatusId, CreatedBy, CreatedAt)
                VALUES (@P, @T, @N, 1, @U, SYSUTCDATETIME());
                INSERT INTO projects.ProjectMembers (ProjectId, UserId, RoleId, AddedAt, TenantId)
                SELECT @P, @U, RoleId, SYSUTCDATETIME(), @T FROM tenancy.Roles WHERE Name = 'Project Owner';";
            command.Parameters.AddWithValue("@P", _project);
            command.Parameters.AddWithValue("@T", _tenant);
            command.Parameters.AddWithValue("@N", "mh-project-" + tag);
            command.Parameters.AddWithValue("@U", _memberUser);
            await command.ExecuteNonQueryAsync();
        }

        _projectRun = await SeedRunAsync(connection, _tenant, "mh-wf-p-" + tag, _project);
        _noProjectRun = await SeedRunAsync(connection, _tenant, "mh-wf-n-" + tag, null);
        _otherTenantProjectRun = await SeedRunAsync(connection, _otherTenant, "mh-wf-o-" + tag, null);
    }

    /// <summary>Removes the two custom roles (after their grants), then releases the tenant hold, which purges the runs, tasks and workflows and whose reset removes the project and the grants.</summary>
    /// <remarks>Steps: 1. Delete the custom roles' grants, permissions and the roles themselves. 2. Dispose the hold (purge, then the lock reset).</remarks>
    public async Task DisposeAsync()
    {
        try
        {
            await using var connection = new SqlConnection(TestSupport.ConnectionString);
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = @"
                DELETE FROM tenancy.TenantUserRoles WHERE RoleId IN (SELECT RoleId FROM tenancy.Roles WHERE Name IN (@CR, @LR));
                DELETE FROM tenancy.RolePermissions WHERE RoleId IN (SELECT RoleId FROM tenancy.Roles WHERE Name IN (@CR, @LR));
                DELETE FROM tenancy.Roles WHERE Name IN (@CR, @LR);";
            command.Parameters.AddWithValue("@CR", _customRoleName);
            command.Parameters.AddWithValue("@LR", _lookalikeRoleName);
            await command.ExecuteNonQueryAsync();
        }
        finally
        {
            if (_hold is not null)
            {
                await _hold.DisposeAsync();
                _hold = null;
            }
        }
    }

    /// <summary>Inserts a workflow (optionally in a project), its version and a Running run.</summary>
    /// <param name="connection">Open connection.</param>
    /// <param name="tenantId">Owning tenant.</param>
    /// <param name="workflowName">Unique name.</param>
    /// <param name="projectId">The workflow's project, or null.</param>
    /// <returns>The run id.</returns>
    private static async Task<Guid> SeedRunAsync(SqlConnection connection, Guid tenantId, string workflowName, Guid? projectId)
    {
        var versionId = await TestSupport.SeedWorkflowVersionAsync(connection, tenantId, workflowName);
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = @"UPDATE registry.WorkflowDefinitions SET ProjectId = @P
                WHERE WorkflowId = (SELECT WorkflowId FROM registry.WorkflowVersions WHERE WorkflowVersionId = @V);";
            command.Parameters.AddWithValue("@P", (object?)projectId ?? DBNull.Value);
            command.Parameters.AddWithValue("@V", versionId);
            await command.ExecuteNonQueryAsync();
        }

        return await TestSupport.SeedRunHistoryAsync(connection, tenantId, versionId);
    }

    /// <summary>Builds the production-shaped policy adapter over the real database personas.</summary>
    private static ApprovalsProjectAccess BuildAccess() => RealApprovalProjectAccess.Build();

    /// <summary>Dispatches a role:Approver task for a run and returns the recipient user ids the recording channel saw.</summary>
    /// <param name="tenantId">The run's tenant.</param>
    /// <param name="runId">The run.</param>
    private async Task<HashSet<Guid>> NotifiedAsync(Guid tenantId, Guid runId)
    {
        await using var db = TestSupport.BuildTenantScopedContext(tenantId);
        var channel = new RecordingNotificationChannel();
        var dispatcher = new NotificationDispatcher(new[] { channel }, new EfAssigneeResolutionService(db), new EfApprovalTaskStore(db), BuildAccess(), new NoLog(), TimeProvider.System, NullLogger<NotificationDispatcher>.Instance);
        var task = ApprovalTask.Create(new RunId(runId), "gate", AssigneeRule.Role("Approver"), TimeSpan.FromHours(1), DateTimeOffset.UtcNow);

        await dispatcher.DispatchAsync(task, tenantId, CancellationToken.None);

        return channel.Sent.Select(n => n.Recipient.UserId.Value).ToHashSet();
    }

    /// <summary>A project member and a tenant Admin are notified; a non-member role holder and a foreign-tenant approver are not.</summary>
    [Fact]
    public async Task ProjectRun_NotifiesMemberAndAdmin_NotNonMemberRoleHolder_NotOtherTenant()
    {
        var notified = await NotifiedAsync(_tenant, _projectRun);

        Assert.Contains(_memberUser, notified);
        Assert.Contains(_adminUser, notified);
        Assert.DoesNotContain(_nonMemberUser, notified);
        Assert.DoesNotContain(_otherTenantUser, notified);
    }

    /// <summary>A run whose workflow has no project keeps tenant-wide behaviour: every role holder of the tenant is notified.</summary>
    [Fact]
    public async Task NoProjectRun_NotifiesEveryRoleHolderOfTheTenant()
    {
        var notified = await NotifiedAsync(_tenant, _noProjectRun);

        Assert.Equal(new[] { _memberUser, _nonMemberUser, _adminUser }.OrderBy(g => g), notified.OrderBy(g => g));
    }

    /// <summary>Cross-tenant: the project lookup is constrained to the explicit tenant, and the other tenant's approver is only told about its own tenant's run.</summary>
    [Fact]
    public async Task CrossTenant_ProjectLookupIsTenantConstrained_AndOtherTenantOnlySeesItsOwnRun()
    {
        await using var db = TestSupport.BuildTenantFreeContext();
        var store = new EfApprovalTaskStore(db);

        var inProject = await store.GetProjectIdForTenantAsync(new RunId(_projectRun), _tenant);
        Assert.Equal(RunProjectLookupKind.Project, inProject.Kind);
        Assert.Equal(_project, inProject.ProjectId);
        Assert.Equal(RunProjectLookupKind.NotFound, (await store.GetProjectIdForTenantAsync(new RunId(_projectRun), _otherTenant)).Kind);
        Assert.Equal(RunProjectLookupKind.NoProject, (await store.GetProjectIdForTenantAsync(new RunId(_noProjectRun), _tenant)).Kind);

        var notified = await NotifiedAsync(_otherTenant, _otherTenantProjectRun);
        Assert.Equal(new[] { _otherTenantUser }, notified.ToArray());
    }

    /// <summary>S1: a run that does not resolve in the tenant (unknown run, or another tenant's run) fails closed - nobody is notified, unlike a genuine no-project run.</summary>
    [Fact]
    public async Task UnresolvableRun_FailsClosed_NotifiesNobody()
    {
        Assert.Empty(await NotifiedAsync(_tenant, Guid.NewGuid()));
        Assert.Empty(await NotifiedAsync(_tenant, _otherTenantProjectRun));
        Assert.NotEmpty(await NotifiedAsync(_tenant, _noProjectRun));
    }

    /// <summary>Q4: a custom persona that holds personas.manage (not named Admin) overrides a task assigned to someone else; a lookalike persona without the permission cannot.</summary>
    [Fact]
    public async Task CustomPersonaWithPersonasManage_IsAdmin_LookalikeWithoutPermissionIsNot()
    {
        await using var db = TestSupport.BuildTenantScopedContext(_tenant);
        var authorization = new ApprovalAuthorizationService(new EfAssigneeResolutionService(db), BuildAccess());
        var task = ApprovalTask.Create(new RunId(_noProjectRun), "gate", AssigneeRule.ForUser(new UserId(_memberUser)), TimeSpan.FromHours(1), DateTimeOffset.UtcNow);

        Assert.True(await authorization.CanResolveAsync(task, _tenant, new UserId(_customAdminUser), CancellationToken.None));
        Assert.False(await authorization.CanResolveAsync(task, _tenant, new UserId(_lookalikeUser), CancellationToken.None));

        var admins = (await new EfAssigneeResolutionService(db).ResolveTenantAdministratorsAsync(_tenant, CancellationToken.None)).Select(a => a.UserId.Value).ToHashSet();
        Assert.Contains(_customAdminUser, admins);
        Assert.DoesNotContain(_lookalikeUser, admins);
    }

    /// <summary>The single Admin check: an Admin resolves a task assigned to someone else; a non-assignee non-admin may not.</summary>
    [Fact]
    public async Task Authorization_AdminOverrideIsPersonasManage_NotARoleName()
    {
        await using var db = TestSupport.BuildTenantScopedContext(_tenant);
        var authorization = new ApprovalAuthorizationService(new EfAssigneeResolutionService(db), BuildAccess());
        var task = ApprovalTask.Create(new RunId(_noProjectRun), "gate", AssigneeRule.ForUser(new UserId(_memberUser)), TimeSpan.FromHours(1), DateTimeOffset.UtcNow);

        Assert.True(await authorization.CanResolveAsync(task, _tenant, new UserId(_memberUser), CancellationToken.None));
        Assert.True(await authorization.CanResolveAsync(task, _tenant, new UserId(_adminUser), CancellationToken.None));
        Assert.False(await authorization.CanResolveAsync(task, _tenant, new UserId(_nonMemberUser), CancellationToken.None));
    }

    /// <summary>SLA escalation recipients are the tenant's personas.manage holders, scoped to the tenant.</summary>
    [Fact]
    public async Task TenantAdministrators_AreThePersonasManageHolders_OfThatTenantOnly()
    {
        await using var db = TestSupport.BuildTenantScopedContext(_tenant);
        var resolver = new EfAssigneeResolutionService(db);

        var admins = await resolver.ResolveTenantAdministratorsAsync(_tenant, CancellationToken.None);

        Assert.Equal(new[] { _adminUser, _customAdminUser }.OrderBy(g => g), admins.Select(a => a.UserId.Value).OrderBy(g => g));
        Assert.Empty(await resolver.ResolveTenantAdministratorsAsync(_otherTenant, CancellationToken.None));
    }

    /// <summary>A notification log store that records nothing.</summary>
    private sealed class NoLog : IApprovalNotificationLogStore
    {
        /// <inheritdoc />
        public Task RecordAsync(ApprovalTaskId taskId, string channel, string sentTo, DateTimeOffset sentAt, AgentPlatform.ApprovalsHitl.Application.Models.NotificationResult result) => Task.CompletedTask;
    }
}
