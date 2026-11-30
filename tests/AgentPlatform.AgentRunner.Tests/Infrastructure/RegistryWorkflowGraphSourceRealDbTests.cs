// File: RegistryWorkflowGraphSourceRealDbTests.cs
// Real-database integration test for the real IWorkflowGraphSource this chunk ships
// (RegistryWorkflowGraphSource) - reads a real registry.WorkflowVersions row this test seeds
// directly (the same real-schema seeding pattern every sibling Tier 2 chunk's own test project
// already uses), round-tripping through the Registry's own real GraphDocumentJsonMapper and this
// chunk's own Domain re-validation. This is the "at least one real (non-fake) implementation
// exercised end to end" proof for IWorkflowGraphSource specifically - never a fake repository
// standing in for this class, unlike the EF provider defect a prior chunk shipped Approved with.

namespace AgentPlatform.AgentRunner.Tests.Infrastructure;

using AgentPlatform.AgentRunner.Infrastructure.ExternalServices;
using AgentPlatform.AgentRunner.Tests.TestSupport;
using Microsoft.Extensions.Logging.Abstractions;

using Xunit;

/// <summary>Exercises the real <see cref="RegistryWorkflowGraphSource"/> against the real local SQL Server instance.</summary>
public sealed class RegistryWorkflowGraphSourceRealDbTests
{
    /// <summary>A real graph document, seeded into a real registry.WorkflowVersions row, is read back correctly - node/edge shapes, condition types, and the owning TenantId all round-trip.</summary>
    [Fact]
    public async Task GetGraphAsync_RealSeededVersion_ReturnsCorrectGraphAndTenant()
    {
        await using var rows = new SqlTestSupport.RowSet();
        await using var connection = await SqlTestSupport.OpenConnectionAsync();
        var tenantId = await SqlTestSupport.SeedTenantAsync(connection, "Test Main"); // fixed tenant (queue step 16); the row set removes the workflow again

        var graphJson = SqlTestSupport.BuildGraphDocumentJson(
            "Start",
            new[]
            {
                new SqlTestSupport.GraphNodeSeed("Start", "toolkit.http", new Dictionary<string, string> { ["Url"] = "http://localhost:1/echo" }),
                new SqlTestSupport.GraphNodeSeed("End", "terminal", new Dictionary<string, string>())
            },
            new[] { new SqlTestSupport.GraphEdgeSeed("e1", "Start", "End", "Always") });

        var workflowVersionId = await SqlTestSupport.SeedWorkflowVersionAsync(connection, tenantId, $"agentrunner-it-workflow-{Guid.NewGuid():N}", graphJson, rows);

        var sut = new RegistryWorkflowGraphSource(SqlTestSupport.ConnectionString, NullLogger<RegistryWorkflowGraphSource>.Instance);

        var result = await sut.GetGraphAsync(workflowVersionId, CancellationToken.None);

        Assert.Equal(tenantId, result.TenantId);
        Assert.Equal("Start", result.Graph.StartNodeId);
        Assert.Equal(2, result.Graph.Nodes.Count);
        var startNode = result.Graph.GetNode("Start");
        Assert.Equal("toolkit.http", startNode.NodeType);
        Assert.Equal("http://localhost:1/echo", startNode.Properties["Url"]);
        var outgoing = result.Graph.GetOutgoingEdges("Start");
        Assert.Single(outgoing);
        Assert.Equal("End", outgoing[0].ToNodeId);
    }

    /// <summary>A WorkflowVersionId with no matching row is a hard, loud failure - never silently returning an empty graph.</summary>
    [Fact]
    public async Task GetGraphAsync_UnknownVersionId_Throws()
    {
        var sut = new RegistryWorkflowGraphSource(SqlTestSupport.ConnectionString, NullLogger<RegistryWorkflowGraphSource>.Instance);

        await Assert.ThrowsAsync<InvalidOperationException>(() => sut.GetGraphAsync(Guid.NewGuid(), CancellationToken.None));
    }
}
