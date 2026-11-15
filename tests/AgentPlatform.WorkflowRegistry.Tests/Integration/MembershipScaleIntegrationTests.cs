// File: MembershipScaleIntegrationTests.cs
// build-membership-hardening, "no parameter ceiling": real-database proof that the Registry's membership-filtered reads
// (workflow list, release overview, agent "where used") work for a caller who is a member of MORE than 2,100 projects
// (SQL Server's per-command parameter limit is about 2,100). The three readers take the caller's accessible project ids
// and must bind them as ONE parameter (EF Core 8 translates a captured list's Contains into a single OPENJSON
// parameter); these tests pin that behaviour so a later change cannot reintroduce one parameter per project.
// One throwaway tenant: a user in 2,300 projects (set-based seed), a workflow in a member project and one in the
// non-member project, each with a draft version whose graph pins the same agent version. Each test passes the 2,300
// member project ids and asserts the member workflow is present and the non-member workflow absent.

using AgentPlatform.WorkflowRegistry.Application.Validation;
using AgentPlatform.WorkflowRegistry.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Xunit;

namespace AgentPlatform.WorkflowRegistry.Tests.Integration;

/// <summary>Registry membership-filtered reads for a caller in more than 2,100 projects; see this file's header.</summary>
public sealed class MembershipScaleIntegrationTests : IAsyncLifetime
{
    private readonly Guid _pinnedAgentVersion = Guid.NewGuid();
    private MassMembershipSeed _seed = null!;
    private Guid _memberUser;
    private Guid _memberWorkflow;
    private Guid _hiddenWorkflow;

    /// <summary>Seeds the tenant, the 2,300 member projects and one workflow with a pinning draft in a member and in the non-member project.</summary>
    public async Task InitializeAsync()
    {
        var (seed, users) = await MassMembershipSeed.CreateAsync(TestSupport.ConnectionString, "Author");
        _seed = seed;
        _memberUser = users["Author"];
        _memberWorkflow = await NewWorkflowAsync(_seed.MemberProjectIds[0]);
        _hiddenWorkflow = await NewWorkflowAsync(_seed.NonMemberProjectId);
    }

    /// <summary>Removes the workflows, versions, projects, members, users and tenant.</summary>
    public async Task DisposeAsync()
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = @"DELETE FROM registry.WorkflowVersions WHERE WorkflowId IN (SELECT WorkflowId FROM registry.WorkflowDefinitions WHERE TenantId = @T);
                                DELETE FROM registry.WorkflowDefinitions WHERE TenantId = @T;";
        command.Parameters.AddWithValue("@T", _seed.TenantId);
        await command.ExecuteNonQueryAsync();
        await _seed.CleanupAsync(new[] { _memberUser });
    }

    /// <summary>The workflow list (EfWorkflowDefinitionStore.ListAsync) with 2,300 accessible projects returns the member workflow only.</summary>
    [Fact]
    public async Task WorkflowList_With2300AccessibleProjects_IncludesMemberWorkflow_ExcludesHiddenOne()
    {
        await using var context = TestSupport.BuildContext(_seed.TenantId);
        var store = new EfWorkflowDefinitionStore(context, new DefaultGraphStructuralValidator(), TimeProvider.System);

        var list = await store.ListAsync(null, _seed.MemberProjectIds);

        Assert.Contains(list, w => w.WorkflowId == _memberWorkflow);
        Assert.DoesNotContain(list, w => w.WorkflowId == _hiddenWorkflow);
    }

    /// <summary>The release overview (EfReleaseOverviewReader.GetPageAsync) with 2,300 accessible projects pages the member workflow only.</summary>
    [Fact]
    public async Task ReleaseOverview_With2300AccessibleProjects_IncludesMemberWorkflow_ExcludesHiddenOne()
    {
        await using var context = TestSupport.BuildContext(_seed.TenantId);

        var page = await new EfReleaseOverviewReader(context).GetPageAsync(null, 50, null, _seed.MemberProjectIds);

        Assert.Contains(page.Items, r => r.WorkflowId == _memberWorkflow);
        Assert.DoesNotContain(page.Items, r => r.WorkflowId == _hiddenWorkflow);
    }

    /// <summary>The agent "where used" read (EfAgentUsageReader) with 2,300 visible projects returns the member workflow's pin only.</summary>
    [Fact]
    public async Task AgentUsage_With2300VisibleProjects_IncludesMemberPin_ExcludesHiddenOne()
    {
        await using var context = TestSupport.BuildContext(_seed.TenantId);

        var result = await new EfAgentUsageReader(context).FindWorkflowVersionsPinningAsync(
            _seed.TenantId, new[] { _pinnedAgentVersion }, _seed.MemberProjectIds, CancellationToken.None);

        Assert.Contains(result.Workflows, w => w.WorkflowId == _memberWorkflow);
        Assert.DoesNotContain(result.Workflows, w => w.WorkflowId == _hiddenWorkflow);
    }

    /// <summary>Inserts a workflow in a project with one draft version whose graph pins <see cref="_pinnedAgentVersion"/>.</summary>
    /// <param name="projectId">The workflow's project.</param>
    /// <returns>The workflow id.</returns>
    private async Task<Guid> NewWorkflowAsync(Guid projectId)
    {
        var workflowId = Guid.NewGuid();
        var graph = "{\"StartNodeId\":\"n1\",\"Nodes\":[{\"NodeId\":\"n1\",\"NodeType\":\"agent.invoke\",\"DisplayName\":\"x\",\"Properties\":{\"AgentVersionId\":\"" + _pinnedAgentVersion + "\"}}],\"Edges\":[]}";
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = @"
            INSERT INTO registry.WorkflowDefinitions (WorkflowId, TenantId, Name, Description, CreatedBy, CreatedAt, ProjectId)
            VALUES (@W, @T, @N, 'membership scale test', @U, SYSUTCDATETIME(), @P);
            INSERT INTO registry.WorkflowVersions (WorkflowVersionId, WorkflowId, VersionNumber, GraphDocument, ContentHash, Status, AuthorId, CreatedAt)
            VALUES (NEWID(), @W, 1, @G, HASHBYTES('SHA2_256', @G), 'Draft', @U, SYSUTCDATETIME());";
        command.Parameters.AddWithValue("@W", workflowId);
        command.Parameters.AddWithValue("@T", _seed.TenantId);
        command.Parameters.AddWithValue("@N", $"scale-{workflowId:N}");
        command.Parameters.AddWithValue("@U", _seed.CreatedBy);
        command.Parameters.AddWithValue("@P", projectId);
        command.Parameters.AddWithValue("@G", graph);
        await command.ExecuteNonQueryAsync();
        return workflowId;
    }
}
