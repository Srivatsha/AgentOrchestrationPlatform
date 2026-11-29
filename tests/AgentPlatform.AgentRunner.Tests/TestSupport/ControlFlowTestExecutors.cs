// File: ControlFlowTestExecutors.cs
// Leaf INodeExecutors used only by the control-flow DTF tests, plus the seeding helper that writes
// graphs into the real registry tables. Each executor logs every invocation to a shared
// ExecutionLog so a test can assert exactly what ran, how many times, and with what input - the
// orchestrator under test decides all of that, so observing it from the outside is the proof.

namespace AgentPlatform.AgentRunner.Tests.TestSupport;

using System.Collections.Concurrent;
using System.Text.Json;

using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentRunner.Application.Models;
using AgentPlatform.AgentRunner.Domain.Enums;

using Microsoft.Data.SqlClient;

/// <summary>One recorded executor invocation.</summary>
public sealed record ExecutionRecord(Guid RunId, string NodeId, string NodeType, int VisitCount, string? PreviousOutput, DateTime AtUtc);

/// <summary>Thread-safe record of every leaf-executor invocation in one test.</summary>
public sealed class ExecutionLog
{
    private readonly ConcurrentQueue<ExecutionRecord> _records = new();
    private readonly ConcurrentDictionary<(Guid, string), int> _attempts = new();
    private readonly ConcurrentDictionary<(Guid, string), TaskCompletionSource> _barriers = new();
    private readonly ConcurrentDictionary<(Guid, string), int> _barrierArrivals = new();

    /// <summary>All invocations in arrival order.</summary>
    public IReadOnlyList<ExecutionRecord> Records => _records.ToArray();

    /// <summary>Invocations of one node.</summary>
    public IReadOnlyList<ExecutionRecord> For(string nodeId) => _records.Where(r => r.NodeId == nodeId).ToList();

    /// <summary>Records one invocation.</summary>
    internal void Add(NodeContext ctx) =>
        _records.Enqueue(new ExecutionRecord(ctx.RunId, ctx.NodeId, ctx.NodeType, ctx.NodeVisitCount, ctx.PreviousOutputPayloadJson, DateTime.UtcNow));

    /// <summary>Counts attempts per run and node, so a flaky executor can fail a set number of times.</summary>
    internal int NextAttempt(NodeContext ctx) => _attempts.AddOrUpdate((ctx.RunId, ctx.NodeId), 1, (_, n) => n + 1);

    /// <summary>
    /// A rendezvous: every caller blocks until <paramref name="expected"/> callers (for the same
    /// run + barrier name) have arrived, or the timeout elapses. A SEQUENTIAL orchestrator would
    /// deadlock here, so passing proves the branches really ran at the same time.
    /// </summary>
    internal async Task<bool> ArriveAtBarrierAsync(Guid runId, string barrierName, int expected, TimeSpan timeout)
    {
        var key = (runId, barrierName);
        var tcs = _barriers.GetOrAdd(key, _ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        if (_barrierArrivals.AddOrUpdate(key, 1, (_, n) => n + 1) >= expected)
        {
            tcs.TrySetResult();
        }

        return await Task.WhenAny(tcs.Task, Task.Delay(timeout)).ConfigureAwait(false) == tcs.Task;
    }
}

/// <summary>Base for the test executors: logs the call, then delegates to <see cref="RunAsync"/>.</summary>
public abstract class LoggingExecutor : INodeExecutor
{
    /// <summary>The shared invocation log.</summary>
    protected ExecutionLog Log { get; }

    private readonly string _nodeType;

    /// <summary>Creates the executor for one node type.</summary>
    protected LoggingExecutor(string nodeType, ExecutionLog log)
    {
        _nodeType = nodeType;
        Log = log;
    }

    /// <inheritdoc />
    public bool CanHandle(string nodeType) => nodeType == _nodeType;

    /// <inheritdoc />
    public async Task<NodeResult> ExecuteAsync(NodeContext context, CancellationToken cancellationToken)
    {
        Log.Add(context);
        return await RunAsync(context).ConfigureAwait(false);
    }

    /// <summary>The executor's behaviour.</summary>
    protected abstract Task<NodeResult> RunAsync(NodeContext context);

    /// <summary>Reads an int property.</summary>
    protected static int Int(NodeContext c, string key, int fallback) =>
        c.Properties.TryGetValue(key, out var v) && int.TryParse(v, out var n) ? n : fallback;
}

/// <summary>"test.echo": succeeds, emitting {"node":"&lt;id&gt;"}.</summary>
public sealed class EchoExecutor : LoggingExecutor
{
    /// <summary>Creates the executor over the test's shared log.</summary>
    public EchoExecutor(ExecutionLog log) : base("test.echo", log) { }

