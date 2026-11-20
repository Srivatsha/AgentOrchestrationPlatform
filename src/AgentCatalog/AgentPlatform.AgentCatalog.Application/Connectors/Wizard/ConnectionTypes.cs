// File: ConnectionTypes.cs
// The ENGINE PLUG-IN CONTRACT of the connection wizard (build-connection-wizard deliverable 4, control W21): how a connector engine appears in the wizard WITHOUT any wizard code
// change. An engine registers one IConnectionTypeRegistration in the dependency container; its Descriptor names the type (key, display name, group, icon key), declares the Details
// FORM SCHEMA, the Test behaviour and the Discover options, and builds the manifest the wizard saves from the user's Discover choices. The wizard reads only descriptors:
//   * the form schema declares NO secret field (a credential is picked by scope NAME from the vault catalogue; ConnectionFormSchemaRule refuses a secret-like field name or a
//     field type that would take a secret, and the catalog validates every registration when it is built, so a bad schema stops the host rather than reaching a user);
//   * a type the wizard shows but no engine registered (SQL Server, PostgreSQL, Oracle, MongoDB, Amazon S3, Azure Blob, Upload file, REST API, MCP server are the fixed cards)
//     comes back as "coming soon" and cannot be chosen; a registration adds the form, test and discover details to its card, or a new card for a type that is not fixed.
// The REST engine registers here (RestConnectionTypeRegistration). The relational engine's descriptor (RelationalEngine.Application) is bridged to this contract in part B.
// Everything here is data and pure rules: a registration never opens a connection, and the Platform API never calls Test or Discover directly (it inserts job rows for the Runner).

using System.Text.Json;
using AgentPlatform.AgentCatalog.Domain.Rules;

namespace AgentPlatform.AgentCatalog.Application.Connectors.Wizard;

/// <summary>One field of a Details form.</summary>
/// <param name="Name">The details field name (camel case; matches a property of the wizard's save request).</param>
/// <param name="Label">Label text for the wizard.</param>
/// <param name="Type">text, url, integer, select, boolean or credential-scope (a picker over the scope catalogue; the value is a scope NAME, never a secret).</param>
/// <param name="Required">Whether the field must be supplied.</param>
/// <param name="DefaultValue">The default as text, or null.</param>
/// <param name="Options">The allowed values of a select, or null.</param>
/// <param name="HelpText">Plain help text.</param>
public sealed record ConnectionFormField(string Name, string Label, string Type, bool Required, string? DefaultValue, IReadOnlyList<string>? Options, string? HelpText);

/// <summary>The Details form of a connection type: ordered fields and the same fields as a closed JSON Schema.</summary>
/// <param name="Fields">The fields in display order.</param>
/// <param name="JsonSchema">The schema text (additionalProperties false).</param>
public sealed record ConnectionFormSchema(IReadOnlyList<ConnectionFormField> Fields, string JsonSchema);

/// <summary>One way a type discovers what a connection offers.</summary>
/// <param name="Key">A stable key: sampleRequest, importSpec, importUrl, manual (REST), or an engine's own (tables, tools, folders).</param>
/// <param name="Label">Label text.</param>
/// <param name="Description">One plain sentence.</param>
public sealed record ConnectionDiscoverOption(string Key, string Label, string Description);

/// <summary>What the Test step does for a type.</summary>
/// <param name="Kind">The kind of the test request a Runner job performs (reachability or testRequest for REST).</param>
/// <param name="Description">One plain sentence for the wizard.</param>
public sealed record ConnectionTestBehavior(string Kind, string Description);

/// <summary>What an engine declares about one connection type.</summary>
/// <param name="TypeKey">The stable type key, for example rest-api or sql-server.</param>
/// <param name="DisplayName">Name on the card.</param>
/// <param name="Group">Databases, Files and storage or Services.</param>
/// <param name="IconKey">A key of the Console's icon registry (one file maps keys to local SVGs).</param>
/// <param name="Engine">The connector engine type the generated definition uses (HttpApi).</param>
/// <param name="Provider">The provider (generic).</param>
/// <param name="FormSchema">The Details form; declares no secret field.</param>
/// <param name="Test">The Test behaviour.</param>
/// <param name="Discover">The Discover options.</param>
public sealed record ConnectionTypeDescriptor(
    string TypeKey, string DisplayName, string Group, string IconKey, string Engine, string Provider,
    ConnectionFormSchema FormSchema, ConnectionTestBehavior Test, IReadOnlyList<ConnectionDiscoverOption> Discover);

