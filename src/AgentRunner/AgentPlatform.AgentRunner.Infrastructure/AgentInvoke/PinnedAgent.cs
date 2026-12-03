// File: PinnedAgent.cs
// The in-memory form of one pinned agent version, as loaded for a single agent.invoke execution:
// the instructions, model alias and limits of the exact version the node pins, plus the exact tool
// versions it pins. Nothing here is resolved from "latest"; nothing in it is a credential value.
// build-agents-as-tools: it also carries the Agent Cards of the delegate agents the version pins (the callable agents, each offered to the model as one tool) and the tenant's delegation depth setting.

using AgentPlatform.AgentCatalog.Application.Models;

namespace AgentPlatform.AgentRunner.Infrastructure.AgentInvoke;

/// <summary>One pinned tool version a run may call.</summary>
/// <param name="Definition">The Published tool version, exactly as the catalog holds it (name, connector type, operation config, schema, credential pointer).</param>
public sealed record PinnedTool(ToolVersionDefinition Definition)
{
    /// <summary>The name the model sees and may call.</summary>
    public string Name => Definition.ToolName;
}

/// <summary>A pinned, validated agent version ready to run.</summary>
/// <param name="Version">The Published agent version.</param>
/// <param name="Tools">The tool versions it pins, all Published, not archived, uniquely named and with provider-safe names.</param>
/// <param name="TenantMaximum">The tenant's tool-call maximum as read when the pin was loaded; the run is held to the lower of this and the version's own caps.</param>
/// <param name="TenantToolResultWindow">The tenant default tool-result window as read when the pin was loaded, or null for the platform default.</param>
/// <param name="DelegateCards">The Agent Cards of the delegate agent versions this version pins (empty for a version with no delegates). Built from the exact published versions; never from "latest".</param>
/// <param name="TenantMaxDelegationDepth">The tenant's delegation depth setting as read when the pin was loaded (1 to 3; 3 when never set); the run is held to the lower of this and the hard maximum 3.</param>
public sealed record PinnedAgent(AgentVersionDefinition Version, IReadOnlyList<PinnedTool> Tools, AgentToolCallLimits TenantMaximum, int? TenantToolResultWindow = null, IReadOnlyList<AgentPlatform.AgentCatalog.Application.Delegation.AgentCard>? DelegateCards = null, int TenantMaxDelegationDepth = AgentPlatform.AgentCatalog.Domain.Rules.DelegationLimits.DefaultMaxDepth)
{
    /// <summary>The delegate agents this version may call (never null).</summary>
    public IReadOnlyList<AgentPlatform.AgentCatalog.Application.Delegation.AgentCard> Delegates => DelegateCards ?? Array.Empty<AgentPlatform.AgentCatalog.Application.Delegation.AgentCard>();

    /// <summary>The deepest level a call may reach in this step: the tenant setting, never above the hard maximum.</summary>
    public int EffectiveMaxDelegationDepth => Math.Clamp(TenantMaxDelegationDepth, 0, AgentPlatform.AgentCatalog.Domain.Rules.DelegationLimits.HardMaxDepth);

    /// <summary>How many of the newest tool results the run keeps in full: the version's own value, else the tenant default, else the platform default of 3 (0 keeps all).</summary>
    public int EffectiveToolResultWindow => Version.ToolResultWindow ?? TenantToolResultWindow ?? AgentToolCallLimits.DefaultToolResultWindow;

    /// <summary>The pinned version's input JSON Schema (opaque JSON text), or null for a schema-less agent that takes { text } (ADR 0002). Frozen at publish.</summary>
    public string? InputSchemaJson => Version.InputSchemaJson;

    /// <summary>The pinned version's output JSON Schema for the envelope's result (opaque JSON text), or null for a schema-less agent (ADR 0002). Frozen at publish.</summary>
    public string? OutputSchemaJson => Version.OutputSchemaJson;

    /// <summary>The caps this run is held to: the pinned version's own caps, lowered to the tenant maximum when that is lower.</summary>
    public AgentToolCallLimits EffectiveToolCallLimits =>
        new AgentToolCallLimits(Version.MaxToolCallsPerResponse, Version.MaxToolCallsPerNode).MinWith(TenantMaximum);
}

/// <summary>The outcome of loading a pin: the agent, or a clear reason it cannot run.</summary>
/// <param name="Agent">The loaded agent, or null on failure.</param>
/// <param name="FailureMessage">Why loading failed, safe to show to the operator; null on success.</param>
public sealed record PinnedAgentLoadResult(PinnedAgent? Agent, string? FailureMessage)
{
    /// <summary>Builds a success result.</summary>
    /// <param name="agent">The loaded agent.</param>
    /// <returns>A successful result.</returns>
    public static PinnedAgentLoadResult Ok(PinnedAgent agent) => new(agent, null);

    /// <summary>Builds a failure result.</summary>
    /// <param name="message">The reason.</param>
    /// <returns>A failed result.</returns>
    public static PinnedAgentLoadResult Fail(string message) => new(null, message);
}
