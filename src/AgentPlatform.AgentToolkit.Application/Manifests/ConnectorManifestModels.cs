// File: ConnectorManifestModels.cs
// The parsed shape of a connector definition manifest (build-connector-framework, D3) and the vocabulary the shared validator
// speaks: the limits it enforces (C13), the engines a host has registered (C7) and the errors it returns. Errors carry a stable
// code and a MASKED JSON path, never a submitted value. The same records are used by the Platform API (save, import, publish,
// tool pin) and, in part 2, by the Runner when it loads a manifest (C32).

namespace AgentPlatform.AgentToolkit.Application.Manifests;

/// <summary>The hard limits of C13 and the platform ceilings a manifest may only lower.</summary>
public static class ConnectorLimits
{
    /// <summary>Maximum manifest length in characters (the SQL CHECK allows 1,048,576 bytes).</summary>
    public const int MaxManifestCharacters = 524_288;

    /// <summary>Maximum operations in one manifest.</summary>
    public const int MaxOperations = 200;

    /// <summary>Maximum schema nesting depth.</summary>
    public const int MaxSchemaDepth = 16;

    /// <summary>Maximum properties of one schema object.</summary>
    public const int MaxSchemaProperties = 100;

    /// <summary>Maximum length of descriptions and display text.</summary>
    public const int MaxDescription = 2000;

    /// <summary>Maximum length of a regular expression pattern.</summary>
    public const int MaxPattern = 512;

    /// <summary>The hard cap of records one call may return (C34).</summary>
    public const int MaxRecordsPerCall = 1000;

    /// <summary>The platform maximum request timeout in seconds; a manifest may only lower it.</summary>
    public const int PlatformMaxTimeoutSeconds = 30;

    /// <summary>The platform request-rate ceiling per minute; a manifest may only lower it.</summary>
    public const int PlatformMaxRequestsPerMinute = 600;

    /// <summary>Maximum length of one path or query value declared by maxLength.</summary>
    public const int MaxParameterLength = 1024;

    /// <summary>The fixed list of icon keys (C16). No URL, SVG or data URI is ever accepted.</summary>
    public static readonly IReadOnlySet<string> IconKeys = new HashSet<string>(StringComparer.Ordinal)
    {
        "http", "api", "database", "file", "cloud", "mail", "chat", "calendar", "code", "generic",
    };
}

/// <summary>One validation problem: a stable code, a masked JSON path and fixed text. Never a submitted value.</summary>
/// <param name="Code">Stable machine-readable code, for example ENGINE_NOT_AVAILABLE.</param>
/// <param name="Path">Masked JSON path such as $.operations[0].path.</param>
/// <param name="Message">Fixed explanatory text.</param>
public sealed record ManifestError(string Code, string Path, string Message);

/// <summary>The engines and providers a host has registered (C7): the Runner's in-process registry, or what the Runner wrote to the catalog.</summary>
/// <param name="ProvidersByEngine">Provider names per engine type, compared ordinally.</param>
public sealed record RegisteredEngines(IReadOnlyDictionary<string, IReadOnlySet<string>> ProvidersByEngine)
{
    /// <summary>Today's registration: the HttpApi engine with the generic provider.</summary>
    public static RegisteredEngines HttpApiOnly { get; } = new(new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal)
    {
        ["HttpApi"] = new HashSet<string>(StringComparer.Ordinal) { "generic" },
    });

    /// <summary>True when the engine is registered.</summary>
    /// <param name="engine">The engine type.</param>
    /// <returns>True when registered.</returns>
    public bool IsEngineAvailable(string engine) => ProvidersByEngine.ContainsKey(engine);

    /// <summary>True when the provider is registered for the engine.</summary>
    /// <param name="engine">The engine type.</param>
    /// <param name="provider">The provider name.</param>
    /// <returns>True when registered.</returns>
    public bool IsProviderAvailable(string engine, string provider) =>
        ProvidersByEngine.TryGetValue(engine, out var providers) && providers.Contains(provider);
}

