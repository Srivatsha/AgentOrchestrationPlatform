// File: JsonSchemaValidator.cs
// The platform's JSON Schema validator: BCL only (System.Text.Json and System.Text.RegularExpressions), a documented SUBSET of JSON Schema (drafts 7 to
// 2020-12 in the keywords they share). Owner rule: minimal third-party libraries, and the practical subset an agent contract needs is small enough to own.
//
// SUPPORTED KEYWORDS (enforced)
//   type (a name or an array of names: string, number, integer, boolean, object, array, null), enum, const,
//   minimum, maximum, exclusiveMinimum, exclusiveMaximum, multipleOf,
//   minLength, maxLength, pattern,
//   items (one schema), minItems, maxItems, uniqueItems,
//   properties, required, additionalProperties (boolean or schema), minProperties, maxProperties,
//   allOf, anyOf, oneOf, not,
//   $ref (local only: "#" or "#/json/pointer", usually into $defs or definitions), $defs, definitions.
//   A subschema may also be the boolean true or false.
// ACCEPTED BUT NOT ENFORCED (annotations): $schema, $comment, title, description, default, examples, format, deprecated, readOnly, writeOnly.
// EVERYTHING ELSE IS REFUSED with a clear error rather than silently ignored (an ignored keyword would weaken the contract): for example $id, $anchor,
// a remote $ref (anything not starting with "#"), $dynamicRef, patternProperties, propertyNames, dependentRequired, dependentSchemas, if/then/else,
// contains, prefixItems, tuple-form items, additionalItems, unevaluatedProperties, unevaluatedItems.
//
// HOSTILE-SCHEMA GUARDS (JsonSchemaLimits): schema size, schema depth, subschema count, enum, property and branch counts; patterns are at most 512
// characters, compiled with RegexOptions.NonBacktracking (linear time, no lookaround or back-references) and a match timeout; a reference loop or runaway
// nesting ends in an error at the apply-depth cap; an instance has a size and depth cap; at most 20 errors are reported. Nothing here reads a file, a
// URL or the clock, so it is deterministic and safe inside replayed code. Error messages never repeat an instance VALUE.
// WORK BUDGET: one Validate call may make at most 10,000 + 10 per instance byte schema applications (scratch passes inside anyOf, oneOf and not count too);
// beyond that the call fails closed with one error ("too expensive"), so a reference DAG or a wide combinator fan-out cannot stall a worker.
// PATTERNS: JSON Schema patterns are ECMA-262, where "$" matches only at the very end; .NET "$" also matches before a final newline, so an unescaped "$"
// outside a character class is rewritten to backslash-z before compiling (a value ending in a newline is refused by ^[A-Z]{3}$). Property names taken from an instance are made
// printable (control characters replaced) and cut before they reach an error path.

using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AgentPlatform.AgentContracts;

/// <summary>BCL-only implementation of <see cref="IJsonSchemaValidator"/> for the documented JSON Schema subset.</summary>
public sealed class JsonSchemaValidator : IJsonSchemaValidator
{
    private static readonly HashSet<string> Annotations = new(StringComparer.Ordinal)
    {
        "$schema", "$comment", "title", "description", "default", "examples", "format", "deprecated", "readOnly", "writeOnly",
    };

    private static readonly HashSet<string> TypeNames = new(StringComparer.Ordinal)
    {
        "string", "number", "integer", "boolean", "object", "array", "null",
    };

    /// <summary>The enforced keywords, for documentation and for a test that pins this list to the header above.</summary>
    public static readonly IReadOnlyList<string> SupportedKeywords = new[]
    {
        "type", "enum", "const", "minimum", "maximum", "exclusiveMinimum", "exclusiveMaximum", "multipleOf",
        "minLength", "maxLength", "pattern", "items", "minItems", "maxItems", "uniqueItems",
        "properties", "required", "additionalProperties", "minProperties", "maxProperties",
        "allOf", "anyOf", "oneOf", "not", "$ref", "$defs", "definitions",
    };

    /// <summary>The shared instance; the validator holds no state, so one instance serves every caller.</summary>
    public static JsonSchemaValidator Default { get; } = new();

    // ------------------------------------------------------------------ schema document check

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Refuse a text over the size cap, or one that is not JSON, or whose root is neither an object nor a boolean.
    /// 2. Walk every subschema (properties, items, additionalProperties, allOf, anyOf, oneOf, not, $defs, definitions) checking depth, count and each keyword's own shape.
    /// 3. Refuse any keyword that is not supported, any $ref that is not local and resolvable, and any unsafe pattern.
    /// 4. Refuse a chain of references that only ever points at itself.
    /// </remarks>
    public IReadOnlyList<SchemaError> ValidateSchemaDocument(string schemaJson)
    {
        var errors = new List<SchemaError>();
        if (!TryParseSchema(schemaJson, out var document, errors))
        {
            return errors;
        }

        using (document)
        {
            var check = new SchemaCheck(document.RootElement, errors);
            check.Node(document.RootElement, "$", 1);
            check.CheckReferenceLoops();
        }

        return errors;
    }

