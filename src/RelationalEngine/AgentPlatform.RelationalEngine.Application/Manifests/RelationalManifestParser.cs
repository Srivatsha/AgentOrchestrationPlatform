// File: RelationalManifestParser.cs
// Parses and validates a Relational connector definition manifest (threat model R5, R8, R13, R16, C7, C13, C32). It is used at draft save and publish
// (Platform API, when wired, for fast feedback) and by the Runner when it loads a manifest: it is pure and does no I/O. Rules:
//   * engine must be "Relational" and the provider must be in the set of providers REGISTERED in this process (C7): a Runner without the SqlServer
//     provider refuses the manifest as a whole (ENGINE_NOT_AVAILABLE / PROVIDER_NOT_AVAILABLE);
//   * every key is checked against an allow-list (UNKNOWN_PROPERTY), so no field the engine does not know can ride along;
//   * an approvedQuery's template is at most 8,000 characters, has at most 50 declared parameters whose names match R5, its declared columns use only
//     the readable types of R16, and (when a validator is supplied) the template passes IReadOnlyStatementValidator (QUERY_NOT_READ_ONLY);
//   * a readTable declares one object (schema + name) and its columns; identifiers are at most 128 characters without control characters (R8);
//   * a describeSchema declares its objects (R17); sideEffect, when stated, must be "Read" (read-only release).
// Errors carry a stable code and a path, never a submitted value.

using System.Text.Json;
using System.Text.RegularExpressions;
using AgentPlatform.RelationalEngine.Application.Provider;
using AgentPlatform.RelationalEngine.Application.Validation;
using AgentPlatform.RelationalEngine.Domain;

namespace AgentPlatform.RelationalEngine.Application.Manifests;

/// <summary>Validates and parses Relational manifests. Stateless and thread-safe.</summary>
public static class RelationalManifestParser
{
    /// <summary>The SQL types an engine will read (threat model R16), lower case.</summary>
    public static readonly IReadOnlySet<string> ReadableSqlTypes = new HashSet<string>(StringComparer.Ordinal)
    {
        "tinyint", "smallint", "int", "bigint", "bit", "decimal", "numeric", "money", "smallmoney", "float", "real", "char", "varchar", "nchar", "nvarchar",
        "date", "time", "datetime", "datetime2", "smalldatetime", "datetimeoffset", "uniqueidentifier",
    };