/// <summary>A declared operation parameter. Only path and query exist: no header or body location (C11, C30).</summary>
/// <param name="Name">The parameter name.</param>
/// <param name="In">"path" or "query".</param>
/// <param name="Type">string, integer, number or boolean.</param>
/// <param name="Required">Whether the model must supply it.</param>
/// <param name="Description">Optional help text.</param>
/// <param name="Enum">Optional allowed values as raw JSON tokens.</param>
/// <param name="MaxLength">Optional maximum string length (at most 1,024).</param>
/// <param name="Pattern">Optional NonBacktracking pattern.</param>
public sealed record ManifestParameter(string Name, string In, string Type, bool Required, string? Description, IReadOnlyList<string>? Enum, int? MaxLength, string? Pattern);

/// <summary>Declared paging of an operation (C33).</summary>
/// <param name="Type">cursor, offset or link.</param>
/// <param name="Parameter">The query parameter that carries the cursor or offset (null for link).</param>
/// <param name="NextPath">JSON pointer of the next cursor in the body (cursor only).</param>
public sealed record ManifestPaging(string Type, string? Parameter, string? NextPath);

/// <summary>One read-only operation of an HTTP definition.</summary>
/// <param name="Key">Operation key, unique in the manifest.</param>
/// <param name="DisplayName">Display name.</param>
/// <param name="Category">Category text.</param>
/// <param name="Description">Description, plain text.</param>
/// <param name="Method">GET or HEAD.</param>
/// <param name="Path">Path template.</param>
/// <param name="RecordsPath">RFC 6901 JSON pointer to the records (empty means the whole body).</param>
/// <param name="Parameters">Declared parameters.</param>
/// <param name="OutputSchemaJson">Optional output schema.</param>
/// <param name="Paging">Optional paging.</param>
/// <param name="TimeoutSeconds">Optional per-operation timeout.</param>
/// <param name="Limit">Optional per-operation record limit (at most 1,000).</param>
public sealed record ManifestOperation(
    string Key, string DisplayName, string Category, string Description, string Method, string Path, string RecordsPath,
    IReadOnlyList<ManifestParameter> Parameters, string? OutputSchemaJson, ManifestPaging? Paging, int? TimeoutSeconds, int? Limit);

/// <summary>The auth block: a type and where the credential goes, never a value (C9).</summary>
/// <param name="Type">none, apiKey, bearer, basic or oauth2ClientCredentials.</param>
/// <param name="PlacementIn">header or query (apiKey only).</param>
/// <param name="PlacementName">Header or query parameter name.</param>
/// <param name="CredentialScopeHint">Free text hint of the scope to choose; never a secret.</param>
public sealed record ManifestAuth(string Type, string? PlacementIn, string? PlacementName, string? CredentialScopeHint);

/// <summary>A fully validated manifest.</summary>
/// <param name="Engine">Engine type.</param>
/// <param name="Provider">Provider name.</param>
/// <param name="Version">Free version label.</param>
/// <param name="DisplayName">Display name.</param>
/// <param name="Description">Description.</param>
/// <param name="IconKey">Icon key from the fixed list.</param>
/// <param name="Auth">Auth block.</param>
/// <param name="ConnectionParametersSchemaJson">The connection parameters schema as JSON text.</param>
/// <param name="Headers">Static headers.</param>
/// <param name="RequestsPerMinute">Optional rate limit.</param>
/// <param name="TimeoutSeconds">Optional default timeout.</param>
/// <param name="Operations">Operations.</param>
public sealed record ConnectorManifest(
    string Engine, string Provider, string Version, string DisplayName, string Description, string IconKey, ManifestAuth Auth,
    string ConnectionParametersSchemaJson, IReadOnlyDictionary<string, string> Headers, int? RequestsPerMinute, int? TimeoutSeconds,
    IReadOnlyList<ManifestOperation> Operations);

/// <summary>The validator's answer: the errors, and the parsed manifest when there are none.</summary>
/// <param name="Errors">All problems found (never values).</param>
/// <param name="Manifest">The parsed manifest, or null when invalid.</param>
public sealed record ManifestValidationResult(IReadOnlyList<ManifestError> Errors, ConnectorManifest? Manifest)
{
    /// <summary>True when there are no errors.</summary>
    public bool IsValid => Errors.Count == 0 && Manifest is not null;
}
