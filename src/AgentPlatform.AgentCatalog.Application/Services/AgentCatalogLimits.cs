// File: AgentCatalogLimits.cs
// The configurable bounds the catalog enforces (condition C9): the logical model aliases an agent may
// name, and the upper limits on iterations, context tokens, instruction size and tool count. A model
// alias is a LOGICAL name resolved by LLM Gateway routing (spec section 21 Decisions); provider keys
// and real model ids never appear in a definition. The host binds this from the "AgentCatalog"
// configuration section (see AgentCatalogServiceCollectionExtensions); the defaults below are used
// when a value is not configured.

using AgentPlatform.AgentCatalog.Application.Models;

namespace AgentPlatform.AgentCatalog.Application.Services;

/// <summary>Bounds applied when a draft is saved and again when it is published.</summary>
public sealed class AgentCatalogLimits
{
    /// <summary>The configuration section name.</summary>
    public const string SectionName = "AgentCatalog";

    /// <summary>Logical model aliases an agent version may name (null alias = the tenant default route).</summary>
    public string[] ModelAliases { get; set; } = { "standard", "high-accuracy" };

    /// <summary>Largest allowed MaxIterations.</summary>
    public int MaxIterationsLimit { get; set; } = 50;

    /// <summary>Largest allowed MaxContextTokens.</summary>
    public int MaxContextTokensLimit { get; set; } = 200_000;

    /// <summary>Longest allowed SystemInstructions, in characters.</summary>
    public int MaxInstructionsLength { get; set; } = 50_000;

    /// <summary>Most tool versions one agent version may pin.</summary>
    public int MaxToolsPerAgent { get; set; } = 32;

    /// <summary>
    /// Platform default for a version's per-response tool-call cap, and the tenant maximum for a tenant that has not set one
    /// (amended 2026-11-12; replaces the fixed 8). Bound from <c>AgentCatalog:DefaultMaxToolCallsPerResponse</c>.
    /// </summary>
    public int DefaultMaxToolCallsPerResponse { get; set; } = AgentToolCallLimits.DefaultPerResponse;

    /// <summary>
    /// Platform default for a version's per-node tool-call cap, and the tenant maximum for a tenant that has not set one
    /// (amended 2026-11-12; replaces the fixed 32). Bound from <c>AgentCatalog:DefaultMaxToolCallsPerNode</c>.
    /// </summary>
    public int DefaultMaxToolCallsPerNode { get; set; } = AgentToolCallLimits.DefaultPerNode;

    /// <summary>The configured platform defaults as a caps pair, clamped into the allowed ranges so a bad setting cannot break a run.</summary>
    /// <returns>The platform default caps.</returns>
    public AgentToolCallLimits PlatformDefaults()
    {
        var perResponse = Math.Clamp(DefaultMaxToolCallsPerResponse, 1, AgentToolCallLimits.AbsolutePerResponse);
        var perNode = Math.Clamp(DefaultMaxToolCallsPerNode, perResponse, AgentToolCallLimits.AbsolutePerNode);
        return new AgentToolCallLimits(perResponse, perNode);
    }

    /// <summary>Longest allowed OperationConfigJson or InputSchemaJson, in characters.</summary>
    public int MaxJsonLength { get; set; } = 100_000;
}
