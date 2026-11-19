// File: SqlServerConnectionTypeRegistration.cs
// The SQL Server (relational engine) registration with the connection wizard (build-connection-wizard part B, deliverable 4, control W40): type key sql-server, group Databases, icon key
// sql-server, engine Relational, provider SqlServer. It BRIDGES to the relational engine's own descriptor: the Details form fields (server, port, database, encryption, trust flag, read intent,
// cost guard) are the engine's (SqlServerConnectionEngineDescriptor.BuildDetailsFormSchema), wrapped with the wizard's name and description and the credential-scope picker; there is no secret
// field (the login is the vault's, picked by scope NAME). Test is a relational test job and Discover an introspection job: both are rows the Runner claims (ids only) and run from the execution
// zone with a vault-delivered login; the Platform API never connects (R40). The wizard shows the type only while the Relational engine is registered (RequiresRegisteredEngine): a Runner that
// composes the engine reports it into the connector catalog, and until then the card is "coming soon".
// BuildManifest turns the user's Discover ticks into the generated definition: the proposal manifest of a completed introspection, filtered to the ticked operation keys, with the database-login
// auth block. Before any tick (the Details step saves a Draft so Test can run) the manifest holds one fixed placeholder operation that approval refuses (see PendingDiscoveryKey).

using System.Text.Json;
using AgentPlatform.RelationalEngine.Application.Wizard;
using AgentPlatform.RelationalEngine.Domain;

namespace AgentPlatform.AgentCatalog.Application.Connectors.Wizard;

/// <summary>Registers the SQL Server connection type.</summary>
public sealed class SqlServerConnectionTypeRegistration : IConnectionTypeRegistration
{
    /// <summary>The type key of the SQL Server card.</summary>
    public const string TypeKey = "sql-server";

    /// <summary>The key of the placeholder operation an early Draft carries; a connection whose only operation is this one cannot be submitted (the user must tick at least one table or view).</summary>
    public const string PendingDiscoveryKey = "pending_discovery";

    /// <inheritdoc/>
    public ConnectionTypeDescriptor Descriptor { get; } = new(
        TypeKey, "SQL Server", ConnectionTypeCatalog.Databases, "sql-server", RelationalConstants.EngineType, RelationalConstants.SqlServerProvider,
        BuildForm(),
        new ConnectionTestBehavior("relationalTest", "The Runner connects once with the vault-held login, checks the database and reports in plain words whether the login can write (it should not)."),
        new[]
        {
            new ConnectionDiscoverOption("tables", "Tables and views", "The Runner lists the tables and views the login can read; tick the ones to offer as read-only tools."),
        });

    /// <inheritdoc/>
    public bool RequiresRegisteredEngine => true;

    /// <summary>Builds the Details form from the engine's own schema: name and description first, then the engine's fields (renamed for the wizard), then the credential scope picker.</summary>
    private static ConnectionFormSchema BuildForm()
    {
        var engine = SqlServerConnectionEngineDescriptor.BuildDetailsFormSchema();
        var fields = new List<ConnectionFormField>
        {
            new("name", "Name", "text", true, null, null, "A short name for this connection, unique in your tenant."),
            new("description", "Description", "text", false, null, null, "What this connection is for. It is read-only: tools can read, never write."),
        };
        fields.AddRange(engine.Fields.Select(f => new ConnectionFormField(f.Name == "encrypt" ? "encryptMode" : f.Name, f.Label, f.Type, f.Required, f.DefaultValue, f.Options, f.HelpText)));
        fields.Add(new ConnectionFormField("scope", "Database login", "credential-scope", false, null, null, "Pick a login by name (target type Relational). Its user name and password stay in the vault; the Runner leases them for each call."));

        var properties = new List<string>
        {
            "\"name\":{\"type\":\"string\",\"minLength\":1,\"maxLength\":200}",
            "\"description\":{\"type\":\"string\",\"maxLength\":2000}",
            "\"server\":{\"type\":\"string\",\"maxLength\":253}",
            "\"port\":{\"type\":\"integer\",\"minimum\":1,\"maximum\":65535}",
            "\"database\":{\"type\":\"string\",\"minLength\":1,\"maxLength\":128}",
            "\"encryptMode\":{\"type\":\"string\",\"enum\":[\"Mandatory\",\"Strict\",\"Optional\"]}",
            "\"trustServerCertificate\":{\"type\":\"boolean\"}",
            "\"readIntent\":{\"type\":\"boolean\"}",
            "\"costGuardMode\":{\"type\":\"string\",\"enum\":[\"Default\",\"Custom\",\"Off\"]}",
            "\"costGuardLimit\":{\"type\":\"integer\",\"minimum\":1,\"maximum\":10000}",
            "\"scope\":{\"type\":\"string\",\"maxLength\":40}",
        };
        var schema = "{\"type\":\"object\",\"additionalProperties\":false,\"required\":[\"name\",\"server\",\"port\",\"database\",\"encryptMode\"],\"properties\":{" + string.Join(",", properties) + "}}";
        return new ConnectionFormSchema(fields, schema);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Write the fixed manifest header (version 1, engine Relational, provider SqlServer, display name and description, the database-login auth block).
    /// 2. Operations: when a proposal and a selection are given, copy exactly the proposal's operations whose key is selected (the proposal is metadata the Runner wrote; the shared relational parser
    ///    validates the result afterwards); otherwise one fixed placeholder describeSchema operation so an early Draft is a valid manifest.
    /// </remarks>
    public string BuildManifest(ConnectionManifestInput input)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteNumber("manifestVersion", 1);
            writer.WriteString("engine", Descriptor.Engine);
            writer.WriteString("provider", Descriptor.Provider);
            writer.WriteString("version", "1.0.0");
            writer.WriteStartObject("display");
            writer.WriteString("name", input.DisplayName);
            writer.WriteString("description", input.Description ?? string.Empty);
            writer.WriteEndObject();
            writer.WriteStartObject("auth");
            writer.WriteString("type", "databaseLogin");
            writer.WriteStartObject("placement");
            writer.WriteString("in", "database-login");
            writer.WriteEndObject();
            writer.WriteEndObject();
            writer.WriteStartArray("operations");
            var written = 0;
            if (input.ProposedManifestJson is { } proposal && input.SelectedOperationKeys is { Count: > 0 } keys)
            {
                var wanted = new HashSet<string>(keys, StringComparer.Ordinal);
                using var document = JsonDocument.Parse(proposal);
                if (document.RootElement.TryGetProperty("operations", out var operations) && operations.ValueKind == JsonValueKind.Array)
                {
                    foreach (var operation in operations.EnumerateArray())
                    {
                        if (operation.ValueKind == JsonValueKind.Object && operation.TryGetProperty("key", out var key) && key.ValueKind == JsonValueKind.String && wanted.Contains(key.GetString()!))
                        {
                            operation.WriteTo(writer);
                            written++;
                        }
                    }
                }
            }

            if (written == 0)
            {
                writer.WriteStartObject();
                writer.WriteString("key", PendingDiscoveryKey);
                writer.WriteString("displayName", "Choose tables in Discover");
                writer.WriteString("description", "Placeholder until you choose tables and views; this connection cannot be submitted with it.");
                writer.WriteString("kind", RelationalConstants.DescribeSchemaKind);
                writer.WriteStartArray("objects");
                writer.WriteStartObject();
                writer.WriteString("schema", "dbo");
                writer.WriteString("name", "pending_discovery");
                writer.WriteEndObject();
                writer.WriteEndArray();
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return System.Text.Encoding.UTF8.GetString(stream.ToArray());
    }
}
