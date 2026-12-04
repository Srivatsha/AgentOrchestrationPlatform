// File: AgentCallContracts.cs
// build-agents-as-tools (queue step 17.1b-1; ADR 0007 section 5, amendment A2 option A). The Runner's side of the ONE agent-call contract:
//   * IAgentCallTransport: an adapter that carries one agent call to the callee and returns an AgentCallResult (the contract types AgentCard and AgentCallResult are owned by the Agent Catalog
//     Application layer). Local (in-process) is the only adapter built now; A2A (HTTP, step 17.2) would be a second one. The contract names no HTTP type and no A2A or MCP library.
//   * AgentCallTransportRegistry: picks the adapter by the callee's Kind and answers "which available Kind rows have no adapter" (the HasRuntime pattern; checked at start-up and in a test).
//   * DelegationPosition and DelegationStepScope: where in the tree a call is (the chain of (agent, version), the depth, the caller's call id) and what the whole tree of one step shares (the limits,
//     the ONE allowance counter, the recorder, the audit port and the capped tree summary).
//   * IRunAgentCallRecorder and IAgentDelegationAudit: the ports for the execution.RunAgentCalls rows and the agent.delegated audit event (Infrastructure implements them).
// Lives in the Runner's Infrastructure project (not Application) because it names Agent Catalog and Harness Application types, and Runner Application references Domain only.
// Nothing here holds a prompt, an input, an output, a credential or a secret: only ids, names, codes, counts and times.

using System.Text.Json.Nodes;
using AgentPlatform.AgentCatalog.Application.Delegation;
using AgentPlatform.AgentHarness.Application.Models;

namespace AgentPlatform.AgentRunner.Infrastructure.AgentCalls;

/// <summary>One entry of the delegation chain: an agent and the exact version that is running.</summary>
/// <param name="AgentId">The agent.</param>
/// <param name="AgentVersionId">The pinned version.</param>
public sealed record DelegationLink(Guid AgentId, Guid AgentVersionId);

/// <summary>Where an agent sits in the tree of one step: the agent whose model is asking to call another.</summary>
/// <param name="Chain">The chain of (agent, version) from the step's top agent down to AND INCLUDING this agent. A call whose callee is already in the chain is a cycle.</param>
/// <param name="Depth">This agent's depth: 0 for the step's own agent, 1 for an agent it called, and so on.</param>
/// <param name="CallId">This agent's call id: the parent of any call it makes.</param>
/// <param name="AgentName">This agent's name (for the audit event and the tree summary; never a prompt).</param>
/// <param name="VersionNumber">This agent's version number.</param>
public sealed record DelegationPosition(IReadOnlyList<DelegationLink> Chain, int Depth, Guid CallId, string AgentName, int VersionNumber)
{
    /// <summary>The agent at this position.</summary>
    public DelegationLink Self => Chain[^1];

    /// <summary>The position of a callee one level below this one.</summary>
    /// <param name="card">The callee's card.</param>
    /// <param name="calleeCallId">The callee's call id.</param>
    /// <returns>The callee's position: the chain extended by the callee, depth plus one.</returns>
    public DelegationPosition Below(AgentCard card, Guid calleeCallId) =>
        new(Chain.Append(new DelegationLink(card.AgentId, card.AgentVersionId)).ToArray(), Depth + 1, calleeCallId, card.Name, card.Version);
}

/// <summary>What every agent of one step's tree shares.</summary>
public sealed class DelegationStepScope
{
    /// <summary>Creates the scope.</summary>
    /// <param name="tenantId">The run's tenant (never from a request).</param>
    /// <param name="projectId">The run's project, or null when the run has none.</param>
    /// <param name="runId">The run.</param>
    /// <param name="nodeId">The workflow node (the step).</param>
    /// <param name="maxDepth">The deepest level a call may reach: the tenant setting, never above the hard maximum 3.</param>
    /// <param name="allowance">The ONE counter of model turns and tool calls the whole tree spends from.</param>
    /// <param name="recorder">The execution.RunAgentCalls writer.</param>
    /// <param name="audit">The agent.delegated audit writer.</param>
    public DelegationStepScope(Guid tenantId, Guid? projectId, Guid runId, string nodeId, int maxDepth, StepAllowance allowance, IRunAgentCallRecorder recorder, IAgentDelegationAudit audit)
    {
        TenantId = tenantId;
        ProjectId = projectId;
        RunId = runId;
        NodeId = nodeId;
        MaxDepth = maxDepth;
        Allowance = allowance;
        Recorder = recorder;
        Audit = audit;
    }

