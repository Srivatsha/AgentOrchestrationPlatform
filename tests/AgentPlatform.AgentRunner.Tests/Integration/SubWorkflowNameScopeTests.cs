// File: SubWorkflowNameScopeTests.cs
// build-workflow-names-per-project: call-workflow (sub-workflow) nodes name their target by workflow ID, and the Runner's
// RegistrySubWorkflowVersionResolver only resolves a target in the CALLER's own project (or, for a no-project caller, another no-project
// workflow). With two projects of one tenant each holding a workflow with the SAME name, against the real database and the real
// resolver (no fakes), this proves the resolution is unambiguous: a caller reaches its own project's same-named target and gets that
// target's promoted version, never the other project's twin, and a cross-project id resolves to "nothing promoted" like a missing id.

namespace AgentPlatform.AgentRunner.Tests.Integration;

using AgentPlatform.AgentRunner.Infrastructure.ExternalServices;
using AgentPlatform.AgentRunner.Infrastructure.Options;
using AgentPlatform.AgentRunner.Tests.TestSupport;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

/// <summary>Sub-workflow resolution with duplicate workflow names across projects; see this file's header.</summary>
public sealed class SubWorkflowNameScopeTests : IAsyncLifetime
{
    private readonly SqlTestSupport.RowSet _rows = new();

    /// <summary>Nothing to prepare: the rows are made by each test and removed in <see cref="DisposeAsync"/> (xunit calls IAsyncLifetime, not IAsyncDisposable, on a test class).</summary>
    /// <returns>A completed task.</returns>
    public Task InitializeAsync() => Task.CompletedTask;

    /// <summary>Removes the projects and workflows this test seeded in the fixed Test Main tenant (queue step 16).</summary>
    /// <returns>A task that completes when removal was attempted.</returns>
    public async Task DisposeAsync() => await _rows.DisposeAsync();

    private const string Graph = "{\"startNodeId\":\"start\",\"nodes\":[{\"nodeId\":\"start\",\"nodeType\":\"terminal\",\"displayName\":\"Start\",\"properties\":{}}],\"edges\":[]}";

    /// <summary>Builds the real resolver over the test database for the Dev environment.</summary>
    private static RegistrySubWorkflowVersionResolver Resolver() =>
        new(SqlTestSupport.ConnectionString, Options.Create(new AgentRunnerOptions { ServedEnvironment = "Dev" }), NullLogger<RegistrySubWorkflowVersionResolver>.Instance);

    /// <summary>Inserts a project for the tenant (removed again when the test ends).</summary>
    private async Task<Guid> InsertProjectAsync(SqlConnection connection, Guid tenantId, Guid createdBy, string name)
    {
        var projectId = Guid.NewGuid();
        _rows.AddProject(projectId);
        await using var command = connection.CreateCommand();
        command.CommandText = "INSERT INTO projects.Projects (ProjectId, TenantId, Name, StatusId, CreatedBy, CreatedAt) VALUES (@P, @T, @N, 1, @U, SYSUTCDATETIME());";
        command.Parameters.AddWithValue("@P", projectId);
        command.Parameters.AddWithValue("@T", tenantId);
        command.Parameters.AddWithValue("@N", name);
        command.Parameters.AddWithValue("@U", createdBy);
        await command.ExecuteNonQueryAsync();
        return projectId;
    }

