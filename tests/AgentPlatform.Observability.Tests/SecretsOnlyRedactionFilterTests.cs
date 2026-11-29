// File: SecretsOnlyRedactionFilterTests.cs
// Pins the secrets-only redaction filter used for queue item data (owner decision 2026-11-29): an email address (personal data) survives, while bearer tokens, JWTs, provider API keys,
// secret-named assignments and URL parameters are still masked, and the full filter still masks emails (logs, telemetry, prompts and run step details are unchanged).

using AgentPlatform.Observability.Application.Interfaces;
using AgentPlatform.Observability.Application.Services;
using Xunit;

namespace AgentPlatform.Observability.Tests;

/// <summary>Tests for <see cref="SecretsOnlyRedactionFilter"/>.</summary>
public sealed class SecretsOnlyRedactionFilterTests
{
    /// <summary>An email address is kept as written, alone or inside a sentence or JSON text.</summary>
    /// <remarks>Steps: run the filter over text holding emails; assert the text is unchanged.</remarks>
    [Theory]
    [InlineData("ann.lee@example.com")]
    [InlineData("Please write to ann.lee+ap@example.co.uk about INV-7.")]
    [InlineData("{\"email\":\"ann.lee@example.com\"}")]
    public void Emails_AreKept(string text) => Assert.Equal(text, new SecretsOnlyRedactionFilter().Redact(text));

    /// <summary>Secrets are still masked, even next to an email.</summary>
    /// <remarks>Steps: run the filter over text with a secret; assert the secret fragment is gone and the placeholder is present.</remarks>
    [Theory]
    [InlineData("Authorization: Bearer abcdefgh12345678", "abcdefgh12345678")]
    [InlineData("token=abcdefghijklmnop1234", "abcdefghijklmnop1234")]
    [InlineData("use sk-abcdefghijklmnopqrstuvwx now", "sk-abcdefghijklmnopqrstuvwx")]
    [InlineData("jwt eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxMjM0NTY3ODkwIn0.dozjgNryP4J3jVmNHl0w5N_XgL0n3I9PlFUP0THsR8U", "eyJhbGciOiJIUzI1NiJ9")]
    [InlineData("https://x.example/cb?access_token=s3cr3t&a=1", "s3cr3t")]
    [InlineData("mail ann.lee@example.com password: hunter2hunter2", "hunter2hunter2")]
    public void Secrets_AreStillMasked(string text, string secretFragment)
    {
        var result = new SecretsOnlyRedactionFilter().Redact(text);
        Assert.DoesNotContain(secretFragment, result, StringComparison.Ordinal);
        Assert.Contains("[REDACTED_SECRET]", result, StringComparison.Ordinal);
    }

    /// <summary>The full filter is unchanged: it still masks emails; null and empty pass through the secrets-only filter.</summary>
    /// <remarks>Steps: run both filters over an email; compare; run empty text.</remarks>
    [Fact]
    public void FullFilter_StillMasksEmails_AndEmptyPasses()
    {
        Assert.Equal("[REDACTED_EMAIL]", new DefaultRedactionFilter().Redact("ann.lee@example.com"));
        ISecretsOnlyRedactionFilter filter = new SecretsOnlyRedactionFilter();
        Assert.Equal(string.Empty, filter.Redact(string.Empty));
    }
}
