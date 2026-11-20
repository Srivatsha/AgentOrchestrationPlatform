// File: EngineManifestValidator.cs
// The ONE manifest validation entry of the Platform API's connector authoring (build-connection-wizard part B, W38): it picks the validator by the definition's ENGINE.
//   * HttpApi (and any engine that is not Relational) goes to the shared ConnectorManifestValidator exactly as before;
//   * Relational goes to RelationalManifestParser with AllowListStatementValidator (R13) and the providers the platform has registered (C7), so a Relational definition is saved, imported and
//     published through the same routes and the wizard, with the relational rules (read-only approved queries, declared columns, system objects refused, no write template).
//   * Mailbox (build-email-intake) goes to the Mailbox rules: the fixed header (manifestVersion 1, engine Mailbox, a provider the Runner registered for Mailbox, a version,
//     display name and description, auth type mailbox) and an EMPTY operations array: a mailbox is read by an intake, never called as a tool, so no operation can be declared.
// All return one ManifestValidationResult-shaped list of errors with stable codes and masked paths (never a submitted value). This class is pure: the Platform API references only
// RelationalEngine.Application and Domain, never the SqlServer adapter or the SQL driver, so it can never connect to a customer database (R40).

using AgentPlatform.AgentToolkit.Application.Manifests;
using AgentPlatform.RelationalEngine.Application.Manifests;
using AgentPlatform.RelationalEngine.Application.Validation;
using AgentPlatform.RelationalEngine.Domain;

namespace AgentPlatform.AgentCatalog.Application.Connectors;

/// <summary>The errors of one validation, whichever validator produced them.</summary>
/// <param name="Errors">All problems found (empty when valid).</param>
public sealed record EngineManifestResult(IReadOnlyList<ManifestError> Errors)
{
    /// <summary>True when there are no errors.</summary>
    public bool IsValid => Errors.Count == 0;
}

/// <summary>Validates a manifest with the validator of its engine.</summary>
public sealed class EngineManifestValidator
{
    private readonly ConnectorManifestValidator _http;
    private readonly IReadOnlyStatementValidator _statements;

    /// <summary>Creates the validator.</summary>
    /// <param name="http">The shared HTTP manifest validator.</param>
    /// <param name="statements">The read-only statement validator used for approved queries (null uses the allow-list validator).</param>
    public EngineManifestValidator(ConnectorManifestValidator http, IReadOnlyStatementValidator? statements = null)
    {
        _http = http;
        _statements = statements ?? new AllowListStatementValidator();
    }

    /// <summary>Lets code that holds only the HTTP validator (older tests, other hosts) pass it where an engine validator is expected: the Relational branch then uses the allow-list validator.</summary>
    /// <param name="http">The HTTP validator.</param>
    public static implicit operator EngineManifestValidator(ConnectorManifestValidator http) => new(http);

    /// <summary>Validates a manifest.</summary>
    /// <param name="manifestJson">The manifest text.</param>
    /// <param name="engines">The engines and providers the platform has registered (C7).</param>
    /// <param name="definitionEngine">The definition's engine, when known: it selects the validator, and the manifest's own engine must equal it.</param>
    /// <param name="definitionProvider">The definition's provider, when known.</param>
    /// <returns>The errors found; error text never contains a submitted value.</returns>
    /// <remarks>
    /// Steps:
    /// 1. When the engine (the definition's, else the manifest's) is Mailbox: apply the Mailbox rules (<see cref="ValidateMailbox"/>).
    /// 2. When the definition's engine is Relational, or (no definition engine given) the manifest names engine Relational: parse with the relational rules and the registered providers; the manifest's engine and
    ///    provider must equal the definition's.
    /// 3. Otherwise delegate to the shared HTTP validator unchanged.
    /// </remarks>
    public EngineManifestResult Validate(string manifestJson, RegisteredEngines engines, string? definitionEngine = null, string? definitionProvider = null)
    {
        ArgumentNullException.ThrowIfNull(manifestJson);
        ArgumentNullException.ThrowIfNull(engines);
        if (string.Equals(definitionEngine ?? ManifestEngine(manifestJson), MailboxEngineType, StringComparison.Ordinal))
        {
            return new EngineManifestResult(ValidateMailbox(manifestJson, engines, definitionEngine, definitionProvider));
        }

        if (!IsRelational(manifestJson, definitionEngine))
        {
            return new EngineManifestResult(_http.Validate(manifestJson, engines, definitionEngine, definitionProvider).Errors);
        }

        var providers = engines.ProvidersByEngine.TryGetValue(RelationalConstants.EngineType, out var set) ? set : new HashSet<string>(StringComparer.Ordinal);
        var parsed = RelationalManifestParser.Parse(manifestJson, providers, _statements);
        var errors = parsed.Errors.Select(e => new ManifestError(e.Code, e.Path, e.Message)).ToList();
        if (parsed.Manifest is { } manifest)
        {
            if (definitionEngine is not null && !string.Equals(manifest.Engine, definitionEngine, StringComparison.Ordinal))
            {
                errors.Add(new ManifestError("ENGINE_MISMATCH", "$.engine", "The manifest's engine must equal the definition's engine."));
            }

            if (definitionProvider is not null && !string.Equals(manifest.Provider, definitionProvider, StringComparison.Ordinal))
            {
                errors.Add(new ManifestError("PROVIDER_MISMATCH", "$.provider", "The manifest's provider must equal the definition's provider."));
            }
        }

        return new EngineManifestResult(errors);
    }

