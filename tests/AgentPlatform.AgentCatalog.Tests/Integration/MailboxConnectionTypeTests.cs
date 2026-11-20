// File: MailboxConnectionTypeTests.cs
// Tests of the Mailbox connection type registration (build-email-intake; control EI-C01): no secret field, no plaintext security option, no user name field (the login
// is vault material), the card waits for the engine (coming soon), and the manifest declares no operations.

using System.Text.Json;
using AgentPlatform.AgentCatalog.Application.Connectors.Wizard;
using Xunit;

namespace AgentPlatform.AgentCatalog.Tests.Integration;

/// <summary>EI-C01.</summary>
public sealed class MailboxConnectionTypeTests
{
    /// <summary>EI-C01: security offers only implicitTls and startTls (no none/plain), and the schema enum matches.</summary>
    [Fact]
    public void NoPlaintextSecurityOption()
    {
        var descriptor = new MailboxConnectionTypeRegistration().Descriptor;
        var security = Assert.Single(descriptor.FormSchema.Fields, f => f.Name == "security");
        Assert.Equal(new[] { "implicitTls", "startTls" }, security.Options);
        using var schema = JsonDocument.Parse(descriptor.FormSchema.JsonSchema);
        var values = schema.RootElement.GetProperty("properties").GetProperty("security").GetProperty("enum").EnumerateArray().Select(e => e.GetString()).ToArray();
        Assert.Equal(new[] { "implicitTls", "startTls" }, values);
    }

    /// <summary>EI-C01: no secret-like field and no user name field; the credential is picked by scope name.</summary>
    [Fact]
    public void NoSecretOrUserNameField()
    {
        var descriptor = new MailboxConnectionTypeRegistration().Descriptor;
        Assert.Empty(ConnectionFormSchemaRule.FindProblems(descriptor.FormSchema));
        Assert.DoesNotContain(descriptor.FormSchema.Fields, f => f.Name.Contains("user", StringComparison.OrdinalIgnoreCase) || f.Name.Contains("password", StringComparison.OrdinalIgnoreCase) || f.Name.Contains("secret", StringComparison.OrdinalIgnoreCase));
        Assert.Equal("credential-scope", Assert.Single(descriptor.FormSchema.Fields, f => f.Name == "scope").Type);
    }

    /// <summary>The card waits for a registered Mailbox engine; the manifest has engine Mailbox and no operations.</summary>
    [Fact]
    public void ComingSoonUntilEngine_ManifestHasNoOperations()
    {
        var registration = new MailboxConnectionTypeRegistration();
        Assert.True(registration.RequiresRegisteredEngine);
        using var manifest = JsonDocument.Parse(registration.BuildManifest(new ConnectionManifestInput("AP inbox", null, null, Array.Empty<WizardOperation>())));
        Assert.Equal("Mailbox", manifest.RootElement.GetProperty("engine").GetString());
        Assert.Equal(0, manifest.RootElement.GetProperty("operations").GetArrayLength());
    }
}
