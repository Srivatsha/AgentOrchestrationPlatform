// File: JsonSchemaLimits.cs
// The hard bounds the JSON Schema validator enforces so a hostile or accidental schema or instance cannot burn CPU or memory (ADR 0002 threat note):
// size, depth, node and error counts, and the regular-expression budget. Constants, not configuration, so every host behaves the same and a replayed run
// validates the same way it did the first time.

namespace AgentPlatform.AgentContracts;

/// <summary>Fixed caps for schema and instance validation.</summary>
public static class JsonSchemaLimits
{
    /// <summary>Largest schema text, in UTF-8 bytes.</summary>
    public const int MaxSchemaBytes = 64 * 1024;

    /// <summary>Largest instance text, in UTF-8 bytes (a submitted result, a bound input or a mapped object).</summary>
    public const int MaxInstanceBytes = 512 * 1024;

    /// <summary>Deepest schema nesting (subschemas inside subschemas) the document check accepts.</summary>
    public const int MaxSchemaDepth = 24;

    /// <summary>Deepest instance nesting accepted.</summary>
    public const int MaxInstanceDepth = 32;

    /// <summary>Most subschemas one schema document may hold.</summary>
    public const int MaxSchemaNodes = 2000;

    /// <summary>Most schema applications nested at run time (counts references and combinators too), so a reference loop ends in an error.</summary>
    public const int MaxApplyDepth = 128;

    /// <summary>Most errors one validation reports; checking stops there.</summary>
    public const int MaxErrors = 20;

    /// <summary>Longest regular expression a schema may carry, in characters.</summary>
    public const int MaxPatternLength = 512;

    /// <summary>Longest time one pattern match may take before it counts as a failure.</summary>
    public static readonly TimeSpan PatternTimeout = TimeSpan.FromMilliseconds(250);

    /// <summary>Most values an <c>enum</c> may list.</summary>
    public const int MaxEnumValues = 256;

    /// <summary>Most properties one <c>properties</c> object may declare, and most names one <c>required</c> array may list.</summary>
    public const int MaxProperties = 200;

    /// <summary>Most branches one allOf, anyOf or oneOf may have.</summary>
    public const int MaxCombinatorBranches = 32;

    /// <summary>Schema applications one validation may always make, whatever the instance size.</summary>
    public const int BaseApplyBudget = 10_000;

    /// <summary>Extra schema applications allowed per byte of instance text (a large legitimate list needs several per element).</summary>
    public const int ApplyBudgetPerInstanceByte = 10;
}
