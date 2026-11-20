// File: EngineManifestValidator.cs
// The ONE manifest validation entry of the Platform API's connector authoring (build-connection-wizard part B, W38): it picks the validator by the definition's ENGINE.
//   * HttpApi (and any engine that is not Relational) goes to the shared ConnectorManifestValidator exactly as before;
//   * Relational goes to RelationalManifestParser with AllowListStatementValidator (R13) and the providers the platform has registered (C7), so a Relational definition is saved, imported and
//     published through the same routes and the wizard, with the relational rules (read-only approved queries, declared columns, system objects refused, no write template).
// Both return one ManifestValidationResult-shaped list of errors with stable codes and masked paths (never a submitted value). This class is pure: the Platform API references only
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
    /// 1. When the definition's engine is Relational, or (no definition engine given) the manifest names engine Relational: parse with the relational rules and the registered providers; the manifest's engine and
    ///    provider must equal the definition's.
    /// 2. Otherwise delegate to the shared HTTP validator unchanged.
    /// </remarks>
    public EngineManifestResult Validate(string manifestJson, RegisteredEngines engines, string? definitionEngine = null, string? definitionProvider = null)
    {
        ArgumentNullException.ThrowIfNull(manifestJson);
        ArgumentNullException.ThrowIfNull(engines);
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
