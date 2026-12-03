// File: AgentCard.cs
// build-agents-as-tools (queue step 17.1b-1; ADR 0007 amendment A2, option A). The ONE agent-call contract, A2A-shaped and owned by Swyft, that every agent call uses whatever the transport:
//   * AgentCard: name, version, kind, skills (a description), input schema, output schema. Built from a PUBLISHED, schema-complete agent version; it is also the tool the model sees.
//   * AgentCallStates: the task-state codes (data rows of ref.AgentCallStates; the constants here only name the codes code needs). Only working, completed, failed and refused occur now.
//   * AgentCallResult: the answer, as parts: a data part (the validated output) and an optional text part (a short summary).
//   * AgentCallToolNaming: the tool name of a delegate is GENERATED from the card, never taken from the model.
// The types are plain Application records: no HTTP, no A2A or MCP library. A transport adapter (Local now, A2A in step 17.2) turns a card into calls. A card never carries the agent's prompt,
// its tools, its connections or a secret.

using System.Text;
using AgentPlatform.AgentCatalog.Application.Models;
using AgentPlatform.AgentCatalog.Domain.Enums;
using AgentPlatform.AgentCatalog.Domain.Rules;

namespace AgentPlatform.AgentCatalog.Application.Delegation;

/// <summary>The task-state codes of an agent call (rows of ref.AgentCallStates).</summary>
public static class AgentCallStates
{
    /// <summary>The call was accepted (not used in this build).</summary>
    public const string Submitted = "submitted";

    /// <summary>The callee is running.</summary>
    public const string Working = "working";

    /// <summary>The callee waits for a person (17.3; not used in this build).</summary>
    public const string InputRequired = "input-required";

    /// <summary>The callee returned a validated result.</summary>
    public const string Completed = "completed";

    /// <summary>The callee ran and failed (a timeout is failed with RefusalCode TIMED_OUT).</summary>
    public const string Failed = "failed";

    /// <summary>The call was cancelled (not used in this build).</summary>
    public const string Canceled = "canceled";

    /// <summary>A gate refused the call before the callee ran (cycle, depth, not pinned, bad input, budget).</summary>
    public const string Refused = "refused";

    /// <summary>Every code the contract names, for the "constants match the data rows" check.</summary>
    public static readonly IReadOnlyList<string> All = new[] { Submitted, Working, InputRequired, Completed, Failed, Canceled, Refused };
}

/// <summary>The Agent Card: what a caller needs to know to call a published agent version.</summary>
/// <param name="AgentId">The callee's agent.</param>
/// <param name="AgentVersionId">The exact published version (pinning is by version, never "latest").</param>
/// <param name="Name">The agent's name.</param>
/// <param name="Version">The version number.</param>
/// <param name="Kind">The kind (Reasoning today); it picks the transport adapter.</param>
/// <param name="Skills">The skills text: the agent's description (or a fixed fallback sentence naming it). Never the system prompt.</param>
/// <param name="InputSchemaJson">The callee's input schema; it becomes the tool's fields and the caller cannot edit it.</param>
/// <param name="OutputSchemaJson">The callee's output schema; the callee's validated submit_result matches it.</param>
public sealed record AgentCard(
    Guid AgentId,
    Guid AgentVersionId,
    string Name,
    int Version,
    string Kind,
    string Skills,
    string InputSchemaJson,
    string OutputSchemaJson)
{
    /// <summary>The longest skills text a card carries (the model reads it as the tool description).</summary>
    public const int MaxSkillsLength = 1000;

    /// <summary>The code when a version cannot make a card because it is not Published.</summary>
    public const string NotPublishedCode = DelegationCodes.NotPublished;

    /// <summary>The code when a version cannot make a card because a schema is missing.</summary>
    public const string NoSchemaCode = DelegationCodes.NoSchema;

    /// <summary>Builds a card from a published, schema-complete version.</summary>
    /// <param name="version">The version.</param>
    /// <param name="description">The agent's description, or null.</param>
    /// <param name="refusalCode">Receives the refusal code when no card can be built.</param>
    /// <returns>The card, or null when the version is not Published (DELEGATE_NOT_PUBLISHED) or lacks an input or output schema (DELEGATE_NO_SCHEMA).</returns>
    /// <remarks>
    /// Steps:
    /// 1. Only a Published version has a card (a draft can change).
    /// 2. Both schemas must be present and non-blank.
    /// 3. Skills is the description trimmed and cut to the limit; with none, a fixed sentence naming the agent.
    /// </remarks>
    public static AgentCard? TryBuild(AgentVersionDefinition version, string? description, out string? refusalCode)
    {
        if (version.Status != DefinitionStatus.Published)
        {
            refusalCode = NotPublishedCode;
            return null;
        }

        if (string.IsNullOrWhiteSpace(version.InputSchemaJson) || string.IsNullOrWhiteSpace(version.OutputSchemaJson))
        {
            refusalCode = NoSchemaCode;
            return null;
        }

        refusalCode = null;
        return Create(version.AgentId, version.AgentVersionId, version.AgentName, version.VersionNumber, version.Kind, description, version.InputSchemaJson, version.OutputSchemaJson);
    }

    /// <summary>Builds a card from already-checked parts.</summary>
    /// <param name="agentId">The agent.</param>
    /// <param name="agentVersionId">The version.</param>
    /// <param name="name">The agent's name.</param>
    /// <param name="versionNumber">The version number.</param>
    /// <param name="kind">The kind.</param>
    /// <param name="description">The agent's description, or null.</param>
    /// <param name="inputSchemaJson">The input schema.</param>
    /// <param name="outputSchemaJson">The output schema.</param>
    /// <returns>The card.</returns>
    public static AgentCard Create(
        Guid agentId, Guid agentVersionId, string name, int versionNumber, string kind, string? description, string inputSchemaJson, string outputSchemaJson)
    {
        var skills = string.IsNullOrWhiteSpace(description) ? $"Calls the agent '{name}' (version {versionNumber})." : description.Trim();
        if (skills.Length > MaxSkillsLength)
        {
            skills = skills[..MaxSkillsLength];
        }

        return new AgentCard(agentId, agentVersionId, name, versionNumber, kind, skills, inputSchemaJson, outputSchemaJson);
    }

    /// <summary>The tool the model is offered for this card: a generated name, the skills as description, and the input schema as the fields.</summary>
    /// <returns>The tool schema; the name comes from <see cref="AgentCallToolNaming.For"/>, never from the model.</returns>
    public AgentCallToolSchema ToToolSchema() => new(AgentCallToolNaming.For(this), Skills, InputSchemaJson);
}