    /// <summary>The run's tenant.</summary>
    public Guid TenantId { get; }

    /// <summary>The run's project, or null.</summary>
    public Guid? ProjectId { get; }

    /// <summary>The run.</summary>
    public Guid RunId { get; }

    /// <summary>The step's node id.</summary>
    public string NodeId { get; }

    /// <summary>The deepest level a call may reach.</summary>
    public int MaxDepth { get; }

    /// <summary>The shared allowance of the whole tree.</summary>
    public StepAllowance Allowance { get; }

    /// <summary>The call-row writer.</summary>
    public IRunAgentCallRecorder Recorder { get; }

    /// <summary>The audit writer for delegated calls.</summary>
    public IAgentDelegationAudit Audit { get; }

    /// <summary>The capped summary of the calls made in this step.</summary>
    public DelegationTree Tree { get; } = new();

    /// <summary>Callee versions already loaded in this step (the tree reuses one load per version).</summary>
    public System.Collections.Concurrent.ConcurrentDictionary<Guid, object> LoadedAgents { get; } = new();
}

/// <summary>One delegated call as the Runner hands it to a transport adapter.</summary>
/// <param name="Scope">What the step's tree shares (tenant, project, run, node, allowance and the rest come from here, never from the model).</param>
/// <param name="Caller">The calling agent's position.</param>
/// <param name="CallId">This call's id (the callee's row id).</param>
/// <param name="ToolCallId">The id of the tool call in the caller's transcript.</param>
/// <param name="Card">The callee's Agent Card.</param>
/// <param name="InputJson">The input, already validated against the card's input schema.</param>
/// <param name="Usage">The tally the adapter adds the callee's own model usage to (the Runner reads it to finish the call's row).</param>
public sealed record AgentCallRequest(
    DelegationStepScope Scope,
    DelegationPosition Caller,
    Guid CallId,
    string ToolCallId,
    AgentCard Card,
    string InputJson,
    HarnessUsageTally Usage);

/// <summary>A transport adapter: carries one agent call to the callee of one Kind.</summary>
public interface IAgentCallTransport
{
    /// <summary>The kind of agent this adapter runs (a code of ref.AgentKinds).</summary>
    string Kind { get; }

    /// <summary>Runs one call and returns the contract's result.</summary>
    /// <param name="request">The call.</param>
    /// <param name="cancellationToken">The step's cancellation: the step timeout covers the whole tree, so a cancel here is NOT turned into a result.</param>
    /// <returns>A completed result (data and optional text), or a failed one with a stable code. A refusal is decided before an adapter is reached.</returns>
    Task<AgentCallResult> CallAsync(AgentCallRequest request, CancellationToken cancellationToken);
}

/// <summary>Finds the adapter for a Kind and checks that every available Kind has one.</summary>
public sealed class AgentCallTransportRegistry
{
    private readonly IReadOnlyDictionary<string, IAgentCallTransport> _byKind;

    /// <summary>Creates the registry.</summary>
    /// <param name="transports">The adapters; one per Kind (a second one for a Kind is a configuration error).</param>
    /// <exception cref="InvalidOperationException">Two adapters claim the same Kind.</exception>
    public AgentCallTransportRegistry(IEnumerable<IAgentCallTransport> transports)
    {
        var map = new Dictionary<string, IAgentCallTransport>(StringComparer.Ordinal);
        foreach (var transport in transports)
        {
            if (!map.TryAdd(transport.Kind, transport))
            {
                throw new InvalidOperationException("Two agent-call adapters were registered for the same kind.");
            }
        }

        _byKind = map;
    }

    /// <summary>The kinds that have an adapter.</summary>
    public IReadOnlyCollection<string> Kinds => _byKind.Keys.ToArray();

    /// <summary>Finds the adapter for a kind.</summary>
    /// <param name="kind">The kind code (ordinal).</param>
    /// <returns>The adapter, or null when none exists.</returns>
    public IAgentCallTransport? Find(string kind) => _byKind.TryGetValue(kind, out var transport) ? transport : null;

    /// <summary>Lists the available kinds that have no adapter: the start-up and test check (must be empty).</summary>
    /// <param name="kinds">The rows of ref.AgentKinds.</param>
    /// <returns>The codes of available rows without an adapter.</returns>
    public IReadOnlyList<string> AvailableWithoutAdapter(IEnumerable<AgentKindInfo> kinds) =>
        kinds.Where(k => k.IsAvailable && !_byKind.ContainsKey(k.KindCode)).Select(k => k.KindCode).ToArray();
}

