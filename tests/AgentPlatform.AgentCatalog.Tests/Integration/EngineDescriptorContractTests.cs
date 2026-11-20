// File: EngineDescriptorContractTests.cs
// Control W21 of the connection wizard threat model: the engine PLUG-IN contract declares no secret field, and the type list behaves as the Type step needs it to.
//   * the C22 secret rules (SecretLikeContent over property names, plus the plain field-type set) pass for every registered form schema, and fail for a schema that declares a
//     password, an API key or a connection string (a "secret" field would put a secret into a form body);
//   * the host refuses to compose an engine whose schema declares a secret field (the catalog throws at construction), and a duplicate type key;
//   * the nine fixed cards come back in their groups with icon keys; only REST is available (form schema, test and discover declared); the others are "comingSoon" with no schema;
//   * a registration for a type that is not one of the fixed cards (a new engine) appears without any wizard change, and a coming-soon card becomes available when its engine registers.

using AgentPlatform.AgentCatalog.Application.Connectors.Wizard;
using Xunit;

namespace AgentPlatform.AgentCatalog.Tests.Integration;

/// <summary>The plug-in contract and the type list.</summary>
public sealed class EngineDescriptorContractTests
{
    private static ConnectionTypeCatalog Catalog(params IConnectionTypeRegistration[] registrations) => new(registrations);

    private sealed class FakeRegistration : IConnectionTypeRegistration
    {
        public FakeRegistration(string key, string name, string group, ConnectionFormSchema? form = null) =>
            Descriptor = new ConnectionTypeDescriptor(
                key, name, group, key, "HttpApi", "generic",
                form ?? new ConnectionFormSchema(new[] { new ConnectionFormField("server", "Server", "text", true, null, null, null) }, "{\"type\":\"object\",\"additionalProperties\":false,\"properties\":{\"server\":{\"type\":\"string\"}}}"),
                new ConnectionTestBehavior("reachability", "t"), Array.Empty<ConnectionDiscoverOption>());

        public ConnectionTypeDescriptor Descriptor { get; }

        public string BuildManifest(ConnectionManifestInput input) => "{}";
    }

    /// <summary>W21: every registered form schema declares no secret field (the C22 rule over property names and the plain field-type set).</summary>
    [Fact]
    public void FormSchemasDeclareNoSecretFields()
    {
        var catalog = Catalog(new RestConnectionTypeRegistration(), new MailboxConnectionTypeRegistration()); // build-email-intake EI-C01: the mailbox form too

        foreach (var registration in catalog.Registrations)
        {
            Assert.Empty(ConnectionFormSchemaRule.FindProblems(registration.Descriptor.FormSchema));
            Assert.All(registration.Descriptor.FormSchema.Fields, field => Assert.Contains(field.Type, new[] { "text", "url", "integer", "select", "boolean", "credential-scope" }));
        }
    }

    /// <summary>W21: a schema with a password, API key, token or connection string field is refused, and a host composing such an engine fails at start.</summary>
    [Theory]
    [InlineData("password")]
    [InlineData("apiKey")]
    [InlineData("connectionString")]
    [InlineData("clientSecret")]
    [InlineData("accessToken")]
    public void SecretField_IsRefused(string fieldName)
    {
        var form = new ConnectionFormSchema(
            new[] { new ConnectionFormField(fieldName, "Secret", "text", true, null, null, null) },
            "{\"type\":\"object\",\"additionalProperties\":false,\"properties\":{\"" + fieldName + "\":{\"type\":\"string\"}}}");

        Assert.NotEmpty(ConnectionFormSchemaRule.FindProblems(form));
        var ex = Assert.Throws<InvalidOperationException>(() => Catalog(new FakeRegistration("sql-server", "SQL Server", "Databases", form)));
        Assert.Contains("unacceptable Details form", ex.Message, StringComparison.Ordinal);
    }

    /// <summary>W21: a field of a type that could carry a secret (password, file) and an open schema are refused too.</summary>
    [Fact]
    public void PasswordFieldType_AndOpenSchema_AreRefused()
    {
        var typed = new ConnectionFormSchema(new[] { new ConnectionFormField("login", "Login", "password", true, null, null, null) }, "{\"type\":\"object\",\"additionalProperties\":false}");
        var open = new ConnectionFormSchema(new[] { new ConnectionFormField("server", "Server", "text", true, null, null, null) }, "{\"type\":\"object\"}");

        Assert.Contains(ConnectionFormSchemaRule.FindProblems(typed), p => p.StartsWith("FIELD_TYPE_NOT_ALLOWED", StringComparison.Ordinal));
        Assert.Contains("SCHEMA_NOT_CLOSED", ConnectionFormSchemaRule.FindProblems(open));
    }

    /// <summary>Two registrations with one type key are refused at composition.</summary>
    [Fact]
    public void DuplicateTypeKey_IsRefused() =>
        Assert.Throws<InvalidOperationException>(() => Catalog(new RestConnectionTypeRegistration(), new RestConnectionTypeRegistration()));

    /// <summary>The Type step: nine fixed cards in three groups with icon keys; only REST is available with its form, test and discover declaration; the others are coming soon and carry none.</summary>
    [Fact]
    public void TypeList_HasTheFixedCards_OnlyRestAvailable()
    {
        var cards = Catalog(new RestConnectionTypeRegistration()).List();

        Assert.Equal(
            new[] { "sql-server", "postgresql", "oracle", "mongodb", "amazon-s3", "azure-blob", "upload-file", "rest-api", "mcp" },
            cards.Select(c => c.TypeKey).ToArray());
        Assert.Equal(new[] { "Databases", "Databases", "Databases", "Databases", "Files and storage", "Files and storage", "Files and storage", "Services", "Services" }, cards.Select(c => c.Group).ToArray());
        Assert.All(cards, c => Assert.False(string.IsNullOrWhiteSpace(c.IconKey)));
        var rest = cards.Single(c => c.TypeKey == "rest-api");
        Assert.Equal(("available", "HttpApi", "generic", "rest-api"), (rest.Status, rest.Engine, rest.Provider, rest.IconKey));
        Assert.NotNull(rest.FormSchema);
        Assert.NotNull(rest.Test);
        Assert.Equal(new[] { "sampleRequest", "importSpec", "manual" }, rest.Discover.Select(d => d.Key).ToArray());
        Assert.Contains(rest.FormSchema!.Fields, f => f.Type == "credential-scope");
        foreach (var soon in cards.Where(c => c.TypeKey != "rest-api"))
        {
            Assert.Equal("comingSoon", soon.Status);
            Assert.Null(soon.FormSchema);
            Assert.Null(soon.Test);
            Assert.Empty(soon.Discover);
        }
    }

    /// <summary>A data engine plugs in WITHOUT a wizard change: its registration makes the fixed card available, and a type that is not a fixed card is appended.</summary>
    [Fact]
    public void ARegistration_AddsItsCard_WithoutWizardChanges()
    {
        var cards = Catalog(new RestConnectionTypeRegistration(), new FakeRegistration("sql-server", "SQL Server", "Databases"), new FakeRegistration("kafka", "Kafka", "Services")).List();

        Assert.Equal("available", cards.Single(c => c.TypeKey == "sql-server").Status);
        Assert.Equal("comingSoon", cards.Single(c => c.TypeKey == "postgresql").Status);
        Assert.Equal("kafka", cards[^1].TypeKey);
        Assert.Equal("available", cards[^1].Status);
    }
}
