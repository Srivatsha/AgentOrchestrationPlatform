// File: InMemoryWorkflowGraphRepository.cs
// The minimal Workflow Registry stub this chunk's brief calls for: "can be a stub
// service, but the graph document format must match WorkflowVersions.GraphDocument's
// real schema." It hardcodes exactly one sample graph - two real HTTP action nodes
// in sequence followed by a terminal node, mirroring the shape of the
// platform-flow-atlas.html §02 sample workflow (extract -> validate -> ... ) minus
// the Approvals/HITL and Validate-Fix loop pieces this chunk deliberately excludes.
// Swapping this out for a real registry.WorkflowVersions-backed implementation
// later requires touching nothing outside this one class, because everything else
// depends only on IWorkflowGraphRepository.

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AgentPlatform.Skeleton.Application.Exceptions;
using AgentPlatform.Skeleton.Application.Interfaces;
using AgentPlatform.Skeleton.Domain.Entities;
using AgentPlatform.Skeleton.Domain.Enums;

namespace AgentPlatform.Skeleton.Infrastructure.ExternalServices;

/// <summary>
/// A hardcoded, in-memory stand-in for the Workflow Registry. Always serves the
/// same single demo graph, keyed by <see cref="DemoWorkflowId"/>.
/// </summary>
public sealed class InMemoryWorkflowGraphRepository : IWorkflowGraphRepository
{
    /// <summary>The only workflow id this stub registry recognizes.</summary>
    public const string DemoWorkflowId = "demo-http-workflow";

    private readonly WorkflowGraphDocument _demoGraph = BuildDemoGraph();

    /// <summary>
    /// Fetches the graph document for the given workflow id.
    /// </summary>
    /// <param name="workflowId">The workflow whose graph should be fetched.</param>
    /// <param name="cancellationToken">Signaled if the caller gives up waiting.</param>
    /// <returns>The single hardcoded demo <see cref="WorkflowGraphDocument"/>.</returns>
    /// <exception cref="WorkflowNotFoundException">Thrown when <paramref name="workflowId"/> is not <see cref="DemoWorkflowId"/>.</exception>
    /// <remarks>
    /// Steps:
    /// 1. Compare the requested id against the one workflow this stub knows about.
    /// 2. Return the pre-built graph synchronously wrapped in a completed task -
    ///    a real registry implementation would await a database round trip here,
    ///    but this stub's whole point is to have zero external dependencies.
    /// </remarks>
    public Task<WorkflowGraphDocument> GetGraphAsync(string workflowId, CancellationToken cancellationToken)
    {
        if (!string.Equals(workflowId, DemoWorkflowId, StringComparison.Ordinal))
        {
            throw new WorkflowNotFoundException(workflowId);
        }

        return Task.FromResult(_demoGraph);
    }

    /// <summary>
    /// Builds the one sample graph this stub serves: two sequential real HTTP
    /// action nodes, followed by a terminal node, with a failure branch straight
    /// to the terminal node from the first action.
    /// </summary>
    /// <returns>A validated <see cref="WorkflowGraphDocument"/>.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Declare "fetch-zen" - an http.action node hitting a stable, unauthenticated
    ///    public GitHub endpoint (GET https://api.github.com/zen).
    /// 2. Declare "fetch-octocat" - a second, distinct http.action node (GET
    ///    https://api.github.com/octocat), giving the run two sequential real
    ///    outbound activity calls - this is what the process-restart proof
    ///    exercises: kill the Runner between these two activities and confirm the
    ///    replay resumes at "fetch-octocat" rather than re-running "fetch-zen".
    /// 3. Declare "complete" - a terminal node with no outgoing edges.
    /// 4. Wire edges: fetch-zen --OnSuccess--> fetch-octocat (the happy path this
    ///    demo actually exercises); fetch-zen --OnFailure--> complete (a branch
    ///    demonstrating the interpreter's generic conditional routing, not just a
    ///    straight line); fetch-octocat --Always--> complete.
    /// 5. Construct the WorkflowGraphDocument, which validates all of the above
    ///    structurally before this method returns it.
    /// </remarks>
    private static WorkflowGraphDocument BuildDemoGraph()
    {
        var fetchZen = new GraphNode(
            nodeId: "fetch-zen",
            nodeType: "http.action",
            displayName: "Fetch a GitHub zen quote",
            properties: new Dictionary<string, string>
            {
                ["url"] = "https://api.github.com/zen",
                ["method"] = "GET"
            });

        var fetchOctocat = new GraphNode(
            nodeId: "fetch-octocat",
            nodeType: "http.action",
            displayName: "Fetch the GitHub octocat ASCII art",
            properties: new Dictionary<string, string>
            {
                ["url"] = "https://api.github.com/octocat",
                ["method"] = "GET"
            });

        var complete = new GraphNode(
            nodeId: "complete",
            nodeType: "terminal",
            displayName: "Run complete",
            properties: new Dictionary<string, string>());

        var edges = new List<GraphEdge>
        {
            new("fetch-zen-to-octocat", fetchZen.NodeId, fetchOctocat.NodeId, EdgeConditionType.OnSuccess),
            new("fetch-zen-to-complete-on-failure", fetchZen.NodeId, complete.NodeId, EdgeConditionType.OnFailure),
            new("fetch-octocat-to-complete", fetchOctocat.NodeId, complete.NodeId, EdgeConditionType.Always)
        };

        return new WorkflowGraphDocument(
            workflowId: DemoWorkflowId,
            versionNumber: 1,
            startNodeId: fetchZen.NodeId,
            nodes: new List<GraphNode> { fetchZen, fetchOctocat, complete },
            edges: edges);
    }
}
