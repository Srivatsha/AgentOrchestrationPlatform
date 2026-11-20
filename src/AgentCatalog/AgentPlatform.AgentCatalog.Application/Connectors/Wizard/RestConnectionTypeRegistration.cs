// File: RestConnectionTypeRegistration.cs
// The REST API engine's registration with the connection wizard (build-connection-wizard deliverable 4): type key rest-api, group Services, icon key rest-api, the generic HttpApi
// engine. Details form: the connection name and description, the base URL, the credential picked BY SCOPE NAME (type credential-scope: a picker over the platform's scope catalogue,
// never a secret field), an optional test request path and the record cap. Test: a Runner job (reachability, or a credentialed GET of the test path when one is given). Discover:
// from a sample request, import a spec (file or by URL) or add manually. BuildManifest turns the operations the user ticked into the manifest of the generated definition, which the
// shared manifest validator then checks like any other manifest (read-only methods, path rules, secret rules).

using System.Text.Json;

namespace AgentPlatform.AgentCatalog.Application.Connectors.Wizard;

/// <summary>Registers the REST API connection type.</summary>
public sealed class RestConnectionTypeRegistration : IConnectionTypeRegistration
{
    /// <summary>The type key of the REST card.</summary>
    public const string TypeKey = "rest-api";

    /// <inheritdoc/>
    public ConnectionTypeDescriptor Descriptor { get; } = new(
        TypeKey, "REST API", ConnectionTypeCatalog.Services, "rest-api", "HttpApi", "generic",
        BuildForm(),
        new ConnectionTestBehavior("testRequest", "The Runner sends one read-only request to the base URL (or to the test request path) and shows the status, the time and the shape of the answer."),
        new[]
        {
            new ConnectionDiscoverOption("sampleRequest", "From a sample request", "Paste a URL; the Runner calls it once and proposes the operation."),
            new ConnectionDiscoverOption("importSpec", "Import a spec", "Upload an OpenAPI or Postman file, or give a link to one."),
            new ConnectionDiscoverOption("manual", "Add manually", "Describe the operations yourself."),
        });

    /// <summary>The one operation of a connection saved before Discover chose any (a manifest needs at least one): a plain read of the base URL.</summary>
    private static readonly WizardOperation DefaultOperation = new("get_root", "Read the base URL", "General", "Reads the base URL of the API.", "GET", "/", string.Empty, null);

    /// <summary>Builds the REST Details form: name, description, base URL, credential scope, parameters and record cap, with the same fields as a closed JSON schema. It declares no secret field.</summary>
    private static ConnectionFormSchema BuildForm()
    {
        var fields = new List<ConnectionFormField>
        {
            new("name", "Name", "text", true, null, null, "A short name for this connection, unique in your tenant."),
            new("description", "Description", "text", false, null, null, "What this connection is for."),
            new("baseUrl", "Base URL", "url", true, null, null, "The API's address, for example https://api.example.com/v1. The credential is sent only to this address, and only after a second person approves the connection."),
            new("scope", "Credential", "credential-scope", false, null, null, "Pick a credential by name. Its secret stays in the vault; leave empty for an open API."),
            new("testPath", "Test request path", "text", false, null, null, "An optional read-only path under the base URL used by the Test step, for example /health."),
            new("maxRecords", "Records per call", "integer", false, "1000", null, "The most records one call returns (1 to 1,000)."),
        };
        const string schema = "{\"type\":\"object\",\"additionalProperties\":false,\"required\":[\"name\",\"baseUrl\"],\"properties\":{"
            + "\"name\":{\"type\":\"string\",\"minLength\":1,\"maxLength\":200},\"description\":{\"type\":\"string\",\"maxLength\":2000},"
            + "\"baseUrl\":{\"type\":\"string\",\"format\":\"uri\",\"maxLength\":2048},\"scope\":{\"type\":\"string\",\"maxLength\":40},"
            + "\"testPath\":{\"type\":\"string\",\"maxLength\":1024},\"maxRecords\":{\"type\":\"integer\",\"minimum\":1,\"maximum\":1000}}}";
        return new ConnectionFormSchema(fields, schema);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Write the fixed manifest header (version 1, engine HttpApi, generic provider, display name and description, the "http" icon).
    /// 2. Copy the auth block the user chose (or none) and a closed, empty connection-parameters schema.
    /// 3. Write each chosen operation (or, when none was chosen yet, one plain read of the base URL so an early Draft is a valid manifest) with its read-only method, path, records path and declared parameters; the validator checks everything afterwards.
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
            writer.WriteString("iconKey", "http");
            writer.WriteEndObject();
            writer.WritePropertyName("auth");
            if (input.Auth is { ValueKind: JsonValueKind.Object } auth)
            {
                auth.WriteTo(writer);
            }
            else
            {
                writer.WriteStartObject();
                writer.WriteString("type", "none");
                writer.WriteEndObject();
            }

            writer.WriteStartObject("connectionParameters");
            writer.WriteString("type", "object");
            writer.WriteStartObject("properties");
            writer.WriteEndObject();
            writer.WriteBoolean("additionalProperties", false);
            writer.WriteEndObject();
            writer.WriteStartArray("operations");
            foreach (var operation in input.Operations.Count > 0 ? input.Operations : new[] { DefaultOperation })
            {
                writer.WriteStartObject();
                writer.WriteString("key", operation.Key);
                writer.WriteString("displayName", operation.DisplayName);
                writer.WriteString("category", string.IsNullOrWhiteSpace(operation.Category) ? "General" : operation.Category);
                writer.WriteString("description", string.IsNullOrWhiteSpace(operation.Description) ? operation.DisplayName : operation.Description);
                writer.WriteStartObject("http");
                writer.WriteString("method", operation.Method);
                writer.WriteString("path", operation.Path);
                writer.WriteString("recordsPath", operation.RecordsPath ?? string.Empty);
                writer.WriteEndObject();
                if (operation.Parameters is { Count: > 0 })
                {
                    writer.WriteStartArray("parameters");
                    foreach (var parameter in operation.Parameters)
                    {
                        writer.WriteStartObject();
                        writer.WriteString("name", parameter.Name);
                        writer.WriteString("in", parameter.In);
                        writer.WriteString("type", parameter.Type);
                        writer.WriteBoolean("required", parameter.Required);
                        writer.WriteEndObject();
                    }

                    writer.WriteEndArray();
                }

                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return System.Text.Encoding.UTF8.GetString(stream.ToArray());
    }
}