    private static readonly Regex KeyPattern = new("^[a-z][a-z0-9_]{0,63}$", RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static readonly Regex ParameterNamePattern = new("^[A-Za-z][A-Za-z0-9_]{0,63}$", RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static readonly string[] TopLevelKeys = { "manifestVersion", "engine", "provider", "version", "display", "auth", "timeoutSeconds", "operations" };
    private static readonly string[] OperationKeys = { "key", "displayName", "description", "sideEffect", "kind", "sql", "parameters", "columns", "object", "objects", "keyColumns", "limit", "timeoutSeconds", "objectKind" };
    private static readonly string[] ParameterTypes = { "string", "integer", "number", "boolean", "date", "date-time", "uuid" };

    /// <summary>Parses a manifest.</summary>
    /// <param name="manifestJson">The manifest text.</param>
    /// <param name="registeredProviders">The providers registered for the Relational engine in this process (empty when the engine is not registered).</param>
    /// <param name="validator">When given, every approved query template is validated too.</param>
    /// <returns>All errors found, or the parsed manifest.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Refuse an oversized or non-JSON text, a non-object root and unknown top-level keys.
    /// 2. Check manifestVersion, engine and provider (the provider must be registered in this process), version and display.
    /// 3. Check every operation by kind; collect errors with paths.
    /// 4. Return the errors, or the parsed model when there are none.
    /// </remarks>
    public static RelationalManifestParseResult Parse(string manifestJson, IReadOnlySet<string> registeredProviders, IReadOnlyStatementValidator? validator = null)
    {
        ArgumentNullException.ThrowIfNull(manifestJson);
        ArgumentNullException.ThrowIfNull(registeredProviders);
        var errors = new List<RelationalManifestError>();
        if (manifestJson.Length > 524_288)
        {
            return Fail(errors, "MANIFEST_TOO_LARGE", "$", "The manifest is larger than 512 K characters.");
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(manifestJson, new JsonDocumentOptions { MaxDepth = 32 });
        }
        catch (JsonException)
        {
            return Fail(errors, "MANIFEST_NOT_JSON", "$", "The manifest is not valid JSON within a nesting depth of 32.");
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return Fail(errors, "MANIFEST_NOT_OBJECT", "$", "The manifest must be a JSON object.");
            }

            CheckKeys(root, "$", TopLevelKeys, errors);
            if (!root.TryGetProperty("manifestVersion", out var mv) || mv.ValueKind != JsonValueKind.Number || !mv.TryGetInt32(out var mvInt) || mvInt != 1)
            {
                errors.Add(new RelationalManifestError("MANIFEST_VERSION", "$.manifestVersion", "manifestVersion must be the number 1."));
            }

            var engine = ReadString(root, "engine", "$", 50, true, errors) ?? string.Empty;
            var provider = ReadString(root, "provider", "$", 100, true, errors) ?? string.Empty;
            var version = ReadString(root, "version", "$", 50, true, errors) ?? string.Empty;
            if (engine.Length > 0 && !string.Equals(engine, RelationalConstants.EngineType, StringComparison.Ordinal))
            {
                errors.Add(new RelationalManifestError("ENGINE_NOT_AVAILABLE", "$.engine", "This parser accepts only the Relational engine."));
            }
            else if (engine.Length > 0 && provider.Length > 0 && !registeredProviders.Contains(provider))
            {
                errors.Add(new RelationalManifestError(registeredProviders.Count == 0 ? "ENGINE_NOT_AVAILABLE" : "PROVIDER_NOT_AVAILABLE", "$.provider", "The engine or provider is not registered in this process."));
            }

            var (name, description) = CheckDisplay(root, errors);
            CheckAuth(root, errors);
            var timeout = ReadOptionalInt(root, "timeoutSeconds", "$", 1, RelationalLimits.PlatformMaxTimeoutSeconds, "TIMEOUT_TOO_HIGH", errors);
            var operations = CheckOperations(root, validator, errors);
            return errors.Count > 0
                ? new RelationalManifestParseResult(errors, null)
                : new RelationalManifestParseResult(errors, new RelationalManifest(engine, provider, version, name, description, timeout, operations));
        }
    }

    /// <summary>Builds a one-error failure.</summary>
    private static RelationalManifestParseResult Fail(List<RelationalManifestError> errors, string code, string path, string message)
    {
        errors.Add(new RelationalManifestError(code, path, message));
        return new RelationalManifestParseResult(errors, null);
    }

    /// <summary>Checks the display block.</summary>
    private static (string Name, string Description) CheckDisplay(JsonElement root, List<RelationalManifestError> errors)
    {
        if (!root.TryGetProperty("display", out var display) || display.ValueKind != JsonValueKind.Object)
        {
            errors.Add(new RelationalManifestError("DISPLAY_REQUIRED", "$.display", "display is required and must be an object."));
            return (string.Empty, string.Empty);
        }

        CheckKeys(display, "$.display", new[] { "name", "description", "iconKey" }, errors);
        var name = ReadString(display, "name", "$.display", 200, true, errors) ?? string.Empty;
        var description = ReadString(display, "description", "$.display", 2000, false, errors) ?? string.Empty;
        var icon = ReadString(display, "iconKey", "$.display", 50, false, errors);
        if (icon is not null && icon != "database" && icon != "generic")
        {
            errors.Add(new RelationalManifestError("ICON_KEY_INVALID", "$.display.iconKey", "iconKey must be database or generic."));
        }

        return (name, description);
    }

    /// <summary>Checks the auth block: only a type, a placement and a hint, never a value.</summary>
    private static void CheckAuth(JsonElement root, List<RelationalManifestError> errors)
    {
        if (!root.TryGetProperty("auth", out var auth))
        {
            return;
        }

        if (auth.ValueKind != JsonValueKind.Object)
        {
            errors.Add(new RelationalManifestError("AUTH_INVALID", "$.auth", "auth must be an object."));
            return;
        }

        CheckKeys(auth, "$.auth", new[] { "type", "placement", "credentialScopeHint" }, errors);
        var type = ReadString(auth, "type", "$.auth", 50, false, errors);
        if (type is not null and not ("none" or "basic" or "databaseLogin"))
        {
            errors.Add(new RelationalManifestError("AUTH_TYPE_INVALID", "$.auth.type", "auth.type must be none, basic or databaseLogin."));
        }

        ReadString(auth, "credentialScopeHint", "$.auth", 200, false, errors);
        if (auth.TryGetProperty("placement", out var placement))
        {
            if (placement.ValueKind != JsonValueKind.Object)
            {
                errors.Add(new RelationalManifestError("AUTH_PLACEMENT_INVALID", "$.auth.placement", "placement must be an object."));
            }
            else
            {
                CheckKeys(placement, "$.auth.placement", new[] { "in", "name" }, errors);
                var where = ReadString(placement, "in", "$.auth.placement", 30, true, errors);
                if (where is not null && where != "database-login")
                {
                    errors.Add(new RelationalManifestError("AUTH_PLACEMENT_INVALID", "$.auth.placement.in", "placement.in must be database-login."));
                }
            }
        }
    }

    /// <summary>Checks the operations array.</summary>
    private static IReadOnlyList<RelationalOperationSpec> CheckOperations(JsonElement root, IReadOnlyStatementValidator? validator, List<RelationalManifestError> errors)
    {
        var result = new List<RelationalOperationSpec>();
        if (!root.TryGetProperty("operations", out var operations) || operations.ValueKind != JsonValueKind.Array || operations.GetArrayLength() == 0)
        {
            errors.Add(new RelationalManifestError("OPERATIONS_REQUIRED", "$.operations", "operations is required and must be a non-empty array."));
            return result;
        }

        if (operations.GetArrayLength() > 200)
        {
            errors.Add(new RelationalManifestError("TOO_MANY_OPERATIONS", "$.operations", "A manifest may hold at most 200 operations."));
            return result;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var index = 0;
        foreach (var operation in operations.EnumerateArray())
        {
            var path = $"$.operations[{index++}]";
            var parsed = CheckOperation(operation, path, validator, errors);
            if (parsed is null)
            {
                continue;
            }

            if (!seen.Add(parsed.Key))
            {
                errors.Add(new RelationalManifestError("OPERATION_KEY_DUPLICATE", path + ".key", "Operation keys must be unique."));
            }

            result.Add(parsed);
        }

        return result;
    }

    /// <summary>Checks one operation by its kind.</summary>
    private static RelationalOperationSpec? CheckOperation(JsonElement operation, string path, IReadOnlyStatementValidator? validator, List<RelationalManifestError> errors)
    {
        if (operation.ValueKind != JsonValueKind.Object)
        {
            errors.Add(new RelationalManifestError("OPERATION_INVALID", path, "An operation must be an object."));
            return null;
        }

        CheckKeys(operation, path, OperationKeys, errors);
        var key = ReadString(operation, "key", path, 64, true, errors) ?? string.Empty;
        if (key.Length > 0 && !KeyPattern.IsMatch(key))
        {
            errors.Add(new RelationalManifestError("OPERATION_KEY_INVALID", path + ".key", "An operation key must match ^[a-z][a-z0-9_]{0,63}$."));
        }

        var displayName = ReadString(operation, "displayName", path, 200, true, errors) ?? string.Empty;
        var description = ReadString(operation, "description", path, 2000, false, errors) ?? string.Empty;
        if (operation.TryGetProperty("sideEffect", out var side) && !(side.ValueKind == JsonValueKind.String && side.GetString() == "Read"))
        {
            errors.Add(new RelationalManifestError("WRITE_NOT_SUPPORTED", path + ".sideEffect", "Only read operations are supported."));
        }

        var kind = ReadString(operation, "kind", path, 30, true, errors) ?? string.Empty;
        var timeout = ReadOptionalInt(operation, "timeoutSeconds", path, 1, RelationalLimits.PlatformMaxTimeoutSeconds, "TIMEOUT_TOO_HIGH", errors);
        var limit = ReadOptionalInt(operation, "limit", path, 1, RelationalLimits.HardCapRecords, "LIMIT_TOO_HIGH", errors);

        CheckObjectKind(operation, path, kind, errors);
        string? sql = null;
        string? schema = null;
        string? obj = null;
        var parameters = new List<RelationalParameterSpec>();
        var columns = new List<RelationalColumnDeclaration>();
        var objects = new List<DeclaredObject>();
        var keyColumns = new List<string>();
        switch (kind)
        {
            case RelationalConstants.ApprovedQueryKind:
                sql = CheckSql(operation, path, errors);
                CheckParameters(operation, path, parameters, errors);
                CheckColumns(operation, path, true, columns, errors);
                if (sql is not null && validator is not null)
                {
                    var verdict = validator.Validate(sql, parameters.Select(p => new RelationalParameterDeclaration(p.Name, p.Type, p.Sensitive)).ToList(), columns);
                    if (!verdict.IsAccepted)
                    {
                        errors.Add(new RelationalManifestError(RelationalErrorCodes.QueryNotReadOnly, path + ".sql", "The template is not a single read-only statement within the allowed grammar."));
                    }
                }

                break;
            case RelationalConstants.ReadTableKind:
                (schema, obj) = CheckObject(operation, path, errors);
                CheckColumns(operation, path, true, columns, errors);
                CheckKeyColumns(operation, path, columns, keyColumns, errors);
                break;
            case RelationalConstants.DescribeSchemaKind:
                CheckObjects(operation, path, objects, errors);
                break;
            case "":
                break;
            default:
                errors.Add(new RelationalManifestError("OPERATION_KIND_INVALID", path + ".kind", "kind must be approvedQuery, readTable or describeSchema."));
                break;
        }

        return new RelationalOperationSpec(key, displayName, description, kind, sql, parameters, columns, schema, obj, objects, keyColumns, limit, timeout);
    }

    /// <summary>D2: objectKind is display metadata on a readTable only; the value must be one of the allow-listed kinds.</summary>
    /// <remarks>
    /// Steps:
    /// 1. Nothing to do when the property is absent.
    /// 2. Refuse it on any kind other than readTable (OBJECT_KIND_NOT_ALLOWED).
    /// 3. Refuse a non-string or an unknown value (OBJECT_KIND_INVALID); the value is never echoed.
    /// </remarks>
    private static void CheckObjectKind(JsonElement operation, string path, string kind, List<RelationalManifestError> errors)
    {
        if (!operation.TryGetProperty("objectKind", out var element))
        {
            return;
        }

        if (kind != RelationalConstants.ReadTableKind)
        {
            errors.Add(new RelationalManifestError("OBJECT_KIND_NOT_ALLOWED", path + ".objectKind", "objectKind is allowed on a readTable operation only."));
            return;
        }

        if (element.ValueKind != JsonValueKind.String || !IntrospectedObjectKinds.Allowed.Contains(element.GetString() ?? string.Empty))
        {
            errors.Add(new RelationalManifestError("OBJECT_KIND_INVALID", path + ".objectKind", "objectKind must be table, view, indexedView or materializedView."));
        }
    }

    /// <summary>Reads the template and applies the length rule (R2 limits).</summary>
    private static string? CheckSql(JsonElement operation, string path, List<RelationalManifestError> errors)
    {
        if (!operation.TryGetProperty("sql", out var element) || element.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(element.GetString()))
        {
            errors.Add(new RelationalManifestError("SQL_REQUIRED", path + ".sql", "An approved query needs a non-empty sql template."));
            return null;
        }

        var text = element.GetString()!;
        if (text.Length > RelationalLimits.MaxTemplateCharacters)
        {
            errors.Add(new RelationalManifestError("SQL_TOO_LONG", path + ".sql", "The template is longer than 8,000 characters."));
            return null;
        }

        return text;
    }

    /// <summary>Checks the declared parameters of an approved query (R5, R7).</summary>
    private static void CheckParameters(JsonElement operation, string path, List<RelationalParameterSpec> into, List<RelationalManifestError> errors)
    {
        if (!operation.TryGetProperty("parameters", out var parameters))
        {
            return;
        }

        if (parameters.ValueKind != JsonValueKind.Array || parameters.GetArrayLength() > RelationalLimits.MaxParameters)
        {
            errors.Add(new RelationalManifestError("PARAMETERS_INVALID", path + ".parameters", "parameters must be an array of at most 50 entries."));
            return;
        }

        var names = new HashSet<string>(StringComparer.Ordinal);
        var i = 0;
        foreach (var p in parameters.EnumerateArray())
        {
            var pp = $"{path}.parameters[{i++}]";
            if (p.ValueKind != JsonValueKind.Object)
            {
                errors.Add(new RelationalManifestError("PARAMETER_INVALID", pp, "A parameter must be an object."));
                continue;
            }

            CheckKeys(p, pp, new[] { "name", "type", "required", "maxLength", "precision", "scale", "sensitive" }, errors);
            var name = ReadString(p, "name", pp, 64, true, errors) ?? string.Empty;
            if (name.Length > 0 && !ParameterNamePattern.IsMatch(name))
            {
                errors.Add(new RelationalManifestError("PARAMETER_NAME_INVALID", pp + ".name", "A parameter name must match ^[A-Za-z][A-Za-z0-9_]{0,63}$."));
            }

            if (name.Length > 0 && !names.Add(name))
            {
                errors.Add(new RelationalManifestError("PARAMETER_DUPLICATE", pp + ".name", "Parameter names must be unique."));
            }

            var type = ReadString(p, "type", pp, 16, true, errors) ?? string.Empty;
            if (type.Length > 0 && !ParameterTypes.Contains(type, StringComparer.Ordinal))
            {
                errors.Add(new RelationalManifestError("PARAMETER_TYPE_INVALID", pp + ".type", "type must be string, integer, number, boolean, date, date-time or uuid."));
            }

            var required = ReadBool(p, "required", pp, errors);
            var sensitive = ReadBool(p, "sensitive", pp, errors);
            var maxLength = ReadOptionalInt(p, "maxLength", pp, 1, RelationalLimits.MaxStringParameterLength, "PARAMETER_LIMIT_INVALID", errors);
            var precision = ReadOptionalInt(p, "precision", pp, 1, 38, "PARAMETER_LIMIT_INVALID", errors);
            var scale = ReadOptionalInt(p, "scale", pp, 0, 38, "PARAMETER_LIMIT_INVALID", errors);
            if (scale is not null && (precision is null || scale > precision))
            {
                errors.Add(new RelationalManifestError("PARAMETER_LIMIT_INVALID", pp + ".scale", "scale needs a precision and cannot exceed it."));
            }

            into.Add(new RelationalParameterSpec(name, type, required, maxLength, (byte?)precision, (byte?)scale, sensitive));
        }
    }

    /// <summary>Checks declared columns (R15, R16, R24).</summary>
    private static void CheckColumns(JsonElement operation, string path, bool required, List<RelationalColumnDeclaration> into, List<RelationalManifestError> errors)
    {
        if (!operation.TryGetProperty("columns", out var columns) || columns.ValueKind != JsonValueKind.Array || columns.GetArrayLength() == 0)
        {
            if (required)
            {
                errors.Add(new RelationalManifestError("COLUMNS_REQUIRED", path + ".columns", "columns must declare at least one column (SELECT * is not allowed)."));
            }

            return;
        }

        if (columns.GetArrayLength() > 200)
        {
            errors.Add(new RelationalManifestError("COLUMNS_INVALID", path + ".columns", "At most 200 columns can be declared."));
            return;
        }

        var names = new HashSet<string>(StringComparer.Ordinal);
        var i = 0;
        foreach (var c in columns.EnumerateArray())
        {
            var cp = $"{path}.columns[{i++}]";
            if (c.ValueKind != JsonValueKind.Object)
            {
                errors.Add(new RelationalManifestError("COLUMN_INVALID", cp, "A column must be an object."));
                continue;
            }

            CheckKeys(c, cp, new[] { "name", "type", "sensitive" }, errors);
            var name = ReadIdentifier(c, "name", cp, errors);
            var type = ReadString(c, "type", cp, 32, true, errors)?.ToLowerInvariant();
            if (type is not null && !ReadableSqlTypes.Contains(type))
            {
                errors.Add(new RelationalManifestError(RelationalErrorCodes.UnsupportedColumnType, cp + ".type", "The column type is not one the engine reads; CAST it in the template."));
            }

            if (name is not null && !names.Add(name))
            {
                errors.Add(new RelationalManifestError("COLUMN_DUPLICATE", cp + ".name", "Column names must be unique."));
            }

            if (name is not null && type is not null)
            {
                into.Add(new RelationalColumnDeclaration(name, type, ReadBool(c, "sensitive", cp, errors)));
            }
        }
    }

    /// <summary>Checks the key columns of a readTable against the declared columns.</summary>
    private static void CheckKeyColumns(JsonElement operation, string path, IReadOnlyList<RelationalColumnDeclaration> columns, List<string> into, List<RelationalManifestError> errors)
    {
        if (!operation.TryGetProperty("keyColumns", out var keys))
        {
            return;
        }

        if (keys.ValueKind != JsonValueKind.Array || keys.GetArrayLength() > 16)
        {
            errors.Add(new RelationalManifestError("KEY_COLUMNS_INVALID", path + ".keyColumns", "keyColumns must be an array of at most 16 declared column names."));
            return;
        }

        foreach (var key in keys.EnumerateArray())
        {
            var text = key.ValueKind == JsonValueKind.String ? key.GetString() : null;
            if (text is null || !columns.Any(c => string.Equals(c.Name, text, StringComparison.Ordinal)))
            {
                errors.Add(new RelationalManifestError("KEY_COLUMNS_INVALID", path + ".keyColumns", "Every key column must be a declared column."));
                return;
            }

            into.Add(text);
        }
    }

    /// <summary>Checks the single declared object of a readTable.</summary>
    private static (string? Schema, string? Name) CheckObject(JsonElement operation, string path, List<RelationalManifestError> errors)
    {
        if (!operation.TryGetProperty("object", out var element) || element.ValueKind != JsonValueKind.Object)
        {
            errors.Add(new RelationalManifestError("OBJECT_REQUIRED", path + ".object", "A readTable needs an object with schema and name."));
            return (null, null);
        }

        return ReadObject(element, path + ".object", errors);
    }

    /// <summary>Checks the declared objects of a describeSchema.</summary>
    private static void CheckObjects(JsonElement operation, string path, List<DeclaredObject> into, List<RelationalManifestError> errors)
    {
        if (!operation.TryGetProperty("objects", out var objects) || objects.ValueKind != JsonValueKind.Array || objects.GetArrayLength() is 0 or > 100)
        {
            errors.Add(new RelationalManifestError("OBJECTS_REQUIRED", path + ".objects", "A describeSchema needs 1 to 100 declared objects."));
            return;
        }

        var i = 0;
        foreach (var o in objects.EnumerateArray())
        {
            var op = $"{path}.objects[{i++}]";
            if (o.ValueKind != JsonValueKind.Object)
            {
                errors.Add(new RelationalManifestError("OBJECT_INVALID", op, "An object must be an object."));
                continue;
            }

            var (schema, name) = ReadObject(o, op, errors);
            if (schema is not null && name is not null)
            {
                into.Add(new DeclaredObject(schema, name));
            }
        }
    }

    /// <summary>Reads {schema, name} with the identifier rules (R8).</summary>
    private static (string? Schema, string? Name) ReadObject(JsonElement element, string path, List<RelationalManifestError> errors)
    {
        CheckKeys(element, path, new[] { "schema", "name" }, errors);
        var schema = ReadIdentifier(element, "schema", path, errors);
        var name = ReadIdentifier(element, "name", path, errors);
        if (schema is null || name is null)
        {
            return (null, null);
        }

        // S2 (W36): the shared system-object rule. Printable ASCII only, no padding; sys, INFORMATION_SCHEMA, sys* and spt_* objects are never readable or describable.
        var verdict = SystemObjectRule.Check(schema, name);
        if (verdict != SystemObjectVerdict.Allowed)
        {
            errors.Add(new RelationalManifestError(SystemObjectRule.CodeFor(verdict), path, verdict == SystemObjectVerdict.IdentifierInvalid
                ? "An object schema and name must be printable ASCII without leading or trailing spaces."
                : "System objects cannot be read or described; expose the data through a view."));
            return (null, null);
        }

        return (schema, name);
    }

    /// <summary>Reads an identifier: 1 to 128 characters, no control or bidi or zero-width characters (R8, R18).</summary>
    private static string? ReadIdentifier(JsonElement element, string name, string path, List<RelationalManifestError> errors)
    {
        var text = ReadString(element, name, path, RelationalLimits.MaxIdentifierLength, true, errors);
        if (text is null)
        {
            return null;
        }

        if (text.Any(c => char.IsControl(c) || (c >= '‪' && c <= '‮') || (c >= '⁦' && c <= '⁩') || (c >= '​' && c <= '‍') || c == '⁠' || c == '﻿'))
        {
            errors.Add(new RelationalManifestError("IDENTIFIER_INVALID", $"{path}.{name}", "An identifier must not contain control, bidi or zero-width characters."));
            return null;
        }

        return text;
    }

    /// <summary>Adds an UNKNOWN_PROPERTY error for every property not in the allow-list.</summary>
    private static void CheckKeys(JsonElement element, string path, string[] allowed, List<RelationalManifestError> errors)
    {
        foreach (var property in element.EnumerateObject())
        {
            if (!allowed.Contains(property.Name, StringComparer.Ordinal))
            {
                errors.Add(new RelationalManifestError("UNKNOWN_PROPERTY", path + ".(property)", "This property is not part of the Relational manifest format."));
            }
        }
    }

    /// <summary>Reads a bounded text property.</summary>
    private static string? ReadString(JsonElement element, string name, string path, int maxLength, bool required, List<RelationalManifestError> errors)
    {
        if (!element.TryGetProperty(name, out var value))
        {
            if (required)
            {
                errors.Add(new RelationalManifestError("PROPERTY_REQUIRED", $"{path}.{name}", $"{name} is required."));
            }

            return null;
        }

        if (value.ValueKind != JsonValueKind.String)
        {
            errors.Add(new RelationalManifestError("PROPERTY_INVALID", $"{path}.{name}", $"{name} must be text."));
            return null;
        }

        var text = value.GetString()!;
        if ((required && text.Length == 0) || text.Length > maxLength)
        {
            errors.Add(new RelationalManifestError("PROPERTY_LENGTH", $"{path}.{name}", $"{name} must be 1 to {maxLength} characters."));
            return null;
        }

        return text;
    }

    /// <summary>Reads an optional boolean (false when absent).</summary>
    private static bool ReadBool(JsonElement element, string name, string path, List<RelationalManifestError> errors)
    {
        if (!element.TryGetProperty(name, out var value))
        {
            return false;
        }

        if (value.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            return value.GetBoolean();
        }

        errors.Add(new RelationalManifestError("PROPERTY_INVALID", $"{path}.{name}", $"{name} must be true or false."));
        return false;
    }

    /// <summary>Reads an optional whole number within [min, max].</summary>
    private static int? ReadOptionalInt(JsonElement element, string name, string path, int min, int max, string code, List<RelationalManifestError> errors)
    {
        if (!element.TryGetProperty(name, out var value))
        {
            return null;
        }

        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var number) || number < min)
        {
            errors.Add(new RelationalManifestError("PROPERTY_INVALID", $"{path}.{name}", $"{name} must be a whole number of at least {min}."));
            return null;
        }

        if (number > max)
        {
            errors.Add(new RelationalManifestError(code, $"{path}.{name}", $"{name} cannot be above {max}."));
            return null;
        }

        return number;
    }
}
