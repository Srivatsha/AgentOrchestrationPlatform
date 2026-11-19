// File: IJsonSchemaValidator.cs
// The one seam for JSON Schema work in the platform (ADR 0002, agent contracts). Agent Catalog uses it to refuse a bad schema at save and publish,
// the Agent Runner uses it to validate a bound input before the model is called and a submitted result afterwards, and the Workflow Registry uses
// it when it reads an upstream agent's output schema at promotion. The shipped implementation is JsonSchemaValidator (BCL only, a documented subset
// of JSON Schema); nothing else in the platform may validate JSON Schema, so a library could be swapped in behind this interface alone.

namespace AgentPlatform.AgentContracts;

/// <summary>One problem found in a schema or an instance.</summary>
/// <param name="Path">Where, as <c>$</c> then <c>.property</c> and <c>[index]</c> steps. For a schema problem the path is into the schema document; for an instance problem it is into the instance.</param>
/// <param name="Message">What is wrong, in plain words. Messages never repeat an instance value (only schema text and instance property names).</param>
public sealed record SchemaError(string Path, string Message);

/// <summary>Validates JSON Schema documents and instances against them.</summary>
public interface IJsonSchemaValidator
{
    /// <summary>Checks that a text is a schema this platform can enforce: valid JSON, within the size and depth caps, using only supported keywords, with only local references and safe patterns.</summary>
    /// <param name="schemaJson">The schema text.</param>
    /// <returns>The problems; empty when the schema is acceptable.</returns>
    IReadOnlyList<SchemaError> ValidateSchemaDocument(string schemaJson);

    /// <summary>Validates an instance against a schema.</summary>
    /// <param name="schemaJson">The schema text; it should already have passed <see cref="ValidateSchemaDocument"/> (an unacceptable schema yields its schema problems as errors).</param>
    /// <param name="instanceJson">The instance text.</param>
    /// <returns>The problems found (at most <see cref="JsonSchemaLimits.MaxErrors"/>); empty when the instance conforms.</returns>
    IReadOnlyList<SchemaError> Validate(string schemaJson, string instanceJson);
}
