// File: the harness's own tunables, bound via Microsoft.Extensions.Options so a host's
// appsettings can override defaults without touching AgentHarnessService's code - notably
// MaxToolCallIterations, the hard ceiling component-technical-specification.md §8 requires
// "independent of any model-side stopping behavior."

namespace AgentPlatform.AgentHarness.Application.Options;

/// <summary>Configuration for <see cref="Services.AgentHarnessService"/> and its collaborators.</summary>
public sealed class AgentHarnessOptions
{
    /// <summary>
    /// The hard ceiling on tool-call iterations within a single <c>RunTurnAsync</c> call,
    /// enforced regardless of what the model itself does — the cost and runaway-loop guard §8
    /// requires. Deliberately has no relationship to, and is reset fresh on, every call; it
    /// never accumulates across the workflow graph's own separate loop-back mechanism.
    /// </summary>
    public int MaxToolCallIterations { get; set; } = 10;

    /// <summary>
    /// How many of the most recent turns <see cref="Interfaces.IContextCompactor"/> keeps
    /// verbatim before summarizing anything older.
    /// </summary>
    public int RecentTurnsToKeepVerbatim { get; set; } = 4;

    /// <summary>
    /// The routing-policy complexity hint (<c>LlmRequest.Metadata["complexity"]</c>) used for the
    /// compactor's own cheap/fast summarization call, per §8's IContextCompactor Steps.
    /// </summary>
    public string CompactionComplexityHint { get; set; } = "classification";
}