    /// <summary>Parses a schema text under the size cap and root-shape rule.</summary>
    /// <param name="schemaJson">The schema text.</param>
    /// <param name="document">The parsed document on success.</param>
    /// <param name="errors">Receives the reason on failure.</param>
    /// <returns>True when parsed.</returns>
    private static bool TryParseSchema(string? schemaJson, out JsonDocument document, List<SchemaError> errors)
    {
        document = null!;
        if (string.IsNullOrWhiteSpace(schemaJson))
        {
            errors.Add(new SchemaError("$", "The schema is empty."));
            return false;
        }

        if (Encoding.UTF8.GetByteCount(schemaJson) > JsonSchemaLimits.MaxSchemaBytes)
        {
            errors.Add(new SchemaError("$", $"The schema is larger than {JsonSchemaLimits.MaxSchemaBytes} bytes."));
            return false;
        }

        try
        {
            document = JsonDocument.Parse(schemaJson, new JsonDocumentOptions { MaxDepth = 64 });
        }
        catch (JsonException)
        {
            errors.Add(new SchemaError("$", "The schema is not valid JSON."));
            return false;
        }

        if (document.RootElement.ValueKind is not (JsonValueKind.Object or JsonValueKind.True or JsonValueKind.False))
        {
            document.Dispose();
            errors.Add(new SchemaError("$", "A schema must be a JSON object."));
            return false;
        }

        return true;
    }

    /// <summary>One walk over a schema document, collecting problems.</summary>
    private sealed class SchemaCheck
    {
        private readonly JsonElement _root;
        private readonly List<SchemaError> _errors;
        private readonly List<(string Path, string Ref)> _refs = new();
        private int _nodes;

        /// <summary>Creates the walker.</summary>
        /// <param name="root">The schema document root (for resolving references).</param>
        /// <param name="errors">Receives the problems.</param>
        public SchemaCheck(JsonElement root, List<SchemaError> errors)
        {
            _root = root;
            _errors = errors;
        }

        /// <summary>Checks one subschema and everything under it.</summary>
        /// <param name="node">The subschema.</param>
        /// <param name="path">Its path in the document.</param>
        /// <param name="depth">Its nesting depth (the root is 1).</param>
        public void Node(JsonElement node, string path, int depth)
        {
            if (_errors.Count >= JsonSchemaLimits.MaxErrors)
            {
                return;
            }

            if (depth > JsonSchemaLimits.MaxSchemaDepth)
            {
                _errors.Add(new SchemaError(path, $"The schema is nested more than {JsonSchemaLimits.MaxSchemaDepth} levels deep."));
                return;
            }

            if (++_nodes > JsonSchemaLimits.MaxSchemaNodes)
            {
                if (_nodes == JsonSchemaLimits.MaxSchemaNodes + 1)
                {
                    _errors.Add(new SchemaError(path, $"The schema has more than {JsonSchemaLimits.MaxSchemaNodes} subschemas."));
                }

                return;
            }

            if (node.ValueKind is JsonValueKind.True or JsonValueKind.False)
            {
                return;
            }

            if (node.ValueKind != JsonValueKind.Object)
            {
                _errors.Add(new SchemaError(path, "A schema must be a JSON object or a boolean."));
                return;
            }

            foreach (var keyword in node.EnumerateObject())
            {
                Keyword(keyword.Name, keyword.Value, node, path, depth);
            }
        }

        /// <summary>Checks one keyword of a schema object.</summary>
        private void Keyword(string name, JsonElement value, JsonElement owner, string path, int depth)
        {
            var at = path + "." + Cap(name);
            if (Annotations.Contains(name))
            {
                if (name == "$schema" && value.ValueKind != JsonValueKind.String)
                {
                    _errors.Add(new SchemaError(at, "$schema must be a string."));
                }

                return;
            }

            switch (name)
            {
                case "type":
                    CheckType(value, at);
                    break;
                case "enum":
                    if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() == 0 || value.GetArrayLength() > JsonSchemaLimits.MaxEnumValues)
                    {
                        _errors.Add(new SchemaError(at, $"enum must be a non-empty array of at most {JsonSchemaLimits.MaxEnumValues} values."));
                    }

                    break;
                case "const":
                    break;
                case "minimum" or "maximum" or "exclusiveMinimum" or "exclusiveMaximum":
                    RequireNumber(value, at, name, positive: false);
                    break;
                case "multipleOf":
                    RequireNumber(value, at, name, positive: true);
                    break;
                case "minLength" or "maxLength" or "minItems" or "maxItems" or "minProperties" or "maxProperties":
                    if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var count) || count < 0)
                    {
                        _errors.Add(new SchemaError(at, $"{name} must be a non-negative whole number."));
                    }