/// <summary>The identity of a call row as it is first written.</summary>
/// <param name="RunId">The run.</param>
/// <param name="NodeId">The step's node id.</param>
/// <param name="CallId">The call.</param>
/// <param name="ParentCallId">The parent call, or null for the root.</param>
/// <param name="TenantId">The run's tenant.</param>
/// <param name="ProjectId">The run's project, or null.</param>
/// <param name="AgentId">The agent called.</param>
/// <param name="AgentVersionId">The version called.</param>
/// <param name="Kind">The kind.</param>
/// <param name="Depth">0 for the root, else the level below the step's agent.</param>
/// <param name="StartedAt">When the call started (UTC).</param>
public sealed record AgentCallStart(
    Guid RunId, string NodeId, Guid CallId, Guid? ParentCallId, Guid TenantId, Guid? ProjectId, Guid AgentId, Guid AgentVersionId, string Kind, int Depth, DateTime StartedAt);

/// <summary>The terminal state of a call row.</summary>
/// <param name="RunId">The run.</param>
/// <param name="NodeId">The step's node id.</param>
/// <param name="CallId">The call.</param>
/// <param name="State">completed, failed or refused (see AgentCallStates).</param>
/// <param name="RefusalCode">The upper-case code of a refusal or failure, or null.</param>
/// <param name="InputTokens">Prompt tokens this call's own model calls used.</param>
/// <param name="OutputTokens">Completion tokens this call's own model calls used.</param>
/// <param name="CostUsd">Cost of this call's own model calls in US dollars.</param>
/// <param name="EndedAt">When the call ended (UTC).</param>
public sealed record AgentCallFinish(
    Guid RunId, string NodeId, Guid CallId, string State, string? RefusalCode, long InputTokens, long OutputTokens, decimal CostUsd, DateTime EndedAt);

/// <summary>Writes execution.RunAgentCalls. Best effort by contract: an implementation logs a failed write (no secrets) and never throws, because the step's work is not the record's.</summary>
public interface IRunAgentCallRecorder
{
    /// <summary>Removes the rows of one step visit before an attempt writes its own (a retried activity must not duplicate or conflict with an earlier attempt's rows).</summary>
    /// <param name="runId">The run.</param>
    /// <param name="nodeId">The step's node id.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>A task that completes when the rows are gone (or the failure was logged).</returns>
    Task ClearAsync(Guid runId, string nodeId, CancellationToken cancellationToken);

    /// <summary>Inserts a row in state working.</summary>
    /// <param name="start">The row's identity.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>A task that completes when written (or the failure was logged).</returns>
    Task StartAsync(AgentCallStart start, CancellationToken cancellationToken);

    /// <summary>Moves a working row to its one terminal state.</summary>
    /// <param name="finish">The terminal facts.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>A task that completes when written (or the failure was logged).</returns>
    Task FinishAsync(AgentCallFinish finish, CancellationToken cancellationToken);

    /// <summary>Inserts a row directly in state refused (a gate said no before the callee ran).</summary>
    /// <param name="start">The row's identity.</param>
    /// <param name="refusalCode">The upper-case refusal code.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>A task that completes when written (or the failure was logged).</returns>
    Task RecordRefusedAsync(AgentCallStart start, string refusalCode, CancellationToken cancellationToken);
}

/// <summary>One agent.delegated audit record.</summary>
/// <param name="TenantId">The run's tenant.</param>
/// <param name="ProjectId">The run's project, or null.</param>
/// <param name="RunId">The run.</param>
/// <param name="NodeId">The step's node id.</param>
/// <param name="CallerAgentId">The calling agent.</param>
/// <param name="CallerAgentVersionId">The calling version.</param>
/// <param name="CalleeAgentId">The called agent.</param>
/// <param name="CalleeAgentVersionId">The called version.</param>
/// <param name="Kind">The callee's kind.</param>
/// <param name="Depth">The callee's depth.</param>
/// <param name="RefusalCode">The refusal or failure code, or null when the call was allowed.</param>
/// <param name="Failed">True for the closing record of a call that was admitted and then failed (the code is the real cause, for example CALLEE_LOGIN_REFUSED); audited with outcome Error, not Denied.</param>
public sealed record AgentDelegationAuditRecord(
    Guid TenantId, Guid? ProjectId, Guid RunId, string NodeId, Guid CallerAgentId, Guid CallerAgentVersionId, Guid CalleeAgentId, Guid CalleeAgentVersionId, string Kind, int Depth, string? RefusalCode, bool Failed = false);

