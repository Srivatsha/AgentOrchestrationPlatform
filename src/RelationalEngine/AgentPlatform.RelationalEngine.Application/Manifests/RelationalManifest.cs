// File: RelationalManifest.cs
// The parsed shape of a Relational connector definition manifest (engine "Relational", provider "SqlServer"). It EXTENDS the connector manifest idea
// additively without touching the HTTP manifest models or ConnectorManifestValidator: the shared HTTP validator stays exactly as it is, and a Relational
// definition is parsed and validated by RelationalManifestParser (same top-level shape: manifestVersion, engine, provider, version, display, auth,
// timeoutSeconds, operations). Each operation is one of three kinds:
//   approvedQuery  an author-written SQL template, typed parameters, declared result columns (R5, R7, R15);
//   readTable      a declared object, its declared columns (name, SQL type, sensitive flag), key columns for a stable order (R8, R9);
//   describeSchema the declared objects whose metadata may be described (R17).
// A manifest holds no secret and no connection detail: the server, port and database come from the connection revision's details, the login from
// IDatabaseLoginSource. Sensitive flags ride on parameters and columns (R24, R48).

using AgentPlatform.RelationalEngine.Application.Provider;

namespace AgentPlatform.RelationalEngine.Application.Manifests;

/// <summary>One validation problem: a stable code, a masked path and fixed text; never a submitted value.</summary>
/// <param name="Code">Stable code, for example ENGINE_NOT_AVAILABLE or QUERY_NOT_READ_ONLY.</param>
/// <param name="Path">JSON path such as $.operations[0].sql.</param>
/// <param name="Message">Fixed explanatory text.</param>
public sealed record RelationalManifestError(string Code, string Path, string Message);

/// <summary>A declared parameter of an approved query.</summary>
/// <param name="Name">Name matching ^[A-Za-z][A-Za-z0-9_]{0,63}$ (R5).</param>
/// <param name="Type">string, integer, number, boolean, date, date-time or uuid.</param>
/// <param name="Required">Whether the model must supply it.</param>
/// <param name="MaxLength">Declared maximum length of a string (1 to 4,000; default 4,000).</param>
/// <param name="Precision">Declared precision of a number bound as exact decimal.</param>
/// <param name="Scale">Declared scale of a number bound as exact decimal.</param>
/// <param name="Sensitive">True masks the value in step details (R48); it is never logged or recorded anyway (E7).</param>
public sealed record RelationalParameterSpec(string Name, string Type, bool Required, int? MaxLength, byte? Precision, byte? Scale, bool Sensitive);

/// <summary>One declared operation of a Relational definition.</summary>
/// <param name="Key">Operation key, unique, ^[a-z][a-z0-9_]{0,63}$.</param>
/// <param name="DisplayName">Display name.</param>
/// <param name="Description">Description (plain text; never from database text, R18).</param>
/// <param name="Kind">approvedQuery, readTable or describeSchema.</param>
/// <param name="Sql">The template of an approvedQuery, else null.</param>
/// <param name="Parameters">Declared parameters (approvedQuery).</param>
/// <param name="Columns">Declared result columns (approvedQuery) or table columns (readTable).</param>
/// <param name="Schema">The declared schema of a readTable.</param>
/// <param name="Object">The declared table or view of a readTable.</param>
/// <param name="Objects">The declared objects of a describeSchema.</param>
/// <param name="KeyColumns">Declared key columns of a readTable, used for a deterministic order.</param>
/// <param name="Limit">Optional per-operation record limit (1 to 1,000).</param>
/// <param name="TimeoutSeconds">Optional per-operation timeout (1 to 30).</param>
public sealed record RelationalOperationSpec(
    string Key, string DisplayName, string Description, string Kind, string? Sql, IReadOnlyList<RelationalParameterSpec> Parameters, IReadOnlyList<RelationalColumnDeclaration> Columns,
    string? Schema, string? Object, IReadOnlyList<DeclaredObject> Objects, IReadOnlyList<string> KeyColumns, int? Limit, int? TimeoutSeconds);

/// <summary>A validated Relational manifest.</summary>
/// <param name="Engine">Always "Relational".</param>
/// <param name="Provider">The provider, for example "SqlServer".</param>
/// <param name="Version">Free version label.</param>
/// <param name="DisplayName">Display name.</param>
/// <param name="Description">Description.</param>
/// <param name="TimeoutSeconds">Optional default timeout.</param>
/// <param name="Operations">The operations.</param>
public sealed record RelationalManifest(string Engine, string Provider, string Version, string DisplayName, string Description, int? TimeoutSeconds, IReadOnlyList<RelationalOperationSpec> Operations);

/// <summary>The parser's answer.</summary>
/// <param name="Errors">All problems found (never values).</param>
/// <param name="Manifest">The parsed manifest, or null when invalid.</param>
public sealed record RelationalManifestParseResult(IReadOnlyList<RelationalManifestError> Errors, RelationalManifest? Manifest)
{
    /// <summary>True when there are no errors.</summary>
    public bool IsValid => Errors.Count == 0 && Manifest is not null;
}
