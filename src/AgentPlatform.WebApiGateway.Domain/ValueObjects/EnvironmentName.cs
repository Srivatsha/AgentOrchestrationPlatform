// File: EnvironmentName.cs
// This chunk's own local EnvironmentName, mirroring AgentPlatform.WorkflowRegistry.Domain.
// ValueObjects.EnvironmentName's closed-set validation against ref.EnvironmentCodes' three
// seeded values exactly (see WorkflowId.cs in this folder for why a local mirror exists rather
// than a shared type). This is the environment "this API instance serves" - configured once at
// startup (Api/Program.cs, from configuration), never accepted per-request from a caller, per
// this component's own SKILL.md Steps text ("reject if not promoted to the environment this API
// instance serves").

namespace AgentPlatform.WebApiGateway.Domain.ValueObjects;

/// <summary>
/// Immutable, equality-by-value environment name, restricted to the values seeded into
/// <c>ref.EnvironmentCodes</c>.
/// </summary>
public readonly record struct EnvironmentName
{
    /// <summary>The complete, closed set of environment codes seeded into <c>ref.EnvironmentCodes</c>.</summary>
    private static readonly string[] ValidCodes = { "Dev", "Staging", "Prod" };

    /// <summary>The environment code (e.g. <c>"Prod"</c>).</summary>
    public string Value { get; }

    /// <summary>
    /// Creates an <see cref="EnvironmentName"/> after confirming it is one of
    /// <c>ref.EnvironmentCodes</c>' seeded values.
    /// </summary>
    /// <param name="value">One of <c>"Dev"</c>, <c>"Staging"</c>, <c>"Prod"</c> (case-sensitive,
    /// matching the seeded rows exactly).</param>
    /// <exception cref="ArgumentException">Thrown when <paramref name="value"/> is not one of the
    /// three seeded environment codes - this is a startup configuration error, not a per-request
    /// one, since this value is never sourced from a request.</exception>
    public EnvironmentName(string value)
    {
        if (Array.IndexOf(ValidCodes, value) < 0)
        {
            throw new ArgumentException(
                $"'{value}' is not a valid environment. Expected one of: {string.Join(", ", ValidCodes)}.",
                nameof(value));
        }

        Value = value;
    }

    /// <summary>The <c>Dev</c> environment.</summary>
    public static EnvironmentName Dev => new("Dev");

    /// <summary>The <c>Staging</c> environment.</summary>
    public static EnvironmentName Staging => new("Staging");

    /// <summary>The <c>Prod</c> environment.</summary>
    public static EnvironmentName Prod => new("Prod");

    /// <summary>Returns the raw environment code string.</summary>
    public override string ToString() => Value;
}
