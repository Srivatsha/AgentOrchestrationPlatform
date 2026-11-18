// File: ImportContracts.cs
// The seam between the import service (Application) and the parsers (Infrastructure, which may use a YAML library): a parser turns
// OpenAPI 3 or Postman v2.1 text into a draft manifest plus a hint and a list of dropped operations (build-connector-framework, D12,
// C14, C15). A parser is offline by construction (it receives text, never a URL or a stream it could fetch from), bounded, and drops
// scripts, auth values, examples and hosts. It refuses with an ImportRefusedException carrying a stable code and fixed text.

namespace AgentPlatform.AgentToolkit.Application.Manifests;

/// <summary>An import file that is refused (too big, aliases, external references, not a supported format).</summary>
public sealed class ImportRefusedException : Exception
{
    /// <summary>The stable code, for example IMPORT_YAML_ALIASES_NOT_SUPPORTED.</summary>
    public string Code { get; }

    /// <summary>Creates the exception.</summary>
    /// <param name="code">The stable code.</param>
    /// <param name="message">Fixed text; never contains file content.</param>
    public ImportRefusedException(string code, string message) : base(message) => Code = code;
}

/// <summary>What a parser produced.</summary>
/// <param name="ManifestJson">A draft manifest (engine HttpApi, provider generic) to be validated by the shared validator.</param>
/// <param name="Title">The file's title, used as the default display name.</param>
/// <param name="ServerUrl">The first server URL or Postman base URL found, shown as a hint only, or null.</param>
/// <param name="AuthType">The auth scheme type found (values dropped), or null.</param>
/// <param name="Skipped">Operations not kept: (label, reason).</param>
/// <param name="Warnings">Other notes.</param>
public sealed record ImportConversion(
    string ManifestJson, string? Title, string? ServerUrl, string? AuthType, IReadOnlyList<(string Name, string Reason)> Skipped, IReadOnlyList<string> Warnings);

/// <summary>Converts import files to draft manifests. Offline and bounded.</summary>
public interface IConnectorImporter
{
    /// <summary>The largest accepted input in characters (2 MiB of text).</summary>
    public const int MaxContentCharacters = 2 * 1024 * 1024;

    /// <summary>Converts an OpenAPI 3 document (JSON or YAML).</summary>
    /// <param name="content">The document text.</param>
    /// <returns>The conversion.</returns>
    /// <exception cref="ImportRefusedException">When the file is unsafe or unsupported.</exception>
    ImportConversion FromOpenApi(string content);

    /// <summary>Converts a Postman collection v2.1 (JSON).</summary>
    /// <param name="content">The collection text.</param>
    /// <returns>The conversion.</returns>
    /// <exception cref="ImportRefusedException">When the file is unsafe or unsupported.</exception>
    ImportConversion FromPostman(string content);
}
