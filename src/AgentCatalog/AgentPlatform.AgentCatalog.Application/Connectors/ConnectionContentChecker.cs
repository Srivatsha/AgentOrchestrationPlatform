// File: ConnectionContentChecker.cs
// The pure rules of a connection REVISION's content (build-connector-framework C21, C22, C23, C34), shared by the legacy ConnectionService and the connection wizard
// (build-connection-wizard) so both refuse exactly the same content: the base URL (scheme, port, and the fixed protections: no metadata or link-local literal, no platform endpoint, loopback only in Development), the parameters against the definition's
// connection-parameters schema, the credential pair and scope name shape and catalog membership, and the record cap. No I/O: the caller reads whether the scope pair is on the
// platform catalog. Every problem has a stable code and a masked path; none echoes a submitted value.
// A Mailbox revision (build-email-intake) is checked like a Relational one: no base URL and no parameters (its server, port and security are typed details, checked
// by MailboxDetailsChecker), and its credential target type is Mailbox.

using System.Text.Json;
using AgentPlatform.AgentCatalog.Domain.Exceptions;
using AgentPlatform.AgentCatalog.Domain.Rules;
using AgentPlatform.AgentToolkit.Application.Manifests;

namespace AgentPlatform.AgentCatalog.Application.Connectors;

/// <summary>Checks revision content against C21, C22, C23 and C34.</summary>
public sealed class ConnectionContentChecker
{
    private readonly BaseUrlPolicy _baseUrlPolicy;

    /// <summary>Creates the checker.</summary>
    /// <param name="baseUrlPolicy">The platform's base URL policy (C21).</param>
    public ConnectionContentChecker(BaseUrlPolicy baseUrlPolicy) => _baseUrlPolicy = baseUrlPolicy;

