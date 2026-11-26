// File: CatalogValidation.cs
// Pure validation of catalog requests, used when a draft is saved and again, inside the store's
// transaction, when a version is published (limits or aliases may have been tightened since the save).
// Every method collects ALL problems and throws one AgentCatalogValidationException; no message echoes
// a submitted value that could be a secret (a secret-like JSON key is reported by a masked path only).

using System.Text.Json;
using AgentPlatform.AgentContracts;
using System.Text.RegularExpressions;
using AgentPlatform.AgentCatalog.Application.Models;
using AgentPlatform.AgentCatalog.Domain.Exceptions;
using AgentPlatform.AgentCatalog.Domain.Rules;

namespace AgentPlatform.AgentCatalog.Application.Services;

/// <summary>Validation rules for agents, tools and their drafts.</summary>
public sealed class CatalogValidation
{
    private static readonly Regex ToolNamePattern = new("^[A-Za-z][A-Za-z0-9_-]{0,63}$", RegexOptions.Compiled, TimeSpan.FromSeconds(1));
    private static readonly Regex OperationKeyPattern = new("^[a-z0-9_]+$", RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static readonly Regex PointerPattern = new("^[A-Za-z0-9_.:/-]+$", RegexOptions.Compiled, TimeSpan.FromSeconds(1));

    private readonly AgentCatalogLimits _limits;
    private readonly IJsonSchemaValidator _schemas;

    /// <summary>Creates the validator over the configured limits.</summary>
    /// <param name="limits">The configured bounds.</param>
    /// <param name="schemas">The JSON Schema validator used for an agent version's input and output schemas (null: the shared BCL validator).</param>
    public CatalogValidation(AgentCatalogLimits limits, IJsonSchemaValidator? schemas = null)
    {
        _limits = limits;
        _schemas = schemas ?? JsonSchemaValidator.Default;
    }

    /// <summary>Validates a create-agent request.</summary>
    /// <param name="request">The request.</param>
    /// <exception cref="AgentCatalogValidationException">When the name or description breaks a rule.</exception>
    public void ValidateCreateAgent(CreateAgentRequest request)
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(request.Name) || request.Name.Trim().Length > 200)
        {
            errors.Add("Name is required and must be at most 200 characters.");
        }

        if (request.Description is { Length: > 1000 })
        {
            errors.Add("Description must be at most 1000 characters.");
        }

