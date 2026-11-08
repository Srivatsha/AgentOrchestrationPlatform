// File: AgentCatalogLimits.cs
// The configurable bounds the catalog enforces (condition C9): the logical model aliases an agent may
// name, and the upper limits on iterations, context tokens, instruction size and tool count. A model
// alias is a LOGICAL name resolved by LLM Gateway routing (spec section 21 Decisions); provider keys
// and real model ids never appear in a definition. The host binds this from the "AgentCatalog"
// configuration section (see AgentCatalogServiceCollectionExtensions); the defaults below are used
// when a value is not configured.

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

    /// <summary>Longest allowed OperationConfigJson or InputSchemaJson, in characters.</summary>
    public int MaxJsonLength { get; set; } = 100_000;
}