    /// <summary>Checks revision content without any I/O.</summary>
    /// <param name="manifestJson">The definition version whose connection-parameters schema applies.</param>
    /// <param name="content">The content.</param>
    /// <param name="scopeAllowed">Whether the credential pair is on the platform list (read by the caller).</param>
    /// <param name="engine">The definition's engine: HttpApi (default), Relational, Mailbox or Browser (a Browser manifest is also recognised from its own engine field). A Relational or Mailbox revision has no base URL or parameters to check (its details are checked by RelationalDetailsChecker or MailboxDetailsChecker) and its credential target type is its engine's (Relational or Mailbox).</param>
    /// <returns>The problems, empty when valid.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Base URL rule (C21).
    /// 2. Parameters: size cap, then the parameter evaluator against the manifest's schema (C22, C9).
    ///    A Browser revision also runs the Browser rules over its host list and booleans (BE-C32), which the generic evaluator does not walk.
    /// 3. Credential pair: both or neither; the target type is the engine's (HttpApi, Relational, Mailbox or Browser); the scope name has the allowed shape and is on the platform list (C23).
    /// 4. Record cap from 1 to 1,000 (C34).
    /// </remarks>
    public List<ValidationDetail> Check(string manifestJson, ConnectionRevisionContent content, bool scopeAllowed, string engine = "HttpApi")
    {
        var details = new List<ValidationDetail>();
        var mailbox = string.Equals(engine, "Mailbox", StringComparison.Ordinal);
        var relational = mailbox || string.Equals(engine, "Relational", StringComparison.Ordinal);
        var isBrowser = !relational && (string.Equals(engine, BrowserDefinitionRules.EngineType, StringComparison.Ordinal)
            || string.Equals(ReadEngine(manifestJson), BrowserDefinitionRules.EngineType, StringComparison.Ordinal));
        if (!relational && BaseUrlRule.Check(content.BaseUrl ?? string.Empty, _baseUrlPolicy) is { } urlProblem)
        {
            details.Add(new ValidationDetail(urlProblem.Code, "$.baseUrl", urlProblem.Message));
        }

        var parameters = string.IsNullOrWhiteSpace(content.ParametersJson) ? "{}" : content.ParametersJson;
        if (relational)
        {
            // A relational revision carries no connection parameters; its server, port and database are the typed details.
            if (!string.Equals(parameters.Trim(), "{}", StringComparison.Ordinal))
            {
                details.Add(new ValidationDetail("PARAMETERS_NOT_ALLOWED", "$.parameters", "A relational connection has no connection parameters."));
            }
        }
        else if (parameters.Length > 100_000)
        {
            details.Add(new ValidationDetail("PARAMETERS_TOO_LARGE", "$.parameters", "The parameters must be at most 100 K characters."));
        }
        else
        {
            var schema = ReadParametersSchema(manifestJson);
            details.AddRange(ConnectionParameterEvaluator.Validate(schema, parameters).Select(e => new ValidationDetail(e.Code, "$.parameters" + e.Path[1..], e.Message)));
            if (isBrowser)
            {
                // The generic evaluator does not walk array items; the Browser rules check the host list and the booleans (BE-C32).
                details.AddRange(BrowserDefinitionRules.ValidateParameters(parameters).Select(e => new ValidationDetail(e.Code, e.Path, e.Message)));
            }
        }

        var hasTarget = !string.IsNullOrWhiteSpace(content.CredentialTargetType);
        var hasScope = !string.IsNullOrWhiteSpace(content.CredentialScopeName);
        if (hasTarget != hasScope)
        {
            details.Add(new ValidationDetail("CREDENTIAL_PAIR", "$.credentialScopeName", "The credential target type and scope name must both be set or both be omitted."));
        }
        else if (hasTarget)
        {
            var expectedTarget = mailbox ? "Mailbox" : relational ? "Relational" : isBrowser ? BrowserDefinitionRules.CredentialTargetType : CredentialPointerRule.HttpApiTargetType;
            if (!string.Equals(content.CredentialTargetType!.Trim(), expectedTarget, StringComparison.Ordinal))
            {
                details.Add(new ValidationDetail("CREDENTIAL_TARGET_INVALID", "$.credentialTargetType", $"The credential target type must be the one of the definition's engine ({expectedTarget})."));
            }

            if (!CredentialPointerRule.IsValidScopeName(content.CredentialScopeName!.Trim()))
            {
                details.Add(new ValidationDetail("CREDENTIAL_SCOPE_INVALID", "$.credentialScopeName", CredentialScopeNameRule.Description));
            }
            else if (!scopeAllowed)
            {
                details.Add(new ValidationDetail("CREDENTIAL_SCOPE_NOT_ALLOWED", "$.credentialScopeName", "That credential scope is not on this platform's allowed list."));
            }
        }

        if (content.MaxRecordsPerCall is { } cap && cap is < 1 or > ConnectorLimits.MaxRecordsPerCall)
        {
            details.Add(new ValidationDetail("MAX_RECORDS_INVALID", "$.maxRecordsPerCall", "maxRecordsPerCall must be from 1 to 1,000."));
        }

        return details;
    }

    /// <summary>Reads the engine name out of a stored manifest (empty when it has none).</summary>
    /// <param name="manifestJson">The manifest text.</param>
    /// <returns>The engine name, or empty.</returns>
    public static string ReadEngine(string manifestJson)
    {
        using var document = JsonDocument.Parse(manifestJson);
        return document.RootElement.TryGetProperty("engine", out var engine) && engine.ValueKind == JsonValueKind.String ? engine.GetString() ?? string.Empty : string.Empty;
    }

    /// <summary>Reads the connection-parameters schema out of a stored manifest (a closed empty object when it declares none).</summary>
    /// <param name="manifestJson">The manifest text.</param>
    /// <returns>The schema text.</returns>
    public static string ReadParametersSchema(string manifestJson)
    {
        using var document = JsonDocument.Parse(manifestJson);
        return document.RootElement.TryGetProperty("connectionParameters", out var schema) && schema.ValueKind == JsonValueKind.Object
            ? schema.GetRawText()
            : "{\"type\":\"object\",\"additionalProperties\":false}";
    }
}
