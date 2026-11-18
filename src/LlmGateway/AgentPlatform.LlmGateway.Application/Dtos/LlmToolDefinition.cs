// File: LlmToolDefinition.cs
// A typed tool definition on the normalized LlmRequest (spec section 9, amended 2026-11-12 by
// build-agent-tool-calling). It carries what the model is allowed to see about a tool: a name that is safe
// for every provider, a description, and the JSON Schema of the arguments. It carries nothing the model
// could use to choose a connector, an operation or a credential scope: those stay in the pinned tool
// version on the platform side. Each provider adapter turns it into its own wire shape.

using System.Text.RegularExpressions;

namespace AgentPlatform.LlmGateway.Application.Dtos;

/// <summary>One tool offered to the model for a call.</summary>
/// <param name="Name">The tool name; must match <see cref="NamePattern"/> (the intersection of what Anthropic and OpenAI accept).</param>
/// <param name="Description">What the tool does, as the model should read it.</param>
/// <param name="InputSchemaJson">The JSON Schema (an object) of the tool's arguments, as JSON text.</param>
public sealed record LlmToolDefinition(string Name, string Description, string InputSchemaJson)
{
    /// <summary>The tool-name rule shared by Anthropic and OpenAI: letters, digits, underscore and hyphen, 1 to 64 characters.</summary>
    public const string NamePattern = "^[A-Za-z0-9_-]{1,64}$";

    // \z (not $) so a trailing newline cannot slip through; otherwise identical to NamePattern.
    private static readonly Regex NameRegex = new(@"^[A-Za-z0-9_-]{1,64}\z", RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    /// <summary>Whether a name is acceptable to every provider.</summary>
    /// <param name="name">The candidate tool name.</param>
    /// <returns>True when it matches <see cref="NamePattern"/>.</returns>
    public static bool IsValidName(string? name) => !string.IsNullOrEmpty(name) && NameRegex.IsMatch(name);
}
