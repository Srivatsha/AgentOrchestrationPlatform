// File: NodeEndTests.cs
// BE-C42: a browser session opened with closeOnFinish (or by a connection whose session mode is per node) is closed when the node that opened it ends. The REAL
// NodeExecutionActivity (the single activity every node runs through) calls the lifecycle seam in a finally block, so the session is closed after a success AND after a failure of
// the node, while a per-run session of the same run (and a session of another node) stays. The activity input and result stay ids and results only (BE-C54).

using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentRunner.Application.Models;
using AgentPlatform.AgentRunner.Infrastructure.Orchestration;
using AgentPlatform.BrowserEngine.Application.Sessions;
using AgentPlatform.BrowserEngine.Tests.TestSupport;
using DurableTask.Core;
using Microsoft.Extensions.Logging.Abstractions;
using System.Text.Json.Nodes;
using Xunit;

namespace AgentPlatform.BrowserEngine.Tests.Runtime;

/// <summary>Per-node sessions close at node end.</summary>
public sealed class NodeEndTests
{
    private sealed class OneExecutor : INodeExecutorRegistry, INodeExecutor
    {
        private readonly bool _throw;

        public OneExecutor(bool shouldThrow) => _throw = shouldThrow;

        public INodeExecutor Resolve(string nodeType) => this;

        public bool CanHandle(string nodeType) => true;

        public Task<NodeResult> ExecuteAsync(NodeContext context, CancellationToken cancellationToken) =>
            _throw ? throw new InvalidOperationException("the node failed") : Task.FromResult(new NodeResult(context.NodeId, NodeExecutionStatus.Succeeded, "{}", null, null, null, null));
    }

    private sealed class NoopRecorder : IRunStatusRecorder
    {
        public Task<bool> RecordAsync(string orchestrationInstanceId, RecordedRunStatus status, string? outputPayloadJson, CancellationToken cancellationToken, bool yieldToPaused = false) => Task.FromResult(true);
    }

    private static async Task RunNodeAsync(RuntimeHarness harness, Guid run, string nodeId, bool shouldThrow)
    {
        var executor = new OneExecutor(shouldThrow);
        var activity = new NodeExecutionActivity(executor, new NoopRecorder(), NullLogger<NodeExecutionActivity>.Instance, null, harness.Sessions);
        var context = new NodeContext(run, harness.Catalog.TenantId, nodeId, "tool.run", new Dictionary<string, string>(), 1, null, null);
        var input = Newtonsoft.Json.JsonConvert.SerializeObject(new object[] { context });
        try
        {
            await activity.RunAsync(new TaskContext(new OrchestrationInstance { InstanceId = run.ToString("D") }), input);
        }
        catch (Exception) when (shouldThrow)
        {
            // the node failed; the activity must still have closed its sessions
        }
    }

    /// <summary>closeOnFinish makes the session per-node: it is closed when its node's activity ends, after a success and after a failure; other sessions stay.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CloseOnFinishSessionClosesAtNodeEnd(bool nodeFails)
    {
        var h = new RuntimeHarness();
        var run = h.DefaultRun;
        var open = await h.Runtime.RunAsync(h.Call("open_browser", "{\"url\":\"http://allowed.test:7801/\",\"closeOnFinish\":true}", run), CancellationToken.None);
        var handle = JsonNode.Parse(open.ResultJson!)!["sessionId"]!.GetValue<string>();
        Assert.Equal(BrowserSessionMode.PerNode, h.Registry.All().Single().Mode);
        var perRun = await h.Runtime.RunAsync(h.Call("open_browser", "{\"url\":\"http://allowed.test:7801/\"}", run), CancellationToken.None);
        Assert.True(perRun.IsOk);

        await RunNodeAsync(h, run, "other-node", nodeFails);
        Assert.Equal(2, h.Registry.Count);

        await RunNodeAsync(h, run, "node-1", nodeFails);
        Assert.Equal(1, h.Registry.Count);
        Assert.DoesNotContain(h.Registry.All(), e => e.Handle == handle);
        Assert.True(h.Fake.Sessions[0].Closed);
        Assert.False(h.Fake.Sessions[1].Closed);
    }
}