                    break;
                case "pattern":
                    CheckPattern(value, at);
                    break;
                case "uniqueItems":
                    if (value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    {
                        _errors.Add(new SchemaError(at, "uniqueItems must be true or false."));
                    }

                    break;
                case "items":
                    if (value.ValueKind == JsonValueKind.Array)
                    {
                        _errors.Add(new SchemaError(at, "Tuple-form items (an array of schemas) is not supported; use one schema for every element."));
                    }
                    else
                    {
                        Node(value, at, depth + 1);
                    }

                    break;
                case "properties" or "$defs" or "definitions":
                    SchemaMap(value, at, depth, name == "properties");
                    break;
                case "required":
                    CheckRequired(value, at);
                    break;
                case "additionalProperties" or "not":
                    Node(value, at, depth + 1);
                    break;
                case "allOf" or "anyOf" or "oneOf":
                    SchemaList(value, at, depth);
                    break;
                case "$ref":
                    CheckRef(value, at);
                    break;
                default:
                    _errors.Add(new SchemaError(at, UnsupportedMessage(name)));
                    break;
            }
        }

        /// <summary>The message for a keyword outside the supported subset, with a pointer to the right keyword where one exists.</summary>
        private static string UnsupportedMessage(string name) => name switch
        {
            "$id" or "$anchor" or "$dynamicRef" or "$dynamicAnchor" or "$recursiveRef" or "$vocabulary" =>
                $"'{name}' is not supported: references may only point inside the same schema document.",
            _ => $"The keyword '{Cap(name)}' is not supported. Supported keywords: {string.Join(", ", SupportedKeywords)}.",
        };

        /// <summary>Checks the value of a type keyword.</summary>
        private void CheckType(JsonElement value, string at)
        {
            var names = value.ValueKind switch
            {
                JsonValueKind.String => new List<string?> { value.GetString() },
                JsonValueKind.Array => value.EnumerateArray().Select(e => e.ValueKind == JsonValueKind.String ? e.GetString() : null).ToList(),
                _ => new List<string?>(),
            };
            if (names.Count == 0 || names.Any(n => n is null || !TypeNames.Contains(n)) || names.Distinct().Count() != names.Count)
            {
                _errors.Add(new SchemaError(at, "type must be one of string, number, integer, boolean, object, array, null, or a list of them."));
            }
        }

        /// <summary>Requires a JSON number (and, for multipleOf, a positive one).</summary>
        private void RequireNumber(JsonElement value, string at, string name, bool positive)
        {
            if (value.ValueKind != JsonValueKind.Number || !value.TryGetDouble(out var number) || double.IsNaN(number) || double.IsInfinity(number) || (positive && number <= 0))
            {
                _errors.Add(new SchemaError(at, positive ? $"{name} must be a number greater than zero." : $"{name} must be a number."));
            }
        }

        /// <summary>Checks a pattern is a string within the length cap that compiles with the linear-time engine.</summary>
        private void CheckPattern(JsonElement value, string at)
        {
            if (value.ValueKind != JsonValueKind.String)
            {
                _errors.Add(new SchemaError(at, "pattern must be a string."));
                return;
            }

            var pattern = value.GetString() ?? string.Empty;
            if (pattern.Length > JsonSchemaLimits.MaxPatternLength)
            {
                _errors.Add(new SchemaError(at, $"A pattern may be at most {JsonSchemaLimits.MaxPatternLength} characters."));
                return;
            }

            if (!TryCompile(pattern, out _))
            {
                _errors.Add(new SchemaError(at, "The pattern is not supported: it must be a plain regular expression (no look-ahead, look-behind or back-references)."));
            }
        }

        /// <summary>Checks required is a list of unique names within the cap.</summary>
        private void CheckRequired(JsonElement value, string at)
        {
            if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() > JsonSchemaLimits.MaxProperties
                || value.EnumerateArray().Any(e => e.ValueKind != JsonValueKind.String)
                || value.EnumerateArray().Select(e => e.GetString()).Distinct().Count() != value.GetArrayLength())
            {
                _errors.Add(new SchemaError(at, $"required must be a list of at most {JsonSchemaLimits.MaxProperties} unique property names."));
            }
        }

        /// <summary>Checks an object whose members are all subschemas (properties, $defs, definitions).</summary>
        private void SchemaMap(JsonElement value, string at, int depth, bool isProperties)
        {
            if (value.ValueKind != JsonValueKind.Object)
            {
                _errors.Add(new SchemaError(at, "This must be an object whose members are schemas."));
                return;
            }

            if (isProperties && value.EnumerateObject().Count() > JsonSchemaLimits.MaxProperties)
            {
                _errors.Add(new SchemaError(at, $"An object may declare at most {JsonSchemaLimits.MaxProperties} properties."));
                return;
            }

            foreach (var member in value.EnumerateObject())
            {
                Node(member.Value, at + "." + Cap(member.Name), depth + 1);
            }
        }

        /// <summary>Checks an allOf, anyOf or oneOf list.</summary>
        private void SchemaList(JsonElement value, string at, int depth)
        {
            if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() == 0 || value.GetArrayLength() > JsonSchemaLimits.MaxCombinatorBranches)
            {
                _errors.Add(new SchemaError(at, $"This must be a non-empty list of at most {JsonSchemaLimits.MaxCombinatorBranches} schemas."));
                return;
            }

            var index = 0;
            foreach (var branch in value.EnumerateArray())
            {
                Node(branch, $"{at}[{index++}]", depth + 1);
            }
        }

        /// <summary>Checks a $ref is local and points at something that exists.</summary>
        private void CheckRef(JsonElement value, string at)
        {
            if (value.ValueKind != JsonValueKind.String)
            {
                _errors.Add(new SchemaError(at, "$ref must be a string."));
                return;
            }

            var reference = value.GetString() ?? string.Empty;
            if (reference != "#" && !reference.StartsWith("#/", StringComparison.Ordinal))
            {
                _errors.Add(new SchemaError(at, "Only local references are supported: a $ref must be '#' or start with '#/' (a remote or file reference is refused)."));
                return;
            }

            if (!TryResolve(_root, reference, out var target) || target.ValueKind is not (JsonValueKind.Object or JsonValueKind.True or JsonValueKind.False))
            {
                _errors.Add(new SchemaError(at, "This $ref does not point at a schema in this document."));
                return;
            }

            _refs.Add((at, reference));
        }

        /// <summary>Refuses a reference that only ever leads back to itself (A to B to A with nothing in between), which could never be satisfied.</summary>
        public void CheckReferenceLoops()
        {
            foreach (var (path, start) in _refs)
            {
                var seen = new HashSet<string>(StringComparer.Ordinal);
                var current = start;
                var looped = false;
                while (true)
                {
                    if (!seen.Add(current))
                    {
                        looped = true;
                        break;
                    }

                    if (!TryResolve(_root, current, out var target) || target.ValueKind != JsonValueKind.Object)
                    {
                        break;
                    }

                    var onlyRef = target.EnumerateObject().Where(p => !Annotations.Contains(p.Name)).ToList();
                    if (onlyRef.Count == 1 && onlyRef[0].Name == "$ref" && onlyRef[0].Value.ValueKind == JsonValueKind.String)
                    {
                        current = onlyRef[0].Value.GetString() ?? "#";
                        continue;
                    }

                    break;
                }

                if (looped)
                {
                    _errors.Add(new SchemaError(path, "This $ref leads only back to itself."));
                    return;
                }
            }
        }
    }

    // ------------------------------------------------------------------ instance validation

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Check the schema document first; an unacceptable schema returns its problems (prefixed "schema") and nothing is validated.
    /// 2. Refuse an instance over the size cap, not valid JSON, or nested too deeply.
    /// 3. Apply the schema to the instance, keyword by keyword, collecting at most 20 errors with their instance paths.
    /// </remarks>
    public IReadOnlyList<SchemaError> Validate(string schemaJson, string instanceJson)
    {
        var errors = new List<SchemaError>();
        if (!TryParseSchema(schemaJson, out var schema, errors))
        {
            return errors.Select(e => new SchemaError("schema", e.Message)).ToList();
        }

        using (schema)
        {
            var schemaProblems = ValidateSchemaDocument(schemaJson);
            if (schemaProblems.Count > 0)
            {
                return schemaProblems.Select(e => new SchemaError("schema" + e.Path.TrimStart('$'), e.Message)).ToList();
            }

            if (instanceJson is null || Encoding.UTF8.GetByteCount(instanceJson) > JsonSchemaLimits.MaxInstanceBytes)
            {
                return new[] { new SchemaError("$", $"The value is larger than {JsonSchemaLimits.MaxInstanceBytes} bytes.") };
            }

            JsonDocument instance;
            try
            {
                instance = JsonDocument.Parse(instanceJson, new JsonDocumentOptions { MaxDepth = JsonSchemaLimits.MaxInstanceDepth });
            }
            catch (JsonException)
            {
                return new[] { new SchemaError("$", "The value is not valid JSON, or is nested more than " + JsonSchemaLimits.MaxInstanceDepth + " levels deep.") };
            }

            using (instance)
            {
                var run = new Run(schema.RootElement, JsonSchemaLimits.BaseApplyBudget + (long)JsonSchemaLimits.ApplyBudgetPerInstanceByte * Encoding.UTF8.GetByteCount(instanceJson));
                run.Apply(schema.RootElement, instance.RootElement, "$", 0, errors);
                if (run.BudgetExceeded)
                {
                    return new[] { new SchemaError("$", "The schema is too expensive to check this value (too many nested or repeated references and alternatives), so the value was refused.") };
                }

                return errors;
            }
        }
    }

    /// <summary>One validation pass: holds the root (for references) and the compiled-pattern cache.</summary>
    private sealed class Run
    {
        private readonly JsonElement _root;
        private readonly Dictionary<string, Regex?> _patterns = new(StringComparer.Ordinal);
        private readonly long _budget;
        private long _applications;

        /// <summary>Creates a pass over one schema document.</summary>
        /// <param name="root">The schema root.</param>
        /// <param name="budget">The most schema applications this pass may make.</param>
        public Run(JsonElement root, long budget)
        {
            _root = root;
            _budget = budget;
        }

        /// <summary>True once the pass ran out of its work budget; the caller then discards every result of the pass (fail closed).</summary>
        public bool BudgetExceeded { get; private set; }

        /// <summary>Applies one schema to one instance value.</summary>
        /// <param name="schema">The subschema.</param>
        /// <param name="value">The instance value.</param>
        /// <param name="path">The instance path.</param>
        /// <param name="depth">How many schema applications are nested (reference-loop guard).</param>
        /// <param name="errors">Receives the problems (checking stops at the error cap).</param>
        public void Apply(JsonElement schema, JsonElement value, string path, int depth, List<SchemaError> errors)
        {
            if (BudgetExceeded || errors.Count >= JsonSchemaLimits.MaxErrors)
            {
                return;
            }

            if (++_applications > _budget)
            {
                BudgetExceeded = true;
                errors.Add(new SchemaError(path, "The schema is too expensive to check this value."));
                return;
            }

            if (depth > JsonSchemaLimits.MaxApplyDepth)
            {
                errors.Add(new SchemaError(path, "The schema nests or refers to itself too deeply to check this value."));
                return;
            }

            if (schema.ValueKind == JsonValueKind.True)
            {
                return;
            }

            if (schema.ValueKind == JsonValueKind.False)
            {
                errors.Add(new SchemaError(path, "No value is allowed here."));
                return;
            }

            foreach (var keyword in schema.EnumerateObject())
            {
                if (errors.Count >= JsonSchemaLimits.MaxErrors)
                {
                    return;
                }

                Keyword(keyword.Name, keyword.Value, schema, value, path, depth, errors);
            }
        }

        /// <summary>Applies one keyword.</summary>
        private void Keyword(string name, JsonElement arg, JsonElement schema, JsonElement value, string path, int depth, List<SchemaError> errors)
        {
            switch (name)
            {
                case "type":
                    CheckType(arg, value, path, errors);
                    break;
                case "enum":
                {
                    var canonical = Canonical(value);
                    if (!arg.EnumerateArray().Any(a => Canonical(a) == canonical))
                    {
                        errors.Add(new SchemaError(path, "The value is not one of the allowed values: " + Preview(arg) + "."));
                    }

                    break;
                }

                case "const":
                    if (Canonical(arg) != Canonical(value))
                    {
                        errors.Add(new SchemaError(path, "The value must be exactly " + Preview(arg) + "."));
                    }

                    break;
                case "minimum" or "maximum" or "exclusiveMinimum" or "exclusiveMaximum" or "multipleOf":
                    if (value.ValueKind == JsonValueKind.Number)
                    {
                        CheckNumber(name, arg, value, path, errors);
                    }

                    break;
                case "minLength" or "maxLength" or "pattern":
                    if (value.ValueKind == JsonValueKind.String)
                    {
                        CheckString(name, arg, value.GetString() ?? string.Empty, path, errors);
                    }

                    break;
                case "minItems" or "maxItems" or "uniqueItems" or "items":
                    if (value.ValueKind == JsonValueKind.Array)
                    {
                        CheckArray(name, arg, value, path, depth, errors);
                    }

                    break;
                case "required" or "properties" or "additionalProperties" or "minProperties" or "maxProperties":
                    if (value.ValueKind == JsonValueKind.Object)
                    {
                        CheckObject(name, arg, schema, value, path, depth, errors);
                    }

                    break;
                case "allOf":
                    foreach (var branch in arg.EnumerateArray())
                    {
                        Apply(branch, value, path, depth + 1, errors);
                    }

                    break;
                case "anyOf" or "oneOf":
                    CheckAlternatives(name, arg, value, path, depth, errors);
                    break;
                case "not":
                {
                    var scratch = new List<SchemaError>();
                    Apply(arg, value, path, depth + 1, scratch);
                    if (scratch.Count == 0)
                    {
                        errors.Add(new SchemaError(path, "The value matches a shape the schema forbids."));
                    }

                    break;
                }

                case "$ref":
                    if (TryResolve(_root, arg.GetString() ?? "#", out var target))
                    {
                        Apply(target, value, path, depth + 1, errors);
                    }

                    break;
            }
        }

        /// <summary>The type keyword: any listed type may match (integer accepts a whole number written with a fraction, such as 3.0).</summary>
        private static void CheckType(JsonElement arg, JsonElement value, string path, List<SchemaError> errors)
        {
            var wanted = arg.ValueKind == JsonValueKind.String ? new[] { arg.GetString()! } : arg.EnumerateArray().Select(e => e.GetString()!).ToArray();
            if (!wanted.Any(t => Matches(t, value)))
            {
                errors.Add(new SchemaError(path, $"Expected {string.Join(" or ", wanted)} but found {KindName(value)}."));
            }
        }

        /// <summary>True when the value is of the named JSON Schema type.</summary>
        private static bool Matches(string type, JsonElement value) => type switch
        {
            "string" => value.ValueKind == JsonValueKind.String,
            "boolean" => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
            "null" => value.ValueKind == JsonValueKind.Null,
            "object" => value.ValueKind == JsonValueKind.Object,
            "array" => value.ValueKind == JsonValueKind.Array,
            "number" => value.ValueKind == JsonValueKind.Number,
            "integer" => value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var d) && !double.IsInfinity(d) && d == Math.Floor(d),
            _ => false,
        };

        /// <summary>The JSON type name of a value, for messages.</summary>
        private static string KindName(JsonElement value) => value.ValueKind switch
        {
            JsonValueKind.True or JsonValueKind.False => "boolean",
            JsonValueKind.Number => Matches("integer", value) ? "integer" : "number",
            JsonValueKind.Undefined => "nothing",
            _ => value.ValueKind.ToString().ToLowerInvariant(),
        };

        /// <summary>Numeric bounds and multipleOf.</summary>
        private static void CheckNumber(string name, JsonElement arg, JsonElement value, string path, List<SchemaError> errors)
        {
            if (!value.TryGetDouble(out var number) || !arg.TryGetDouble(out var limit))
            {
                return;
            }

            var shown = arg.GetRawText();
            switch (name)
            {
                case "minimum" when number < limit:
                    errors.Add(new SchemaError(path, $"The number must be at least {shown}."));
                    break;
                case "maximum" when number > limit:
                    errors.Add(new SchemaError(path, $"The number must be at most {shown}."));
                    break;
                case "exclusiveMinimum" when number <= limit:
                    errors.Add(new SchemaError(path, $"The number must be greater than {shown}."));
                    break;
                case "exclusiveMaximum" when number >= limit:
                    errors.Add(new SchemaError(path, $"The number must be less than {shown}."));
                    break;
                case "multipleOf" when !IsMultiple(value, arg, number, limit):
                    errors.Add(new SchemaError(path, $"The number must be a multiple of {shown}."));
                    break;
            }
        }

        /// <summary>Whether a number is a multiple of a factor: exact decimal arithmetic when both fit a decimal, otherwise a tolerance on doubles.</summary>
        private static bool IsMultiple(JsonElement value, JsonElement factor, double number, double limit)
        {
            if (value.TryGetDecimal(out var v) && factor.TryGetDecimal(out var f) && f != 0)
            {
                return v % f == 0;
            }

            var ratio = number / limit;
            return Math.Abs(ratio - Math.Round(ratio)) < 1e-9;
        }

        /// <summary>Length (in Unicode code points) and pattern.</summary>
        private void CheckString(string name, JsonElement arg, string text, string path, List<SchemaError> errors)
        {
            if (name == "pattern")
            {
                var pattern = arg.GetString() ?? string.Empty;
                if (!_patterns.TryGetValue(pattern, out var regex))
                {
                    TryCompile(pattern, out regex);
                    _patterns[pattern] = regex;
                }

                if (regex is null)
                {
                    errors.Add(new SchemaError(path, "The text could not be checked against the schema's pattern."));
                    return;
                }

                try
                {
                    if (!regex.IsMatch(text))
                    {
                        errors.Add(new SchemaError(path, "The text does not match the required pattern " + Cap(pattern) + "."));
                    }
                }
                catch (RegexMatchTimeoutException)
                {
                    errors.Add(new SchemaError(path, "Checking the text against the schema's pattern took too long, so it was refused."));
                }

                return;
            }

            var length = text.EnumerateRunes().Count();
            if (name == "minLength" && arg.TryGetInt32(out var min) && length < min)
            {
                errors.Add(new SchemaError(path, $"The text must be at least {min} characters."));
            }
            else if (name == "maxLength" && arg.TryGetInt32(out var max) && length > max)
            {
                errors.Add(new SchemaError(path, $"The text must be at most {max} characters."));
            }
        }

        /// <summary>minItems, maxItems, uniqueItems and items.</summary>
        private void CheckArray(string name, JsonElement arg, JsonElement value, string path, int depth, List<SchemaError> errors)
        {
            var length = value.GetArrayLength();
            switch (name)
            {
                case "minItems" when arg.TryGetInt32(out var min) && length < min:
                    errors.Add(new SchemaError(path, $"The list must have at least {min} item(s)."));
                    break;
                case "maxItems" when arg.TryGetInt32(out var max) && length > max:
                    errors.Add(new SchemaError(path, $"The list must have at most {max} item(s)."));
                    break;
                case "uniqueItems" when arg.ValueKind == JsonValueKind.True:
                    var seen = new HashSet<string>(StringComparer.Ordinal);
                    if (value.EnumerateArray().Any(item => !seen.Add(Canonical(item))))
                    {
                        errors.Add(new SchemaError(path, "The list must not repeat an item."));
                    }

                    break;
                case "items":
                    var index = 0;
                    foreach (var item in value.EnumerateArray())
                    {
                        Apply(arg, item, $"{path}[{index++}]", depth + 1, errors);
                    }

                    break;
            }
        }

        /// <summary>required, properties, additionalProperties, minProperties and maxProperties.</summary>
        private void CheckObject(string name, JsonElement arg, JsonElement schema, JsonElement value, string path, int depth, List<SchemaError> errors)
        {
            switch (name)
            {
                case "required":
                    foreach (var required in arg.EnumerateArray())
                    {
                        if (!value.TryGetProperty(required.GetString()!, out _))
                        {
                            errors.Add(new SchemaError(path, $"The required property '{Cap(required.GetString()!)}' is missing."));
                        }
                    }

                    break;
                case "properties":
                    foreach (var declared in arg.EnumerateObject())
                    {
                        if (value.TryGetProperty(declared.Name, out var member))
                        {
                            Apply(declared.Value, member, path + "." + Cap(declared.Name), depth + 1, errors);
                        }
                    }

                    break;
                case "additionalProperties":
                    var declaredNames = schema.TryGetProperty("properties", out var props) && props.ValueKind == JsonValueKind.Object
                        ? props.EnumerateObject().Select(p => p.Name).ToHashSet(StringComparer.Ordinal)
                        : new HashSet<string>(StringComparer.Ordinal);
                    foreach (var extra in value.EnumerateObject().Where(p => !declaredNames.Contains(p.Name)))
                    {
                        if (arg.ValueKind == JsonValueKind.False)
                        {
                            errors.Add(new SchemaError(path + "." + Cap(extra.Name), "This property is not allowed by the schema."));
                        }
                        else
                        {
                            Apply(arg, extra.Value, path + "." + Cap(extra.Name), depth + 1, errors);
                        }

                        if (errors.Count >= JsonSchemaLimits.MaxErrors)
                        {
                            return;
                        }
                    }

                    break;
                case "minProperties" when arg.TryGetInt32(out var min) && value.EnumerateObject().Count() < min:
                    errors.Add(new SchemaError(path, $"The object must have at least {min} property(ies)."));
                    break;
                case "maxProperties" when arg.TryGetInt32(out var max) && value.EnumerateObject().Count() > max:
                    errors.Add(new SchemaError(path, $"The object must have at most {max} property(ies)."));
                    break;
            }
        }

        /// <summary>anyOf (at least one branch) and oneOf (exactly one).</summary>
        private void CheckAlternatives(string name, JsonElement arg, JsonElement value, string path, int depth, List<SchemaError> errors)
        {
            var matched = 0;
            var details = new List<string>();
            var branchNumber = 0;
            foreach (var branch in arg.EnumerateArray())
            {
                branchNumber++;
                var scratch = new List<SchemaError>();
                Apply(branch, value, path, depth + 1, scratch);
                if (scratch.Count == 0)
                {
                    matched++;
                }
                else if (details.Count < 3)
                {
                    details.Add($"option {branchNumber}: {scratch[0].Path} {scratch[0].Message}");
                }
            }

            if (matched == 0)
            {
                errors.Add(new SchemaError(path, $"The value matches none of the allowed alternatives ({string.Join("; ", details)})."));
            }
            else if (name == "oneOf" && matched > 1)
            {
                errors.Add(new SchemaError(path, "The value matches more than one of the alternatives, and must match exactly one."));
            }
        }
    }

    // ------------------------------------------------------------------ shared helpers

    /// <summary>Compiles a pattern with the linear-time engine and a match timeout.</summary>
    /// <param name="pattern">The pattern text.</param>
    /// <param name="regex">The compiled expression, or null when the engine does not support it.</param>
    /// <returns>True when compiled.</returns>
    private static bool TryCompile(string pattern, out Regex? regex)
    {
        try
        {
            regex = new Regex(ToEcmaEnd(pattern), RegexOptions.NonBacktracking | RegexOptions.CultureInvariant, JsonSchemaLimits.PatternTimeout);
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or RegexParseException)
        {
            regex = null;
            return false;
        }
    }

    /// <summary>Rewrites each unescaped "$" outside a character class to backslash-z (end of text only, as in ECMA-262) so a trailing newline is not accepted.</summary>
    /// <param name="pattern">The pattern text.</param>
    /// <returns>The pattern with end anchors made strict.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Walk the characters; a backslash keeps itself and the next character unchanged (so an escaped dollar stays a literal dollar).
    /// 2. Track whether inside a character class: "[" opens it, "]" closes it (a "]" right after "[" or "[^" is a literal member).
    /// 3. Outside a class, replace "$" by backslash-z; inside a class "$" is a literal and is kept.
    /// </remarks>
    internal static string ToEcmaEnd(string pattern)
    {
        var builder = new StringBuilder(pattern.Length + 4);
        var inClass = false;
        var classStart = 0;
        for (var i = 0; i < pattern.Length; i++)
        {
            var c = pattern[i];
            if (c == '\\' && i + 1 < pattern.Length)
            {
                builder.Append(c).Append(pattern[++i]);
                continue;
            }

            if (inClass)
            {
                var atStart = i == classStart || (i == classStart + 1 && pattern[classStart] == '^');
                if (c == ']' && !atStart)
                {
                    inClass = false;
                }

                builder.Append(c);
            }
            else if (c == '[')
            {
                inClass = true;
                classStart = i + 1;
                builder.Append(c);
            }
            else if (c == '$')
            {
                builder.Append("\\z");
            }
            else
            {
                builder.Append(c);
            }
        }

        return builder.ToString();
    }

    /// <summary>Resolves a local reference ("#" or "#/a/b") to the element it names.</summary>
    /// <param name="root">The schema document root.</param>
    /// <param name="reference">The reference text.</param>
    /// <param name="target">The element on success.</param>
    /// <returns>True when every pointer step exists.</returns>
    private static bool TryResolve(JsonElement root, string reference, out JsonElement target)
    {
        target = root;
        if (reference == "#")
        {
            return true;
        }

        if (!reference.StartsWith("#/", StringComparison.Ordinal))
        {
            return false;
        }

        foreach (var raw in reference[2..].Split('/'))
        {
            var step = Uri.UnescapeDataString(raw).Replace("~1", "/", StringComparison.Ordinal).Replace("~0", "~", StringComparison.Ordinal);
            if (target.ValueKind == JsonValueKind.Object && target.TryGetProperty(step, out var next))
            {
                target = next;
            }
            else if (target.ValueKind == JsonValueKind.Array && int.TryParse(step, NumberStyles.None, CultureInfo.InvariantCulture, out var index) && index < target.GetArrayLength())
            {
                target = target[index];
            }
            else
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>A canonical text of a JSON value (object members sorted, numbers normalised) used to compare values for enum, const and uniqueItems.</summary>
    /// <param name="value">The value.</param>
    /// <returns>The canonical text.</returns>
    private static string Canonical(JsonElement value)
    {
        var builder = new StringBuilder();
        WriteCanonical(value, builder);
        return builder.ToString();
    }

    /// <summary>Appends the canonical form of a value.</summary>
    private static void WriteCanonical(JsonElement value, StringBuilder builder)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Object:
                builder.Append('{');
                foreach (var member in value.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal))
                {
                    builder.Append(JsonSerializer.Serialize(member.Name)).Append(':');
                    WriteCanonical(member.Value, builder);
                    builder.Append(',');
                }

                builder.Append('}');
                break;
            case JsonValueKind.Array:
                builder.Append('[');
                foreach (var item in value.EnumerateArray())
                {
                    WriteCanonical(item, builder);
                    builder.Append(',');
                }

                builder.Append(']');
                break;
            case JsonValueKind.Number:
                builder.Append(value.TryGetDouble(out var d) ? d.ToString("R", CultureInfo.InvariantCulture) : value.GetRawText());
                break;
            case JsonValueKind.String:
                builder.Append(JsonSerializer.Serialize(value.GetString()));
                break;
            default:
                builder.Append(value.GetRawText());
                break;
        }
    }

    /// <summary>A short schema-side rendering of an enum or const argument for a message (schema text, never an instance value).</summary>
    private static string Preview(JsonElement arg) => Cap(arg.GetRawText(), 120);

    /// <summary>Cuts a name or text taken from the schema or instance to a safe length for a message or path, replacing control characters with "?".</summary>
    /// <param name="text">The raw text.</param>
    /// <param name="max">The most characters kept.</param>
    /// <returns>Printable text of at most max characters (plus an ellipsis when cut).</returns>
    private static string Cap(string text, int max = 64)
    {
        var cut = text.Length <= max ? text : text[..max] + "...";
        return cut.Any(char.IsControl) ? new string(cut.Select(ch => char.IsControl(ch) ? '?' : ch).ToArray()) : cut;
    }
}