    /// <summary>Inserts a workflow (given name and project, null for none) with one version promoted to Dev.</summary>
    private async Task<(Guid WorkflowId, Guid VersionId)> InsertPromotedWorkflowAsync(SqlConnection connection, Guid tenantId, Guid author, string name, Guid? projectId)
    {
        var workflowId = Guid.NewGuid();
        _rows.AddWorkflow(workflowId);
        var versionId = Guid.NewGuid();
        await using var command = connection.CreateCommand();
        command.CommandText = @"
            INSERT INTO registry.WorkflowDefinitions (WorkflowId, TenantId, Name, Description, CreatedBy, CreatedAt, ProjectId)
            VALUES (@W, @T, @N, 'sub-workflow name scope test', @U, SYSUTCDATETIME(), @P);
            INSERT INTO registry.WorkflowVersions (WorkflowVersionId, WorkflowId, VersionNumber, GraphDocument, ContentHash, Status, AuthorId, CreatedAt)
            VALUES (@V, @W, 1, @G, HASHBYTES('SHA2_256', @G), 'Draft', @U, SYSUTCDATETIME());
            INSERT INTO registry.WorkflowPromotions (WorkflowId, Environment, PromotedVersionId) VALUES (@W, 'Dev', @V);";
        command.Parameters.AddWithValue("@W", workflowId);
        command.Parameters.AddWithValue("@T", tenantId);
        command.Parameters.AddWithValue("@N", name);
        command.Parameters.AddWithValue("@U", author);
        command.Parameters.AddWithValue("@P", (object?)projectId ?? DBNull.Value);
        command.Parameters.AddWithValue("@V", versionId);
        command.Parameters.AddWithValue("@G", Graph);
        await command.ExecuteNonQueryAsync();
        return (workflowId, versionId);
    }

    /// <summary>
    /// Two projects each hold a caller and a target, all four named identically per role; each caller resolves exactly its own project's target
    /// version, a cross-project target id resolves to nothing, and a no-project caller reaches neither project's target.
    /// </summary>
    [Fact]
    public async Task Resolve_WithSameNamedWorkflowsInTwoProjects_StaysInsideTheCallersProject()
    {
        await using var connection = await SqlTestSupport.OpenConnectionAsync();
        var tenantId = await SqlTestSupport.SeedTenantAsync(connection, "Test Main");
        var author = await SqlTestSupport.SeedUserAsync(connection, tenantId, "Sub workflow author");
        var tag = Guid.NewGuid().ToString("N")[..8];
        string parentName = "Parent-" + tag, childName = "Shared-Child-" + tag; // same per role across projects, unique per run (Test Main is shared)
        var projectA = await InsertProjectAsync(connection, tenantId, author, "A-" + tag);
        var projectB = await InsertProjectAsync(connection, tenantId, author, "B-" + tag);
        var (callerA, _) = await InsertPromotedWorkflowAsync(connection, tenantId, author, parentName, projectA);
        var (callerB, _) = await InsertPromotedWorkflowAsync(connection, tenantId, author, parentName, projectB);
        var (callerNone, _) = await InsertPromotedWorkflowAsync(connection, tenantId, author, parentName, null);
        var (targetA, versionA) = await InsertPromotedWorkflowAsync(connection, tenantId, author, childName, projectA);
        var (targetB, versionB) = await InsertPromotedWorkflowAsync(connection, tenantId, author, childName, projectB);
        var (targetNone, versionNone) = await InsertPromotedWorkflowAsync(connection, tenantId, author, childName, null);
        var resolver = Resolver();

        Assert.Equal(versionA, await resolver.ResolvePromotedVersionAsync(tenantId, callerA, targetA, CancellationToken.None));
        Assert.Equal(versionB, await resolver.ResolvePromotedVersionAsync(tenantId, callerB, targetB, CancellationToken.None));
        Assert.Equal(versionNone, await resolver.ResolvePromotedVersionAsync(tenantId, callerNone, targetNone, CancellationToken.None));

        Assert.Null(await resolver.ResolvePromotedVersionAsync(tenantId, callerA, targetB, CancellationToken.None));
        Assert.Null(await resolver.ResolvePromotedVersionAsync(tenantId, callerB, targetA, CancellationToken.None));
        Assert.Null(await resolver.ResolvePromotedVersionAsync(tenantId, callerNone, targetA, CancellationToken.None));
        Assert.Null(await resolver.ResolvePromotedVersionAsync(tenantId, callerA, targetNone, CancellationToken.None));
        Assert.Null(await resolver.ResolvePromotedVersionAsync(tenantId, callerA, Guid.NewGuid(), CancellationToken.None));
    }
}
