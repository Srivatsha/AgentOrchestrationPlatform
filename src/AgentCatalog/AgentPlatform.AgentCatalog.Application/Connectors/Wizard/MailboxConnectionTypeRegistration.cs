// File: MailboxConnectionTypeRegistration.cs
// The Mailbox connection type of the connection wizard (build-email-intake; threat model email-intake.md 5.2; control EI-C01): type key mailbox, group Services, icon key mailbox,
// engine Mailbox, providers imap (IMAP over TLS) and graph (Microsoft 365, off by default). The Details form declares NO secret field: the IMAP user name and password, or
// the Graph tenant id, client id and client secret, are VAULT material picked by credential scope name (target type Mailbox). There is no plaintext security option: only
// implicitTls (port 993) or startTls. The folder, processed action and filters belong to the INTAKE (api/v1/projects/{p}/intakes), not to the connection.
// Test (MailboxTest) and Discover (folders) are Runner jobs with ids only (POST api/v1/connections/{id}/mailbox-jobs); the Platform API never connects.
// The card is "coming soon" (RequiresRegisteredEngine) until a Runner with EmailIntake:Enabled reports the Mailbox engine in the connector catalog (its providers are the
// Available operations imap, and graph only with EmailIntake:Graph:Enabled; see MailboxConnectorCatalog in the Runner). The wizard's one-transaction save then builds
// the manifest below (no operations: a mailbox is read by an intake, never called as a tool), EngineManifestValidator checks it with the Mailbox rules, and the
// details are written with the Draft revision; the ONE approval (a second person) activates it.

using System.Text.Json;

namespace AgentPlatform.AgentCatalog.Application.Connectors.Wizard;

/// <summary>Registers the Mailbox connection type.</summary>
public sealed class MailboxConnectionTypeRegistration : IConnectionTypeRegistration
{
    /// <summary>The type key.</summary>
    public const string TypeKey = "mailbox";

    /// <summary>The engine name.</summary>
    public const string EngineType = "Mailbox";

    /// <inheritdoc/>
    public ConnectionTypeDescriptor Descriptor { get; } = new(
        TypeKey, "Mailbox (email)", ConnectionTypeCatalog.Services, "mailbox", EngineType, "imap",
        BuildForm(),
        new ConnectionTestBehavior("mailboxTest", "The Runner connects over TLS with the vault-held login, opens INBOX and reports whether the server accepts custom keywords and MOVE. No message is read."),
        new[]
        {
            new ConnectionDiscoverOption("folders", "Folders", "The Runner lists the mailbox folders (names only, at most 200) so you can pick the one to watch."),
        });

    /// <inheritdoc/>
    public bool RequiresRegisteredEngine => true;

    /// <summary>Builds the Details form: name, description, protocol, server, port, security, Graph mailbox address and the credential scope picker.</summary>
    private static ConnectionFormSchema BuildForm()
    {
        var fields = new List<ConnectionFormField>
        {
            new("name", "Name", "text", true, null, null, "A short name for this mailbox, unique in your tenant."),
            new("description", "Description", "text", false, null, null, "What this mailbox receives (for example supplier invoices)."),
            new("protocol", "Protocol", "select", true, "imap", new[] { "imap", "graph" }, "IMAP over TLS, or Microsoft 365 (Graph; available only when the operator enables it)."),
            new("server", "IMAP server", "text", false, null, null, "The IMAP server name (IMAP only). The mailbox login is sent only to this server, and only after a second person approves the connection."),
            new("port", "Port", "integer", false, "993", null, "993 for TLS from the first byte; 143 only with STARTTLS."),
            new("security", "Security", "select", false, "implicitTls", new[] { "implicitTls", "startTls" }, "TLS is always required; there is no plaintext option."),
            new("mailboxAddress", "Mailbox address", "text", false, null, null, "Microsoft 365 only: the one mailbox to read (an address, not a secret)."),
            new("scope", "Mailbox login", "credential-scope", true, null, null, "Pick a login by name (target type Mailbox). Its user name and password stay in the vault; the Runner leases them for each poll."),
        };
        var properties = new List<string>
        {
            "\"name\":{\"type\":\"string\",\"minLength\":1,\"maxLength\":200}",
            "\"description\":{\"type\":\"string\",\"maxLength\":2000}",
            "\"protocol\":{\"type\":\"string\",\"enum\":[\"imap\",\"graph\"]}",
            "\"server\":{\"type\":\"string\",\"maxLength\":253}",
            "\"port\":{\"type\":\"integer\",\"minimum\":1,\"maximum\":65535}",
            "\"security\":{\"type\":\"string\",\"enum\":[\"implicitTls\",\"startTls\"]}",
            "\"mailboxAddress\":{\"type\":\"string\",\"maxLength\":320}",
            "\"scope\":{\"type\":\"string\",\"maxLength\":40}",
        };
        var schema = "{\"type\":\"object\",\"additionalProperties\":false,\"required\":[\"name\",\"protocol\",\"scope\"],\"properties\":{" + string.Join(",", properties) + "}}";
        return new ConnectionFormSchema(fields, schema);
    }

    /// <inheritdoc/>
    /// <remarks>Steps: write the fixed manifest header (version 1, engine Mailbox, the provider the details chose (imap by default), display, auth type mailbox) with no operations: a mailbox is read by an intake, not called as a tool.</remarks>
    public string BuildManifest(ConnectionManifestInput input)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteNumber("manifestVersion", 1);
            writer.WriteString("engine", EngineType);
            writer.WriteString("provider", input.Provider ?? Descriptor.Provider);
            writer.WriteString("version", "1.0.0");
            writer.WriteStartObject("display");
            writer.WriteString("name", input.DisplayName);
            writer.WriteString("description", input.Description ?? string.Empty);
            writer.WriteEndObject();
            writer.WriteStartObject("auth");
            writer.WriteString("type", "mailbox");
            writer.WriteEndObject();
            writer.WriteStartArray("operations");
            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return System.Text.Encoding.UTF8.GetString(stream.ToArray());
    }
}