    /// <summary>The Mailbox engine name (MailboxConnectionTypeRegistration.EngineType).</summary>
    public const string MailboxEngineType = "Mailbox";

    /// <summary>The members a Mailbox manifest may hold.</summary>
    private static readonly HashSet<string> MailboxMembers = new(StringComparer.Ordinal) { "manifestVersion", "engine", "provider", "version", "display", "auth", "operations" };

    /// <summary>Validates a Mailbox manifest.</summary>
    /// <param name="manifestJson">The manifest text.</param>
    /// <param name="engines">The registered engines; the Mailbox providers are the ones a Runner reported (imap; graph only when the Runner enables it).</param>
    /// <param name="definitionEngine">The definition's engine, or null.</param>
    /// <param name="definitionProvider">The definition's provider, or null.</param>
    /// <returns>The errors (fixed texts and paths; never a submitted value or member name).</returns>
    /// <remarks>
    /// Steps:
    /// 1. Parse (depth 16); not JSON or not an object is MANIFEST_NOT_JSON. A member outside the fixed set is UNKNOWN_PROPERTY.
    /// 2. manifestVersion must be 1; engine must be Mailbox and registered (ENGINE_NOT_AVAILABLE); provider must be registered for Mailbox (PROVIDER_NOT_AVAILABLE) and equal the
    ///    definition's (PROVIDER_MISMATCH); the engine must equal the definition's (ENGINE_MISMATCH).
    /// 3. version is major.minor.patch; display.name 1 to 200 characters; display.description at most 2,000.
    /// 4. auth must be exactly { type: mailbox } (AUTH_INVALID): the login is vault material picked by scope name, never a manifest member.
    /// 5. operations must be an empty array (OPERATIONS_NOT_ALLOWED).
    /// </remarks>
    private static List<ManifestError> ValidateMailbox(string manifestJson, RegisteredEngines engines, string? definitionEngine, string? definitionProvider)
    {
        var errors = new List<ManifestError>();
        System.Text.Json.JsonDocument document;
        try
        {
            document = System.Text.Json.JsonDocument.Parse(manifestJson, new System.Text.Json.JsonDocumentOptions { MaxDepth = 16 });
        }
        catch (System.Text.Json.JsonException)
        {
            errors.Add(new ManifestError("MANIFEST_NOT_JSON", "$", "The manifest is not valid JSON within a nesting depth of 16."));
            return errors;
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != System.Text.Json.JsonValueKind.Object)
            {
                errors.Add(new ManifestError("MANIFEST_NOT_JSON", "$", "The manifest must be a JSON object."));
                return errors;
            }

            if (root.EnumerateObject().Any(p => !MailboxMembers.Contains(p.Name)))
            {
                errors.Add(new ManifestError("UNKNOWN_PROPERTY", "$", "A Mailbox manifest holds only manifestVersion, engine, provider, version, display, auth and operations."));
            }

            if (!root.TryGetProperty("manifestVersion", out var manifestVersion) || manifestVersion.ValueKind != System.Text.Json.JsonValueKind.Number || !manifestVersion.TryGetInt32(out var number) || number != 1)
            {
                errors.Add(new ManifestError("MANIFEST_VERSION", "$.manifestVersion", "manifestVersion must be the number 1."));
            }

            var engine = StringMember(root, "engine");
            var provider = StringMember(root, "provider");
            if (!string.Equals(engine, MailboxEngineType, StringComparison.Ordinal) || !engines.ProvidersByEngine.ContainsKey(MailboxEngineType))
            {
                errors.Add(new ManifestError("ENGINE_NOT_AVAILABLE", "$.engine", "The Mailbox engine is not registered on this platform."));
            }
            else if (provider is null || !engines.IsProviderAvailable(MailboxEngineType, provider))
            {
                errors.Add(new ManifestError("PROVIDER_NOT_AVAILABLE", "$.provider", "The provider is not registered for the Mailbox engine."));
            }

            if (definitionEngine is not null && !string.Equals(engine, definitionEngine, StringComparison.Ordinal))
            {
                errors.Add(new ManifestError("ENGINE_MISMATCH", "$.engine", "The manifest's engine must equal the definition's engine."));
            }

            if (definitionProvider is not null && !string.Equals(provider, definitionProvider, StringComparison.Ordinal))
            {
                errors.Add(new ManifestError("PROVIDER_MISMATCH", "$.provider", "The manifest's provider must equal the definition's provider."));
            }

            if (StringMember(root, "version") is not { } version || !System.Text.RegularExpressions.Regex.IsMatch(version, @"^\d{1,9}\.\d{1,9}\.\d{1,9}$", System.Text.RegularExpressions.RegexOptions.None, TimeSpan.FromMilliseconds(100)))
            {
                errors.Add(new ManifestError("PROPERTY_INVALID", "$.version", "version must be major.minor.patch."));
            }

            if (!root.TryGetProperty("display", out var display) || display.ValueKind != System.Text.Json.JsonValueKind.Object
                || StringMember(display, "name") is not { Length: >= 1 and <= 200 }
                || (display.TryGetProperty("description", out var description) && (description.ValueKind != System.Text.Json.JsonValueKind.String || description.GetString()!.Length > 2000))
                || display.EnumerateObject().Any(p => p.Name is not ("name" or "description")))
            {
                errors.Add(new ManifestError("PROPERTY_INVALID", "$.display", "display needs a name of 1 to 200 characters and at most a description of up to 2,000."));
            }

            if (!root.TryGetProperty("auth", out var auth) || auth.ValueKind != System.Text.Json.JsonValueKind.Object
                || !string.Equals(StringMember(auth, "type"), "mailbox", StringComparison.Ordinal) || auth.EnumerateObject().Count() != 1)
            {
                errors.Add(new ManifestError("AUTH_INVALID", "$.auth", "auth must be exactly { \"type\": \"mailbox\" }: the login stays in the vault and is picked by credential scope name."));
            }

            if (!root.TryGetProperty("operations", out var operations) || operations.ValueKind != System.Text.Json.JsonValueKind.Array || operations.GetArrayLength() != 0)
            {
                errors.Add(new ManifestError("OPERATIONS_NOT_ALLOWED", "$.operations", "A Mailbox connection declares no operations (an empty array): it is read by an intake, never called as a tool."));
            }
        }

