// File: the aggregate root for one node's agent reasoning transcript - everything IContextStore
// persists, IContextCompactor reduces, and IPromptAssembler renders into a prompt. Immutable by
// design (every mutator returns a new instance) so a compaction pass or an appended turn can
// never be mistaken for an in-place edit of history a caller might still be holding a reference to.

namespace AgentPlatform.AgentHarness.Domain.Entities;

/// <summary>
/// The full reasoning transcript for one agent turn sequence within a single workflow run's
/// single graph node.
/// </summary>
public sealed class AgentContext
{
    /// <summary>The orchestration run this context belongs to.</summary>
    public Guid RunId { get; }

    /// <summary>The workflow graph node this context belongs to — one <see cref="AgentContext"/> never spans two nodes.</summary>
    public string NodeId { get; }

    /// <summary>The owning tenant, carried for redaction/telemetry tagging further down the call chain.</summary>
    public Guid TenantId { get; }

    /// <summary>The backing store for <see cref="Turns"/> — never exposed directly, only through the read-only view.</summary>
    private readonly List<AgentTurn> _turns;

    /// <summary>The transcript, oldest turn first.</summary>
    public IReadOnlyList<AgentTurn> Turns => _turns;

    /// <summary>
    /// Creates a context, optionally seeded with existing turns (used when <c>IContextStore</c>
    /// rehydrates a context that already has history).
    /// </summary>
    /// <param name="runId">The orchestration run this context belongs to.</param>
    /// <param name="nodeId">The graph node this context belongs to.</param>
    /// <param name="tenantId">The owning tenant.</param>
    /// <param name="turns">Existing turns to seed the transcript with, oldest first.</param>
    public AgentContext(Guid runId, string nodeId, Guid tenantId, IEnumerable<AgentTurn>? turns = null)
    {
        RunId = runId;
        NodeId = nodeId;
        TenantId = tenantId;
        _turns = turns?.ToList() ?? new List<AgentTurn>();
    }

    /// <summary>The sum of every turn's estimated token footprint.</summary>
    public int EstimatedTokenCount => _turns.Sum(t => t.EstimatedTokens);

    /// <summary>
    /// Returns a new <see cref="AgentContext"/> with the given turn appended to the end of the
    /// transcript. The receiver is left unmodified.
    /// </summary>
    /// <param name="turn">The turn to append.</param>
    /// <returns>A new context whose transcript is this one's turns plus <paramref name="turn"/>.</returns>
    public AgentContext WithAppendedTurn(AgentTurn turn)
    {
        var next = new List<AgentTurn>(_turns) { turn };
        return new AgentContext(RunId, NodeId, TenantId, next);
    }

    /// <summary>
    /// Returns a new <see cref="AgentContext"/> whose transcript is entirely replaced by the
    /// given turns — the shape every <c>IContextCompactor</c> implementation returns.
    /// </summary>
    /// <param name="turns">The full replacement transcript, oldest first.</param>
    /// <returns>A new context with exactly the given turns.</returns>
    public AgentContext WithReplacedTurns(IEnumerable<AgentTurn> turns) => new(RunId, NodeId, TenantId, turns);

    /// <summary>Every turn flagged <see cref="AgentTurn.IsPinned"/>, in original order.</summary>
    public IReadOnlyList<AgentTurn> GetPinnedTurns() => _turns.Where(t => t.IsPinned).ToList();

    /// <summary>Every turn not flagged <see cref="AgentTurn.IsPinned"/>, in original order.</summary>
    public IReadOnlyList<AgentTurn> GetUnpinnedTurns() => _turns.Where(t => !t.IsPinned).ToList();
}