/// <summary>The Discover choices (and the connection facts) a type turns into the manifest of its generated definition.</summary>
/// <param name="DisplayName">The connection name (the definition's display name).</param>
/// <param name="Description">The description.</param>
/// <param name="Auth">The auth block of the manifest as a JSON object (type, placement), or null for none.</param>
/// <param name="Operations">The operations the user ticked in Discover.</param>
/// <param name="ProposedManifestJson">Relational: the proposal manifest of a completed introspection job (metadata the Runner wrote), or null.</param>
/// <param name="SelectedOperationKeys">Relational: the operation keys the user ticked in Discover, or null.</param>
/// <param name="Provider">The provider the details chose when a type serves more than one (Mailbox: imap or graph), or null for the type's own provider.</param>
public sealed record ConnectionManifestInput(
    string DisplayName, string? Description, JsonElement? Auth, IReadOnlyList<WizardOperation> Operations, string? ProposedManifestJson = null, IReadOnlyList<string>? SelectedOperationKeys = null,
    string? Provider = null);

/// <summary>One parameter of a wizard operation.</summary>
/// <param name="Name">The parameter name.</param>
/// <param name="In">path or query.</param>
/// <param name="Type">string, integer, number or boolean.</param>
/// <param name="Required">Whether it must be supplied.</param>
public sealed record WizardParameter(string Name, string In, string Type, bool Required);

/// <summary>One operation the user chose in Discover (REST): a read-only call under the base URL.</summary>
/// <param name="Key">The operation key (^[a-z][a-z0-9_]{1,63}$).</param>
/// <param name="DisplayName">Display name.</param>
/// <param name="Category">Category label, or null for General.</param>
/// <param name="Description">What it does.</param>
/// <param name="Method">GET or HEAD.</param>
/// <param name="Path">The path template, for example /vendors/{id}.</param>
/// <param name="RecordsPath">Where the records are in the response (empty for the document itself), or null.</param>
/// <param name="Parameters">The declared parameters.</param>
public sealed record WizardOperation(string Key, string DisplayName, string? Category, string? Description, string Method, string Path, string? RecordsPath, IReadOnlyList<WizardParameter>? Parameters);

/// <summary>A connection type an engine registers with the wizard (build-connection-wizard deliverable 4).</summary>
public interface IConnectionTypeRegistration
{
    /// <summary>The descriptor of the type.</summary>
    ConnectionTypeDescriptor Descriptor { get; }

    /// <summary>Builds the manifest JSON of the generated definition from the user's Discover choices (validated by the shared manifest validator afterwards).</summary>
    /// <param name="input">The connection facts and chosen operations.</param>
    /// <returns>The manifest text.</returns>
    string BuildManifest(ConnectionManifestInput input);

    /// <summary>True for a type whose engine runs in the execution zone and is reported into the connector catalog by a Runner: the wizard shows it as available only while that engine and provider are registered (the SQL Server card is "coming soon" until then).</summary>
    bool RequiresRegisteredEngine => false;
}

/// <summary>One card of the Type step, as the API returns it.</summary>
/// <param name="TypeKey">The type key.</param>
/// <param name="DisplayName">Name on the card.</param>
/// <param name="Group">Databases, Files and storage or Services.</param>
/// <param name="IconKey">Icon registry key.</param>
/// <param name="Status">available or comingSoon (a comingSoon card cannot be chosen).</param>
/// <param name="Engine">The engine type, or null for coming soon.</param>
/// <param name="Provider">The provider, or null for coming soon.</param>
/// <param name="FormSchema">The Details form, or null for coming soon.</param>
/// <param name="Test">The Test behaviour, or null for coming soon.</param>
/// <param name="Discover">The Discover options (empty for coming soon).</param>
public sealed record ConnectionTypeCard(
    string TypeKey, string DisplayName, string Group, string IconKey, string Status, string? Engine, string? Provider,
    ConnectionFormSchema? FormSchema, ConnectionTestBehavior? Test, IReadOnlyList<ConnectionDiscoverOption> Discover);