        return errors;
    }

    /// <summary>Reads a string member, or null when absent or not a string.</summary>
    private static string? StringMember(System.Text.Json.JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == System.Text.Json.JsonValueKind.String ? value.GetString() : null;

    /// <summary>The engine a manifest names, or null when it is not a JSON object with a string engine.</summary>
    private static string? ManifestEngine(string manifestJson)
    {
        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(manifestJson, new System.Text.Json.JsonDocumentOptions { MaxDepth = 64 });
            return document.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object ? StringMember(document.RootElement, "engine") : null;
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }

    /// <summary>Parses a Relational manifest into its operation model (the same parse and rules as <see cref="Validate"/>), for callers that need the declared operations (tool pinning).</summary>
    /// <param name="manifestJson">The manifest text.</param>
    /// <param name="engines">The engines and providers the platform has registered (C7).</param>
    /// <returns>The parsed manifest, or null when the manifest is not a Relational one or does not validate.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Return null for anything that is not a Relational manifest.
    /// 2. Parse with the registered providers and the statement validator; return the model only when there are no errors.
    /// </remarks>
    public RelationalManifest? ParseRelational(string manifestJson, RegisteredEngines engines)
    {
        ArgumentNullException.ThrowIfNull(manifestJson);
        ArgumentNullException.ThrowIfNull(engines);
        if (!IsRelationalManifest(manifestJson))
        {
            return null;
        }

        var providers = engines.ProvidersByEngine.TryGetValue(RelationalConstants.EngineType, out var set) ? set : new HashSet<string>(StringComparer.Ordinal);
        var parsed = RelationalManifestParser.Parse(manifestJson, providers, _statements);
        return parsed.IsValid ? parsed.Manifest : null;
    }

    /// <summary>Tells whether a manifest names engine Relational.</summary>
    /// <param name="manifestJson">The manifest text.</param>
    /// <returns>True when the manifest's "engine" is Relational.</returns>
    public static bool IsRelationalManifest(string manifestJson) => IsRelational(manifestJson, null);

    /// <summary>Decides whether a manifest is a Relational one.</summary>
    /// <param name="manifestJson">The manifest text.</param>
    /// <param name="definitionEngine">The definition's engine, or null.</param>
    /// <returns>True for a Relational definition, or for a manifest that names engine Relational when no definition engine was given.</returns>
    private static bool IsRelational(string manifestJson, string? definitionEngine)
    {
        if (definitionEngine is not null)
        {
            return string.Equals(definitionEngine, RelationalConstants.EngineType, StringComparison.Ordinal);
        }

        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(manifestJson, new System.Text.Json.JsonDocumentOptions { MaxDepth = 64 });
            return document.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object
                && document.RootElement.TryGetProperty("engine", out var engine)
                && engine.ValueKind == System.Text.Json.JsonValueKind.String
                && string.Equals(engine.GetString(), RelationalConstants.EngineType, StringComparison.Ordinal);
        }
        catch (System.Text.Json.JsonException)
        {
            return false;
        }
    }
}