/// <summary>Writes the agent.delegated audit event, granted and refused alike. Best effort: a failed write is logged by type and never fails the step. Never a prompt, input or secret.</summary>
public interface IAgentDelegationAudit
{
    /// <summary>Records one delegated call's decision.</summary>
    /// <param name="record">The record.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>A task that completes when written (or the failure was logged).</returns>
    Task RecordAsync(AgentDelegationAuditRecord record, CancellationToken cancellationToken);
}

/// <summary>The capped summary of a step's delegated calls, for the step's recorded output (the run page reads it). Names, outcomes, codes, counts and times only.</summary>
public sealed class DelegationTree
{
    /// <summary>The most calls the summary lists.</summary>
    public const int MaxNodes = 50;

    /// <summary>The longest agent name kept.</summary>
    public const int MaxNameLength = 100;

    private readonly object _gate = new();
    private readonly List<JsonObject> _nodes = new();
    private bool _truncated;

    /// <summary>Adds one finished call.</summary>
    /// <param name="callId">The call.</param>
    /// <param name="parentCallId">The parent call.</param>
    /// <param name="agentName">The callee's name (cut to the limit).</param>
    /// <param name="versionNumber">The callee's version number.</param>
    /// <param name="kind">The callee's kind.</param>
    /// <param name="depth">The callee's depth.</param>
    /// <param name="state">completed, failed or refused.</param>
    /// <param name="refusalCode">The code, or null.</param>
    /// <param name="inputTokens">Prompt tokens.</param>
    /// <param name="outputTokens">Completion tokens.</param>
    /// <param name="costUsd">Cost in US dollars.</param>
    /// <param name="durationMs">How long the call took.</param>
    /// <remarks>Steps: under a lock, drop the call (and remember the cut) once the list holds the most nodes; otherwise append its fields.</remarks>
    public void Add(Guid callId, Guid parentCallId, string agentName, int versionNumber, string kind, int depth, string state, string? refusalCode, long inputTokens, long outputTokens, decimal costUsd, long durationMs)
    {
        lock (_gate)
        {
            if (_nodes.Count >= MaxNodes)
            {
                _truncated = true;
                return;
            }

            _nodes.Add(new JsonObject
            {
                ["callId"] = callId,
                ["parentCallId"] = parentCallId,
                ["agentName"] = agentName.Length <= MaxNameLength ? agentName : agentName[..MaxNameLength],
                ["versionNumber"] = versionNumber,
                ["kind"] = kind,
                ["depth"] = depth,
                ["state"] = state,
                ["refusalCode"] = refusalCode,
                ["inputTokens"] = inputTokens,
                ["outputTokens"] = outputTokens,
                ["costUsd"] = costUsd,
                ["durationMs"] = durationMs,
            });
        }
    }

    /// <summary>The calls recorded so far.</summary>
    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _nodes.Count;
            }
        }
    }

    /// <summary>Builds the summary node for the step's output.</summary>
    /// <returns>An object with calls (in the order they finished) and truncated.</returns>
    public JsonObject ToJson()
    {
        lock (_gate)
        {
            return new JsonObject
            {
                ["calls"] = new JsonArray(_nodes.Select(n => (JsonNode?)JsonNode.Parse(n.ToJsonString())).ToArray()),
                ["truncated"] = _truncated,
            };
        }
    }
}

/// <summary>Derives the deterministic ids of call rows.</summary>
public static class AgentCallIds
{
    /// <summary>The id of a step's root call row.</summary>
    /// <param name="runId">The run.</param>
    /// <param name="nodeId">The step's node id.</param>
    /// <returns>A stable id for this run and node.</returns>
    public static Guid Root(Guid runId, string nodeId) => Derive($"root|{runId:N}|{nodeId}");

    /// <summary>The id of a delegated call row.</summary>
    /// <param name="runId">The run.</param>
    /// <param name="nodeId">The step's node id.</param>
    /// <param name="parentCallId">The calling agent's call.</param>
    /// <param name="toolCallId">The tool call id in the caller's transcript.</param>
    /// <returns>A stable id: the same call of a re-run attempt gets the same id.</returns>
    public static Guid Child(Guid runId, string nodeId, Guid parentCallId, string toolCallId) => Derive($"call|{runId:N}|{nodeId}|{parentCallId:N}|{toolCallId}");

    /// <summary>Hashes a text to a Guid.</summary>
    /// <param name="text">The text.</param>
    /// <returns>The first 16 bytes of its SHA-256.</returns>
    private static Guid Derive(string text) => new(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)).AsSpan(0, 16));
}