/// <summary>Refuses a Details form that could take a secret (control W21; the C22 secret rules applied to a form).</summary>
public static class ConnectionFormSchemaRule
{
    private static readonly HashSet<string> AllowedTypes = new(StringComparer.Ordinal) { "text", "url", "integer", "select", "boolean", "credential-scope" };

    /// <summary>Lists the problems of a form schema: a field name the platform's secret rules flag, a field type that is not a plain one, a duplicate name, or a schema that is not a closed object.</summary>
    /// <param name="schema">The schema.</param>
    /// <returns>The problems (field names are masked when flagged); empty when the schema declares no secret field.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Each field: a name that SecretLikeContent flags as a property name, or a type outside the plain set, is a problem; names must be unique.
    /// 2. The JSON schema text must parse, be an object with additionalProperties false, and name no secret-like property at any depth.
    /// </remarks>
    public static IReadOnlyList<string> FindProblems(ConnectionFormSchema schema)
    {
        var problems = new List<string>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in schema.Fields)
        {
            var probe = "{" + JsonSerializer.Serialize(field.Name) + ":\"x\"}";
            if (SecretLikeContent.FindPaths(probe).Count > 0)
            {
                problems.Add("FIELD_NAME_SECRET_LIKE:" + SecretLikeContent.MaskSegment(field.Name, true));
            }

            if (!AllowedTypes.Contains(field.Type))
            {
                problems.Add("FIELD_TYPE_NOT_ALLOWED:" + field.Name);
            }

            if (!names.Add(field.Name))
            {
                problems.Add("FIELD_DUPLICATE:" + field.Name);
            }
        }

        try
        {
            using var document = JsonDocument.Parse(schema.JsonSchema);
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty("additionalProperties", out var closed) || closed.ValueKind != JsonValueKind.False)
            {
                problems.Add("SCHEMA_NOT_CLOSED");
            }

            foreach (var path in SecretLikeContent.FindPaths(schema.JsonSchema))
            {
                problems.Add("SCHEMA_SECRET_LIKE:" + path);
            }
        }
        catch (JsonException)
        {
            problems.Add("SCHEMA_NOT_JSON");
        }

        return problems;
    }
}

/// <summary>Merges the fixed cards of the Type step with the registrations the host composed.</summary>
public sealed class ConnectionTypeCatalog
{
    /// <summary>The Databases group name.</summary>
    public const string Databases = "Databases";

    /// <summary>The Files and storage group name.</summary>
    public const string FilesAndStorage = "Files and storage";

    /// <summary>The Services group name.</summary>
    public const string Services = "Services";

    /// <summary>The nine cards of the Type step that always show (key, name, group, icon key); a card without a registered engine is "coming soon".</summary>
    private static readonly (string Key, string Name, string Group, string Icon)[] FixedCards =
    {
        ("sql-server", "SQL Server", Databases, "sql-server"),
        ("postgresql", "PostgreSQL", Databases, "postgresql"),
        ("oracle", "Oracle", Databases, "oracle"),
        ("mongodb", "MongoDB", Databases, "mongodb"),
        ("amazon-s3", "Amazon S3", FilesAndStorage, "amazon-s3"),
        ("azure-blob", "Azure Blob", FilesAndStorage, "azure-blob"),
        ("upload-file", "Upload file", FilesAndStorage, "upload-file"),
        ("rest-api", "REST API", Services, "rest-api"),
        ("mcp", "MCP server", Services, "mcp"),
    };

    private readonly IReadOnlyDictionary<string, IConnectionTypeRegistration> _registrations;

    /// <summary>Creates the catalog and validates every registration.</summary>
    /// <param name="registrations">Every registration in the container.</param>
    /// <exception cref="InvalidOperationException">When two registrations share a key or a form schema declares a secret field (a host that composes such an engine must not start).</exception>
    /// <remarks>Steps: index by type key (a duplicate key is refused); run <see cref="ConnectionFormSchemaRule"/> over each schema and refuse the host on any problem.</remarks>
    public ConnectionTypeCatalog(IEnumerable<IConnectionTypeRegistration> registrations)
    {
        var map = new Dictionary<string, IConnectionTypeRegistration>(StringComparer.Ordinal);
        foreach (var registration in registrations)
        {
            var descriptor = registration.Descriptor;
            if (!map.TryAdd(descriptor.TypeKey, registration))
            {
                throw new InvalidOperationException("Two connection type registrations share the type key '" + descriptor.TypeKey + "'.");
            }

            var problems = ConnectionFormSchemaRule.FindProblems(descriptor.FormSchema);
            if (problems.Count > 0)
            {
                throw new InvalidOperationException("The connection type '" + descriptor.TypeKey + "' declares an unacceptable Details form: " + string.Join(", ", problems) + ".");
            }
        }

        _registrations = map;
    }