/// <summary>The tool offered to a model for one delegate agent (derived from its card).</summary>
/// <param name="ToolName">The generated, provider-safe tool name.</param>
/// <param name="Description">The tool description (the card's skills).</param>
/// <param name="InputSchemaJson">The JSON Schema of the arguments (the callee's input schema, unedited).</param>
public sealed record AgentCallToolSchema(string ToolName, string Description, string InputSchemaJson);

/// <summary>The data part of an agent-call result: the callee's validated output.</summary>
/// <param name="Json">The output as JSON text, valid against the card's output schema.</param>
public sealed record AgentResultDataPart(string Json);

/// <summary>The optional text part of an agent-call result: a short summary.</summary>
/// <param name="Text">The summary text (short; the Runner bounds and cleans it).</param>
public sealed record AgentResultTextPart(string Text);

/// <summary>The answer of one agent call, as parts, with its task state.</summary>
/// <param name="State">One of <see cref="AgentCallStates"/>.</param>
/// <param name="RefusalCode">The stable code of a refusal or failure (DELEGATION_CYCLE, TIMED_OUT, ...), or null.</param>
/// <param name="Data">The data part, present when the state is completed.</param>
/// <param name="Text">The optional text part.</param>
public sealed record AgentCallResult(string State, string? RefusalCode, AgentResultDataPart? Data, AgentResultTextPart? Text)
{
    /// <summary>A completed result.</summary>
    /// <param name="outputJson">The validated output.</param>
    /// <param name="summary">An optional short summary.</param>
    /// <returns>The result.</returns>
    public static AgentCallResult Completed(string outputJson, string? summary = null) =>
        new(AgentCallStates.Completed, null, new AgentResultDataPart(outputJson), string.IsNullOrWhiteSpace(summary) ? null : new AgentResultTextPart(summary));

    /// <summary>A refused result (a gate said no before the callee ran).</summary>
    /// <param name="code">The stable refusal code.</param>
    /// <returns>The result.</returns>
    public static AgentCallResult Refused(string code) => new(AgentCallStates.Refused, code, null, null);

    /// <summary>A failed result (the callee ran and did not return a valid answer).</summary>
    /// <param name="code">The stable code, or null.</param>
    /// <returns>The result.</returns>
    public static AgentCallResult Failed(string? code) => new(AgentCallStates.Failed, code, null, null);
}

/// <summary>Generates the tool name of a delegate agent.</summary>
public static class AgentCallToolNaming
{
    /// <summary>The prefix every delegate tool name starts with.</summary>
    public const string Prefix = "agent_";

    /// <summary>Builds a deterministic, provider-safe tool name for a card.</summary>
    /// <param name="card">The card.</param>
    /// <returns>A name matching <see cref="ToolNameRule.Pattern"/>, at most 64 characters, never the reserved result name, unique per agent version (it ends with part of the version id).</returns>
    /// <remarks>
    /// Steps:
    /// 1. Keep letters and digits of the agent name (other characters become one underscore), at most 40 characters.
    /// 2. Append the first 8 hex characters of the version id, so two agents with the same name, or two versions, differ.
    /// 3. The "agent_" prefix keeps it out of the reserved names (submit_result, read_artifact).
    /// </remarks>
    public static string For(AgentCard card)
    {
        var sb = new StringBuilder();
        var lastUnderscore = true;
        foreach (var ch in card.Name)
        {
            if (sb.Length >= 40)
            {
                break;
            }

            if (ch is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9')
            {
                sb.Append(ch);
                lastUnderscore = false;
            }
            else if (!lastUnderscore)
            {
                sb.Append('_');
                lastUnderscore = true;
            }
        }

        var stem = sb.ToString().Trim('_');
        if (stem.Length == 0)
        {
            stem = "agent";
        }

        var name = $"{Prefix}{stem}_{card.AgentVersionId.ToString("N")[..8]}";
        return name.Length <= 64 ? name : name[..64];
    }
}
