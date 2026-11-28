// File: QueueStepPromotionRulesTests.cs
// Pure-logic tests of the queue step rules of PromotionGraphValidator (build-queue-dispatch, threat note QD-C20 and amendment QD-A10): queue.add_item and queue.read_items are known node
// types that need QueueId (and Content for the add step); the QueueId must be one well-formed GUID, and it must be a queue of the workflow's OWN project: the check is required, not
// conditional, so a graph validated without the lookup result is refused. The real lookup (queues.WorkQueues by tenant, project and id) is exercised through promotion in the
// PlatformApi host tests and the Agent Runner suite.

using AgentPlatform.WorkflowRegistry.Application.Validation;
using AgentPlatform.WorkflowRegistry.Domain.Entities;
using AgentPlatform.WorkflowRegistry.Domain.Enums;

namespace AgentPlatform.WorkflowRegistry.Tests.Services;

/// <summary>Queue step rules of the promotion gate.</summary>
public class QueueStepPromotionRulesTests
{
    private static readonly IReadOnlyCollection<(string, string)> NoScopes = Array.Empty<(string, string)>();

    private static WorkflowGraphDocument Graph(string type, Dictionary<string, string> properties) => new(
        "q",
        new[] { new GraphNode("q", type, "Queue step", properties), new GraphNode("end", "terminal", null, new Dictionary<string, string>()) },
        new[] { new GraphEdge("e", "q", "end", EdgeConditionType.Always) });

    private static IReadOnlyList<string> Codes(WorkflowGraphDocument graph, IReadOnlyCollection<Guid>? queues) =>
        PromotionGraphValidator.Validate(graph, NoScopes, null, null, null, Guid.NewGuid(), queues).Select(i => i.Code).ToList();

    /// <summary>A queue of the workflow's own project, well formed, is accepted for both steps.</summary>
    [Theory]
    [InlineData("queue.add_item")]
    [InlineData("queue.read_items")]
    public void AQueueOfTheOwnProject_IsAccepted(string type)
    {
        var queue = Guid.NewGuid();
        var properties = new Dictionary<string, string> { ["QueueId"] = queue.ToString(), ["Content"] = "{\"a\":\"{{item.x}}\"}" };
        Assert.Empty(Codes(Graph(type, properties), new[] { queue }));
    }

    /// <summary>The check is required: with no lookup result, or a queue that is not in the project, the step is refused.</summary>
    [Theory]
    [InlineData("queue.add_item")]
    [InlineData("queue.read_items")]
    public void AQueueNotInTheProject_IsRefused_AndSoIsAMissingLookup(string type)
    {
        var queue = Guid.NewGuid();
        var properties = new Dictionary<string, string> { ["QueueId"] = queue.ToString(), ["Content"] = "{}" };
        Assert.Contains("QUEUE_NOT_IN_PROJECT", Codes(Graph(type, properties), new[] { Guid.NewGuid() }));
        Assert.Contains("QUEUE_NOT_IN_PROJECT", Codes(Graph(type, properties), Array.Empty<Guid>()));
        Assert.Contains("QUEUE_NOT_IN_PROJECT", Codes(Graph(type, properties), null));
    }

    /// <summary>A QueueId that is a binding, text or the empty GUID is QUEUE_ID_INVALID; a missing QueueId (or Content on the add step) is the usual missing-property issue.</summary>
    [Fact]
    public void AMalformedOrMissingQueueId_IsRefused()
    {
        foreach (var bad in new[] { "{{input.queue}}", "not-a-guid", "00000000-0000-0000-0000-000000000000", Guid.NewGuid().ToString("N") })
        {
            Assert.Contains("QUEUE_ID_INVALID", Codes(Graph("queue.add_item", new Dictionary<string, string> { ["QueueId"] = bad, ["Content"] = "{}" }), Array.Empty<Guid>()));
        }

        var missing = Codes(Graph("queue.add_item", new Dictionary<string, string>()), Array.Empty<Guid>());
        Assert.Equal(2, missing.Count(c => c == "MISSING_REQUIRED_PROPERTY"));
        Assert.Equal(1, Codes(Graph("queue.read_items", new Dictionary<string, string>()), Array.Empty<Guid>()).Count(c => c == "MISSING_REQUIRED_PROPERTY"));
        Assert.DoesNotContain("UNKNOWN_NODE_TYPE", missing);
    }
}