    /// <inheritdoc />
    protected override Task<NodeResult> RunAsync(NodeContext c) =>
        Task.FromResult(NodeResult.Succeeded(c.NodeId, JsonSerializer.Serialize(new { node = c.NodeId }), $"echo {c.NodeId}"));
}

/// <summary>"test.emit": succeeds, emitting the JSON in its "Json" property verbatim (a stand-in for a node that produced a collection).</summary>
public sealed class EmitExecutor : LoggingExecutor
{
    /// <summary>Creates the executor over the test's shared log.</summary>
    public EmitExecutor(ExecutionLog log) : base("test.emit", log) { }

    /// <inheritdoc />
    protected override Task<NodeResult> RunAsync(NodeContext c) =>
        Task.FromResult(NodeResult.Succeeded(c.NodeId, c.Properties["Json"], "emit"));
}

/// <summary>"test.fail": always fails with a ToolFailure, after sleeping SleepSeconds first when that property is set (default none).</summary>
public sealed class FailExecutor : LoggingExecutor
{
    /// <summary>Creates the executor over the test's shared log.</summary>
    public FailExecutor(ExecutionLog log) : base("test.fail", log) { }

    /// <inheritdoc />
    protected override async Task<NodeResult> RunAsync(NodeContext c)
    {
        var sleep = Int(c, "SleepSeconds", 0);
        if (sleep > 0)
        {
            await Task.Delay(TimeSpan.FromSeconds(sleep)).ConfigureAwait(false);
        }

        return NodeResult.Failed(c.NodeId, NodeErrorCategory.ToolFailure, $"{c.NodeId} failed on purpose");
    }
}

/// <summary>"test.throw": throws, as an executor with an unhandled fault would (the activity then fails and so does the run).</summary>
public sealed class ThrowExecutor : LoggingExecutor
{
    /// <summary>Creates the executor over the test's shared log.</summary>
    public ThrowExecutor(ExecutionLog log) : base("test.throw", log) { }

    /// <inheritdoc />
    protected override Task<NodeResult> RunAsync(NodeContext c) =>
        throw new InvalidOperationException($"{c.NodeId} threw on purpose");
}

/// <summary>"test.invalid": always fails with a Validation error (never retryable).</summary>
public sealed class InvalidExecutor : LoggingExecutor
{
    /// <summary>Creates the executor over the test's shared log.</summary>
    public InvalidExecutor(ExecutionLog log) : base("test.invalid", log) { }

    /// <inheritdoc />
    protected override Task<NodeResult> RunAsync(NodeContext c) =>
        Task.FromResult(NodeResult.Failed(c.NodeId, NodeErrorCategory.Validation, "bad configuration"));
}

/// <summary>"test.flaky": fails with a Transient error for its first FailTimes attempts, then succeeds.</summary>
public sealed class FlakyExecutor : LoggingExecutor
{
    /// <summary>Creates the executor over the test's shared log.</summary>
    public FlakyExecutor(ExecutionLog log) : base("test.flaky", log) { }

    /// <inheritdoc />
    protected override Task<NodeResult> RunAsync(NodeContext c)
    {
        var attempt = Log.NextAttempt(c);
        return Task.FromResult(attempt <= Int(c, "FailTimes", 1)
            ? NodeResult.Failed(c.NodeId, NodeErrorCategory.Transient, $"{c.NodeId} transient failure on attempt {attempt}")
            : NodeResult.Succeeded(c.NodeId, JsonSerializer.Serialize(new { attempt }), $"succeeded on attempt {attempt}"));
    }
}

/// <summary>"test.slow": sleeps SleepSeconds then succeeds.</summary>
public sealed class SlowExecutor : LoggingExecutor
{
    /// <summary>Creates the executor over the test's shared log.</summary>
    public SlowExecutor(ExecutionLog log) : base("test.slow", log) { }

    /// <inheritdoc />
    protected override async Task<NodeResult> RunAsync(NodeContext c)
    {
        await Task.Delay(TimeSpan.FromSeconds(Int(c, "SleepSeconds", 5))).ConfigureAwait(false);
        return NodeResult.Succeeded(c.NodeId, JsonSerializer.Serialize(new { node = c.NodeId }), "slow done");
    }
}

/// <summary>"test.gate": blocks until Parties executions (same run, same Barrier) are in flight at once; fails if they never are.</summary>
public sealed class GateExecutor : LoggingExecutor
{
    /// <summary>Creates the executor over the test's shared log.</summary>
    public GateExecutor(ExecutionLog log) : base("test.gate", log) { }