        Throw(errors);
    }

    /// <summary>Validates a create-tool request.</summary>
    /// <param name="request">The request.</param>
    /// <exception cref="AgentCatalogValidationException">When the name or description breaks a rule.</exception>
    public void ValidateCreateTool(CreateToolRequest request)
    {
        var errors = new List<string>();
        if (string.IsNullOrEmpty(request.Name) || !ToolNamePattern.IsMatch(request.Name))
        {
            errors.Add("Name must start with a letter and contain only letters, digits, underscore and hyphen (at most 64 characters).");
        }

        if (string.IsNullOrWhiteSpace(request.Description) || request.Description.Length > 1000)
        {
            errors.Add("Description is required and must be at most 1000 characters.");
        }

        Throw(errors);
    }

    /// <summary>Validates an agent draft's own content (tool existence and status are checked by the store and at publish).</summary>
    /// <param name="draft">The draft content.</param>
    /// <param name="tenantMaximum">The tenant's tool-call maximum to hold the draft's caps to, or null to check only the absolute ranges.</param>
    /// <exception cref="AgentCatalogValidationException">When any limit, the alias or the tool list breaks a rule.</exception>
    /// <remarks>
    /// Steps:
    /// 1. Instructions are required and bounded.
    /// 2. The alias is null or one of the configured logical aliases (case-insensitive).
    /// 3. Iterations and context tokens are between 1 and the configured limits.
    /// 4. The tool list has no empty or repeated id and is within the configured count.
    /// 5. Tool-call caps (when given): per response 1 to 64, per node 1 to 1000, per response not above per node, and neither above the tenant maximum.
    /// </remarks>
    public void ValidateAgentDraft(AgentDraft draft, AgentToolCallLimits? tenantMaximum = null)
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(draft.SystemInstructions))
        {
            errors.Add("SystemInstructions is required.");
        }
        else if (draft.SystemInstructions.Length > _limits.MaxInstructionsLength)
        {
            errors.Add($"SystemInstructions must be at most {_limits.MaxInstructionsLength} characters.");
        }

        if (draft.ModelAlias is not null && !IsKnownAlias(draft.ModelAlias))
        {
            errors.Add($"ModelAlias must be one of the configured aliases ({string.Join(", ", _limits.ModelAliases)}) or omitted for the default route.");
        }

        if (draft.MaxIterations < 1 || draft.MaxIterations > _limits.MaxIterationsLimit)
        {
            errors.Add($"MaxIterations must be between 1 and {_limits.MaxIterationsLimit}.");
        }

        if (draft.MaxContextTokens < 1 || draft.MaxContextTokens > _limits.MaxContextTokensLimit)
        {
            errors.Add($"MaxContextTokens must be between 1 and {_limits.MaxContextTokensLimit}.");
        }

        var tools = draft.ToolVersionIds ?? Array.Empty<Guid>();
        if (tools.Count > _limits.MaxToolsPerAgent)
        {
            errors.Add($"An agent version may pin at most {_limits.MaxToolsPerAgent} tool versions.");
        }

        if (tools.Any(id => id == Guid.Empty) || tools.Distinct().Count() != tools.Count)
        {
            errors.Add("ToolVersionIds must not contain an empty or repeated id.");
        }

        ValidateCaps(draft.MaxToolCallsPerResponse, draft.MaxToolCallsPerNode, tenantMaximum, errors);
        if (draft.ToolResultWindow is < 0 or > AgentToolCallLimits.AbsoluteToolResultWindow)
        {
            errors.Add($"ToolResultWindow must be between 0 and {AgentToolCallLimits.AbsoluteToolResultWindow}.");
        }

        var schemaProblems = ContractSchemaProblems(draft);
        if (schemaProblems.Count > 0)
        {
            // One coded 400 that lists every problem (schema problems with their masked paths, then the other draft problems under the root path).
            var details = schemaProblems.Concat(errors.Select(e => new ValidationDetail("DRAFT_INVALID", "$", e))).ToList();
            throw new AgentCatalogValidationException("AGENT_SCHEMA_INVALID", details);
        }

        Throw(errors);
    }

    /// <summary>The error code for a contract schema that is not a schema this platform can enforce.</summary>
    public const string SchemaInvalidCode = "SCHEMA_INVALID";

    /// <summary>The error code for a contract schema that looks like it holds a secret.</summary>
    public const string SchemaSecretCode = "SCHEMA_SECRET_LIKE";

    /// <summary>The error code for an input schema whose top level is not an object.</summary>
    public const string SchemaRootCode = "SCHEMA_ROOT_NOT_OBJECT";

    /// <summary>Checks an agent version's optional input and output schemas (ADR 0002).</summary>
    /// <param name="draft">The draft content.</param>
    /// <returns>The coded problems with masked paths; empty when both schemas are absent or acceptable.</returns>
    /// <remarks>
    /// Steps:
    /// 1. A null schema is fine (a schema-less agent). A blank one is refused.
    /// 2. The secret-content rule runs first: a secret-looking key or value is reported by masked path only and ends the check of that schema.
    /// 3. The schema must be acceptable to the JSON Schema validator: valid JSON within the size and depth caps, supported keywords only, local references only, safe patterns.
    /// 4. The input schema must describe an object at its top level (type object), because the agent's input is a set of named fields.
    /// </remarks>
    private IReadOnlyList<ValidationDetail> ContractSchemaProblems(AgentDraft draft)
    {
        var details = new List<ValidationDetail>();
        foreach (var (field, json, mustBeObject) in new[]
        {
            ("InputSchemaJson", draft.InputSchemaJson, true),
            ("OutputSchemaJson", draft.OutputSchemaJson, false),
        })
        {
            if (json is null)
            {
                continue;
            }

            if (string.IsNullOrWhiteSpace(json))
            {
                details.Add(new ValidationDetail(SchemaInvalidCode, field, "The schema must be omitted or a JSON Schema, not blank."));
                continue;
            }

            var secretPaths = SecretLikeContent.FindPaths(json);
            if (secretPaths.Count > 0)
            {
                details.AddRange(secretPaths.Take(5).Select(p => new ValidationDetail(
                    SchemaSecretCode, field + p.TrimStart('$'), "A schema must not contain secrets; this looks like one. Reference a credential scope on a tool instead.")));
                continue;
            }

            var problems = _schemas.ValidateSchemaDocument(json);
            if (problems.Count > 0)
            {
                details.AddRange(problems.Take(5).Select(p => new ValidationDetail(SchemaInvalidCode, field + p.Path.TrimStart('$'), p.Message)));
                continue;
            }

            if (!IsObjectRoot(json))
            {
                details.Add(new ValidationDetail(SchemaInvalidCode, field, "A schema must be a JSON object (a bare true or false is not stored)."));
                continue;
            }

            if (mustBeObject && !DeclaresObjectRoot(json))
            {
                details.Add(new ValidationDetail(SchemaRootCode, field, "An input schema must describe an object: declare \"type\": \"object\" at the top level, with the input fields under \"properties\"."));
            }
        }

        return details;
    }

    /// <summary>True when the schema text is a JSON object (the database column accepts only an object or array).</summary>
    /// <param name="json">A schema already known to be valid.</param>
    private static bool IsObjectRoot(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.ValueKind == JsonValueKind.Object;
    }

    /// <summary>True when the schema's top level declares <c>"type": "object"</c>.</summary>
    /// <param name="json">A schema already known to be valid.</param>
    private static bool DeclaresObjectRoot(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.ValueKind == JsonValueKind.Object
            && document.RootElement.TryGetProperty("type", out var type)
            && type.ValueKind == JsonValueKind.String
            && type.GetString() == "object";
    }

    /// <summary>Adds an error for each tool-call cap that is out of range, misordered, or above the tenant maximum.</summary>
    /// <param name="perResponse">The per-response cap, or null when not supplied (nothing to check).</param>
    /// <param name="perNode">The per-node cap, or null when not supplied.</param>
    /// <param name="tenantMaximum">The tenant maximum, or null for none.</param>
    /// <param name="errors">Collects the problems.</param>
    private static void ValidateCaps(int? perResponse, int? perNode, AgentToolCallLimits? tenantMaximum, List<string> errors)
    {
        if (perResponse is { } response)
        {
            if (response < 1 || response > AgentToolCallLimits.AbsolutePerResponse)
            {
                errors.Add($"MaxToolCallsPerResponse must be between 1 and {AgentToolCallLimits.AbsolutePerResponse}.");
            }
            else if (tenantMaximum is not null && response > tenantMaximum.MaxToolCallsPerResponse)
            {
                errors.Add($"MaxToolCallsPerResponse must be at most the tenant maximum of {tenantMaximum.MaxToolCallsPerResponse}.");
            }
        }

        if (perNode is { } node)
        {
            if (node < 1 || node > AgentToolCallLimits.AbsolutePerNode)
            {
                errors.Add($"MaxToolCallsPerNode must be between 1 and {AgentToolCallLimits.AbsolutePerNode}.");
            }
            else if (tenantMaximum is not null && node > tenantMaximum.MaxToolCallsPerNode)
            {
                errors.Add($"MaxToolCallsPerNode must be at most the tenant maximum of {tenantMaximum.MaxToolCallsPerNode}.");
            }
        }

        if (perResponse is { } r && perNode is { } n && r >= 1 && n >= 1 && r > n)
        {
            errors.Add("MaxToolCallsPerResponse must not be more than MaxToolCallsPerNode.");
        }
    }

    /// <summary>Validates a tool draft's own content (the connector type's existence is enforced by the store and a foreign key).</summary>
    /// <param name="draft">The draft content.</param>
    /// <exception cref="AgentCatalogValidationException">When the content breaks a rule or OperationConfigJson or InputSchemaJson looks like it holds a secret.</exception>
    /// <remarks>
    /// Steps:
    /// 1. Connector type is required and at most 100 characters.
    /// 2. Both JSON fields are bounded, valid JSON and a JSON object.
    /// 3. OperationConfigJson and InputSchemaJson (both reach the model or a connector) are scanned: a secret-looking
    ///    key or value is refused, reported by a masked path only (flagged key names are cut to 3 characters).
    /// 4. Credential target type and scope name are both set or both null, and pointer-shaped.
    /// </remarks>
    public void ValidateToolDraft(ToolDraft draft)
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(draft.ConnectorType) || draft.ConnectorType.Length > 100)
        {
            errors.Add("ConnectorType is required and must be at most 100 characters.");
        }

        var configIsObject = CheckJsonObject(draft.OperationConfigJson, "OperationConfigJson", errors);
        var schemaIsObject = CheckJsonObject(draft.InputSchemaJson, "InputSchemaJson", errors);
        if (configIsObject)
        {
            CheckNoSecrets(draft.OperationConfigJson, "OperationConfigJson", errors);
        }

        if (schemaIsObject)
        {
            CheckNoSecrets(draft.InputSchemaJson, "InputSchemaJson", errors);
        }

        if (!string.IsNullOrWhiteSpace(draft.ConnectorOperationKey)
            && (draft.ConnectorOperationKey.Length > 100 || !OperationKeyPattern.IsMatch(draft.ConnectorOperationKey)))
        {
            errors.Add("ConnectorOperationKey must be at most 100 characters of lower-case letters, digits and underscores.");
        }

        // C25: the 'definition' operation exists only with its pin (definition version, connection, operation key); without it the draft
        // would fall back to the legacy request path. Compared case-insensitively because the catalog lookup is.
        if (draft.Pin is null && string.Equals(draft.ConnectorOperationKey?.Trim(), ConnectorOperationRule.HttpApiDefinitionOperationKey, StringComparison.OrdinalIgnoreCase))
        {
            // Direct pick of an internal engine entry: OPERATION_NOT_AVAILABLE (owner decision). DEFINITION_PIN_REQUIRED stays for a
            // definition-backed version that is missing part of its pin (publish).
            throw new AgentCatalogValidationException(ConnectorOperationRule.NotAvailableCode, "The 'definition' operation is an internal engine entry and cannot be chosen directly; a definition tool is created by pinning a definition version, a connection and an operation.");
        }

        // BE-C01: a browser operation with a runtime needs a pinned Browser connection; without one it is refused with the same answer as a missing connection.
        if (draft.Pin is null && ConnectorOperationRule.IsBrowser(draft.ConnectorType, ConnectorOperationRule.EffectiveOperationKey(draft.ConnectorType, draft.ConnectorOperationKey)))
        {
            throw new AgentCatalogValidationException("DEFINITION_PIN_INVALID", "The definition version, connection or operation was not found, or does not match each other.");
        }

        if (draft.Pin is { } pin)
        {
            if (pin.DefinitionVersionId == Guid.Empty || pin.ConnectionId == Guid.Empty
                || string.IsNullOrWhiteSpace(pin.OperationKey) || pin.OperationKey.Length > 64 || !OperationKeyPattern.IsMatch(pin.OperationKey))
            {
                errors.Add("The definition pin needs a definition version id, a connection id and an operation key (lower-case letters, digits and underscores).");
            }

            if (pin.MaxRecordsPerCall is { } cap && (cap < 1 || cap > 1000))
            {
                errors.Add("maxRecordsPerCall must be from 1 to 1,000.");
            }

            // S5: fixed values reach a URL, so they get the same secret scan as the schema and the config (a masked path only, never the value).
            if (pin.FixedParametersJson is { } fixedJson)
            {
                CheckNoSecrets(BrowserToolRules.WithoutSecureRef(fixedJson), "fixedParameters", errors); // BE-C29 (the secure reference holds a Credential asset NAME, never a value)
            }
        }

        var hasTarget = !string.IsNullOrWhiteSpace(draft.CredentialTargetType);
        var hasScope = !string.IsNullOrWhiteSpace(draft.CredentialScopeName);
        if (hasTarget != hasScope)
        {
            errors.Add("CredentialTargetType and CredentialScopeName must both be set or both be omitted.");
        }
        else if (hasTarget)
        {
            if (draft.CredentialTargetType!.Length > 50 || !PointerPattern.IsMatch(draft.CredentialTargetType))
            {
                errors.Add("CredentialTargetType must be at most 50 characters of letters, digits and . _ : / -.");
            }

            if (!AgentPlatform.AgentCatalog.Domain.Rules.CredentialScopeNameRule.IsValid(draft.CredentialScopeName!.Trim()))
            {
                errors.Add("CredentialScopeName: " + AgentPlatform.AgentCatalog.Domain.Rules.CredentialScopeNameRule.Description);
            }
        }

        Throw(errors);
    }

    /// <summary>Adds an error listing the masked paths when the JSON holds a secret-looking key or value; never echoes a value or a full flagged key.</summary>
    private static void CheckNoSecrets(string json, string field, List<string> errors)
    {
        var secretPaths = SecretLikeContent.FindPaths(json);
        if (secretPaths.Count > 0)
        {
            errors.Add($"{field} must not contain secrets; it looks like it does at: "
                + string.Join(", ", secretPaths.Take(5))
                + ". Reference a credential scope on the tool instead.");
        }
    }

    /// <summary>True when the alias matches a configured logical alias, ignoring case.</summary>
    private bool IsKnownAlias(string alias) =>
        _limits.ModelAliases.Any(a => string.Equals(a, alias, StringComparison.OrdinalIgnoreCase));

    /// <summary>Adds an error unless the text is present, within the size limit, valid JSON and a JSON object; returns whether it is a valid object.</summary>
    private bool CheckJsonObject(string? json, string field, List<string> errors)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            errors.Add($"{field} is required.");
            return false;
        }

        if (json.Length > _limits.MaxJsonLength)
        {
            errors.Add($"{field} must be at most {_limits.MaxJsonLength} characters.");
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 64 });
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                errors.Add($"{field} must be a JSON object.");
                return false;
            }

            return true;
        }
        catch (JsonException)
        {
            errors.Add($"{field} must be valid JSON.");
            return false;
        }
    }

    /// <summary>Throws one validation exception when any problems were collected.</summary>
    private static void Throw(List<string> errors)
    {
        if (errors.Count > 0)
        {
            throw new AgentCatalogValidationException(errors);
        }
    }
}