    /// <summary>Every registration (for tests and diagnostics).</summary>
    public IReadOnlyCollection<IConnectionTypeRegistration> Registrations => _registrations.Values.ToList();

    /// <summary>Lists the cards of the Type step: the fixed cards first (available when an engine registered the key), then registered types that are not fixed.</summary>
    /// <returns>The cards in display order.</returns>
    public IReadOnlyList<ConnectionTypeCard> List()
    {
        var cards = new List<ConnectionTypeCard>();
        foreach (var (key, name, group, icon) in FixedCards)
        {
            cards.Add(_registrations.TryGetValue(key, out var registration) ? Available(registration.Descriptor) : new ConnectionTypeCard(key, name, group, icon, "comingSoon", null, null, null, null, Array.Empty<ConnectionDiscoverOption>()));
        }

        foreach (var registration in _registrations.Values.Where(r => !FixedCards.Any(c => c.Key == r.Descriptor.TypeKey)).OrderBy(r => r.Descriptor.DisplayName, StringComparer.Ordinal))
        {
            cards.Add(Available(registration.Descriptor));
        }

        return cards;
    }

    /// <summary>Finds the registration of an AVAILABLE type.</summary>
    /// <param name="typeKey">The type key.</param>
    /// <returns>The registration, or null when the type is unknown or its engine is not registered (coming soon).</returns>
    public IConnectionTypeRegistration? Find(string? typeKey) => typeKey is not null && _registrations.TryGetValue(typeKey, out var registration) ? registration : null;

    /// <summary>Builds the card of an AVAILABLE type from its descriptor.</summary>
    private static ConnectionTypeCard Available(ConnectionTypeDescriptor d) =>
        new(d.TypeKey, d.DisplayName, d.Group, d.IconKey, "available", d.Engine, d.Provider, d.FormSchema, d.Test, d.Discover);
}

/// <summary>Display helpers of the connection list: the type key of a connection and the "target" text (never a secret, path, query or user name).</summary>
public static class ConnectionTypeKeys
{
    /// <summary>The type key for a definition's engine and provider.</summary>
    /// <param name="engine">The engine type (HttpApi, Relational).</param>
    /// <param name="provider">The provider (generic, SqlServer).</param>
    /// <returns>rest-api for HttpApi, sql-server for Relational with SqlServer, otherwise the engine name in lower case.</returns>
    public static string For(string engine, string provider) =>
        string.Equals(engine, "HttpApi", StringComparison.Ordinal) ? "rest-api"
        : string.Equals(engine, "Relational", StringComparison.Ordinal) && string.Equals(provider, "SqlServer", StringComparison.Ordinal) ? "sql-server"
        : engine.ToLowerInvariant();

    /// <summary>The host of a base URL for display: the lower-case host, with the port only when it is not the scheme's default.</summary>
    /// <param name="baseUrl">The base URL, or null.</param>
    /// <returns>The host text, or null when the text is not an absolute URL.</returns>
    /// <remarks>Steps: parse as an absolute URI; take the host (IPv6 in brackets) and add ":port" only when the URI's port is not the scheme default. The path, query and any user info are never read.</remarks>
    public static string? HostTarget(string? baseUrl)
    {
        if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri) || string.IsNullOrEmpty(uri.Host))
        {
            return null;
        }

        var host = uri.HostNameType == UriHostNameType.IPv6 ? "[" + uri.Host.Trim('[', ']') + "]" : uri.Host;
        return uri.IsDefaultPort ? host : host + ":" + uri.Port;
    }

    /// <summary>The display text of a database target: server[:port]/database (1433 is the SQL Server default and is omitted).</summary>
    /// <param name="server">The server name.</param>
    /// <param name="port">The port.</param>
    /// <param name="database">The database name.</param>
    /// <returns>The display text.</returns>
    public static string DatabaseTarget(string server, int port, string database) => (port == 1433 ? server : server + ":" + port) + "/" + database;
}
