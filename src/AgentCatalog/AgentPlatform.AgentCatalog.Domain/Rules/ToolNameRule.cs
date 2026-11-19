// File: ToolNameRule.cs
// The tool-name rule every model provider shares (amended 2026-11-12, build-agent-tool-calling, gap G3).
// Anthropic and OpenAI accept only names of letters, digits, underscore and hyphen, 1 to 64 characters, but
// the catalog used to allow any 100-character name, so a tool could be published that no provider would
// accept. The rule is checked when a tool version is published, when an agent version is published, and again
// at run time before any provider call. A name is never silently renamed: a bad one is refused with a clear message.

using System.Text.RegularExpressions;

namespace AgentPlatform.AgentCatalog.Domain.Rules;

/// <summary>The provider-safe tool-name rule.</summary>
public static class ToolNameRule
{
    /// <summary>The built-in tool name no tenant tool may take (build-connector-framework, C46): the model's artifact-reading tool.</summary>
    public const string ReservedArtifactToolName = "read_artifact";

    /// <summary>True when the name is reserved for a built-in tool (compared case-insensitively, after trimming).</summary>
    /// <param name="name">The tool name.</param>
    /// <returns>True when reserved.</returns>
    public static bool IsReserved(string? name) =>
        string.Equals(name?.Trim(), ReservedArtifactToolName, StringComparison.OrdinalIgnoreCase);

    /// <summary>The built-in result tool an agent with an output schema ends its turn on (agent contracts); no pinned tool may take the name.</summary>
    public const string ReservedResultToolName = "submit_result";

    /// <summary>True when a pinned tool's name collides with the built-in result tool (compared case-insensitively, after trimming).</summary>
    /// <param name="name">The tool name.</param>
    /// <returns>True when the name is submit_result.</returns>
    public static bool IsResultToolName(string? name) =>
        string.Equals(name?.Trim(), ReservedResultToolName, StringComparison.OrdinalIgnoreCase);

    /// <summary>The pattern, as documented in spec section 21.</summary>
    public const string Pattern = "^[A-Za-z0-9_-]{1,64}$";

    // \z rather than $ so a trailing newline cannot slip through; otherwise identical to Pattern.
    private static readonly Regex Compiled = new(@"^[A-Za-z0-9_-]{1,64}\z", RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    /// <summary>Whether a tool name is acceptable to every provider.</summary>
    /// <param name="name">The candidate name.</param>
    /// <returns>True when it matches <see cref="Pattern"/>.</returns>
    public static bool IsProviderSafe(string? name) => !string.IsNullOrEmpty(name) && Compiled.IsMatch(name);
}
