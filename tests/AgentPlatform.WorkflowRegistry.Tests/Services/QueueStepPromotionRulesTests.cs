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
        PromotionGraphValidator.Validate(graph, NoScopes, null, null, null, Guid.NewGuid(), queuesOfWorkflowProject: queues).Select(i => i.Code).ToList();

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

    private static IReadOnlyList<string> Issues(string type, Dictionary<string, string> properties, out IReadOnlyList<PromotionIssue> all)
    {
        var queue = Guid.NewGuid();
        properties.TryAdd("QueueId", queue.ToString());
        properties.TryAdd("Content", "{\"a\":\"{{item.x}}\"}");
        all = PromotionGraphValidator.Validate(Graph(type, properties), NoScopes, null, null, null, Guid.NewGuid(), queuesOfWorkflowProject: new[] { queue }).ToList();
        return all.Select(i => i.Code).ToList();
    }

    /// <summary>The not-in-project refusal reads exactly like the Studio warning, and carries the node id.</summary>
    [Fact]
    public void TheNotInProjectMessage_MatchesTheStudioWarning()
    {
        var issues = PromotionGraphValidator.Validate(Graph("queue.add_item", new Dictionary<string, string> { ["QueueId"] = Guid.NewGuid().ToString(), ["Content"] = "{}" }), NoScopes, null, null, null, Guid.NewGuid(), queuesOfWorkflowProject: Array.Empty<Guid>());
        var issue = Assert.Single(issues, i => i.Code == "QUEUE_NOT_IN_PROJECT");
        Assert.Equal("The saved work queue isn't in this project. Choose a work queue of this project before promoting.", issue.Message);
        Assert.Equal("q", issue.NodeId);
    }

    /// <summary>A bulk add needs Rows; the mode, OnDuplicate and MaxRows have fixed value sets; a good bulk step has no issue.</summary>
    [Fact]
    public void TheBulkProperties_AreValidated()
    {
        Assert.Empty(Issues("queue.add_item", new Dictionary<string, string> { ["Mode"] = "bulk", ["Rows"] = "{{nodes.r.output.rows}}", ["OnDuplicate"] = "fail", ["MaxRows"] = "500" }, out _));
        Assert.Empty(Issues("queue.add_item", new Dictionary<string, string> { ["Mode"] = "single" }, out _));
        Assert.Contains("QUEUE_ROWS_REQUIRED", Issues("queue.add_item", new Dictionary<string, string> { ["Mode"] = "bulk" }, out _));
        Assert.Contains("QUEUE_MODE_INVALID", Issues("queue.add_item", new Dictionary<string, string> { ["Mode"] = "swarm" }, out _));
        Assert.Contains("QUEUE_ON_DUPLICATE_INVALID", Issues("queue.add_item", new Dictionary<string, string> { ["Mode"] = "bulk", ["Rows"] = "x", ["OnDuplicate"] = "overwrite" }, out _));
        foreach (var bad in new[] { "0", "501", "many", "-1" })
        {
            Assert.Contains("QUEUE_MAX_ROWS_INVALID", Issues("queue.add_item", new Dictionary<string, string> { ["Mode"] = "bulk", ["Rows"] = "x", ["MaxRows"] = bad }, out _));
        }
    }

    /// <summary>Content is required in both modes (the existing missing-property rule).</summary>
    [Fact]
    public void Content_IsRequiredInBulkToo()
    {
        var queue = Guid.NewGuid();
        var properties = new Dictionary<string, string> { ["QueueId"] = queue.ToString(), ["Mode"] = "bulk", ["Rows"] = "x" };
        var codes = PromotionGraphValidator.Validate(Graph("queue.add_item", properties), NoScopes, null, null, null, Guid.NewGuid(), queuesOfWorkflowProject: new[] { queue }).Select(i => i.Code).ToList();
        Assert.Contains("MISSING_REQUIRED_PROPERTY", codes);
    }

    /// <summary>Reporting fields: a well-formed list passes on both steps; too many, repeated or unsafe names, a bad type or a wrong shape are refused.</summary>
    [Theory]
    [InlineData("queue.add_item")]
    [InlineData("terminal")]
    public void TheReportingFields_AreValidated(string type)
    {
        var good = "[{\"name\":\"amount\",\"value\":\"{{item.Amount}}\",\"type\":\"number\"},{\"name\":\"d\",\"value\":\"2026-11-28\",\"type\":\"Date\"}]";
        Assert.DoesNotContain("QUEUE_FIELDS_INVALID", Issues(type, new Dictionary<string, string> { ["ReportingFields"] = good }, out _));
        var many = "[" + string.Join(",", Enumerable.Range(0, 31).Select(i => "{\"name\":\"f" + i + "\",\"value\":1,\"type\":\"number\"}")) + "]";
        var bad = new[]
        {
            many,
            "[{\"name\":\"a\",\"value\":1,\"type\":\"number\"},{\"name\":\"A\",\"value\":2,\"type\":\"number\"}]",
            "[{\"name\":\"bad name\",\"value\":1,\"type\":\"number\"}]",
            "[{\"name\":\"a\",\"value\":1,\"type\":\"decimal\"}]",
            "[{\"name\":\"a\",\"type\":\"number\"}]",
            "[{\"name\":\"a\",\"value\":1,\"type\":\"number\",\"extra\":1}]",
            "{\"name\":\"a\"}",
            "not json",
        };
        foreach (var list in bad)
        {
            Assert.Contains("QUEUE_FIELDS_INVALID", Issues(type, new Dictionary<string, string> { ["ReportingFields"] = list }, out _));
        }
    }

    /// <summary>The End step's reason code must be 1 to 50 capitals, digits and underscores; an over-long literal error message is refused; a bound one is judged at run time.</summary>
    [Fact]
    public void TheEndStepReasonCodeAndMessage_AreValidated()
    {
        Assert.DoesNotContain("TERMINAL_REASON_CODE_INVALID", Issues("terminal", new Dictionary<string, string> { ["Outcome"] = "Failed", ["ReasonCode"] = "TOTAL_MISMATCH_2" }, out _));
        foreach (var bad in new[] { "lower", "HAS SPACE", "{{input.code}}", new string('A', 51) })
        {
            Assert.Contains("TERMINAL_REASON_CODE_INVALID", Issues("terminal", new Dictionary<string, string> { ["Outcome"] = "Failed", ["ReasonCode"] = bad }, out _));
        }

        Assert.Contains("TERMINAL_ERROR_MESSAGE_TOO_LONG", Issues("terminal", new Dictionary<string, string> { ["Outcome"] = "Failed", ["ErrorMessage"] = new string('x', 501) }, out _));
        Assert.DoesNotContain("TERMINAL_ERROR_MESSAGE_TOO_LONG", Issues("terminal", new Dictionary<string, string> { ["Outcome"] = "Failed", ["ErrorMessage"] = "Total mismatch for {{nodes.a.output.invoice}}" }, out _));
    }
}