    /// <inheritdoc />
    protected override async Task<NodeResult> RunAsync(NodeContext c)
    {
        var met = await Log.ArriveAtBarrierAsync(c.RunId, c.Properties.GetValueOrDefault("Barrier", "b"), Int(c, "Parties", 2), TimeSpan.FromSeconds(20)).ConfigureAwait(false);
        return met
            ? NodeResult.Succeeded(c.NodeId, JsonSerializer.Serialize(new { node = c.NodeId, concurrent = true }), "gate passed")
            : NodeResult.Failed(c.NodeId, NodeErrorCategory.ToolFailure, "the other parallel branch never ran at the same time");
    }
}

/// <summary>Seeds real registry rows (definition, version, promotion) for the control-flow tests.</summary>
public static class ControlFlowSeeding
{
    /// <summary>All test executors sharing one log.</summary>
    public static INodeExecutor[] AllExecutors(ExecutionLog log) => new INodeExecutor[]
    {
        new EchoExecutor(log), new EmitExecutor(log), new FailExecutor(log), new InvalidExecutor(log),
        new FlakyExecutor(log), new SlowExecutor(log), new GateExecutor(log), new ThrowExecutor(log)
    };

    /// <summary>A node for <see cref="SqlTestSupport.BuildGraphDocumentJson"/>.</summary>
    public static SqlTestSupport.GraphNodeSeed N(string id, string type, params (string Key, string Value)[] props) =>
        new(id, type, props.ToDictionary(p => p.Key, p => p.Value));

    /// <summary>An edge for <see cref="SqlTestSupport.BuildGraphDocumentJson"/>.</summary>
    public static SqlTestSupport.GraphEdgeSeed E(string from, string to, string condition = "Always") =>
        new($"{from}->{to}:{condition}", from, to, condition);

    /// <summary>
    /// Seeds one workflow definition + one version + (optionally) a Dev promotion, with an id the
    /// caller picks up front - needed so two workflows can reference each other's ids. The workflow is remembered in <paramref name="rows"/> (or the process-wide
    /// ambient set) so it is removed again (queue step 16: the tenant is a shared fixed one).
    /// </summary>
    public static async Task<(Guid WorkflowId, Guid VersionId)> SeedWorkflowAsync(
        SqlConnection connection, Guid tenantId, Guid workflowId, string startNodeId,
        IReadOnlyList<SqlTestSupport.GraphNodeSeed> nodes, IReadOnlyList<SqlTestSupport.GraphEdgeSeed> edges, bool promote = true,
        SqlTestSupport.RowSet? rows = null)
    {
        (rows ?? SqlTestSupport.RowSet.Ambient).AddWorkflow(workflowId);
        var graphJson = SqlTestSupport.BuildGraphDocumentJson(startNodeId, nodes, edges);
        var versionId = Guid.NewGuid();
        var hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(graphJson));

        await using var command = connection.CreateCommand();
        command.CommandText = @"
            INSERT INTO registry.WorkflowDefinitions (WorkflowId, TenantId, Name, Description, CreatedBy, CreatedAt)
            VALUES (@WorkflowId, @TenantId, @Name, 'Seeded by control-flow tests', @DevUserId, SYSUTCDATETIME());
            INSERT INTO registry.WorkflowVersions (WorkflowVersionId, WorkflowId, VersionNumber, GraphDocument, ContentHash, Status, AuthorId, CreatedAt)
            VALUES (@VersionId, @WorkflowId, 1, @Graph, @Hash, 'Draft', @DevUserId, SYSUTCDATETIME());"
            + (promote ? @"
            INSERT INTO registry.WorkflowPromotions (WorkflowId, Environment, PromotedVersionId, PromotedAt)
            VALUES (@WorkflowId, 'Dev', @VersionId, SYSUTCDATETIME());" : string.Empty);
        command.Parameters.AddWithValue("@WorkflowId", workflowId);
        command.Parameters.AddWithValue("@TenantId", tenantId);
        command.Parameters.AddWithValue("@Name", $"cf-{workflowId:N}");
        command.Parameters.AddWithValue("@DevUserId", SqlTestSupport.DevUserId);
        command.Parameters.AddWithValue("@VersionId", versionId);
        command.Parameters.AddWithValue("@Graph", graphJson);
        command.Parameters.AddWithValue("@Hash", hash);
        await command.ExecuteNonQueryAsync().ConfigureAwait(false);

        return (workflowId, versionId);
    }
}
