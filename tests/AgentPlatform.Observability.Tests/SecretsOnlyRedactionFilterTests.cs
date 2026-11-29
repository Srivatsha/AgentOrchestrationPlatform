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
    [InlineData("connect to https://svc:S3cretPw@db.example.com/orders", "S3cretPw")]
    [InlineData("Authorization: Basic dXNlcjpwYXNzd29yZDEyMw==", "dXNlcjpwYXNzd29yZDEyMw")]
    [InlineData("aws key AKIAABCDEFGHIJKLMNOP here", "AKIAABCDEFGHIJKLMNOP")]
    [InlineData("gh ghp_abcdefghijklmnopqrstuvwxyz0123 here", "ghp_abcdefghijklmnopqrstuvwxyz0123")]
    [InlineData("slack xoxb-1234567890-abcdefghij here", "xoxb-1234567890-abcdefghij")]
    public void Secrets_AreStillMasked(string text, string secretFragment)
    {
        var result = new SecretsOnlyRedactionFilter().Redact(text);
        Assert.DoesNotContain(secretFragment, result, StringComparison.Ordinal);
        Assert.Contains("[REDACTED_SECRET]", result, StringComparison.Ordinal);
    }

    /// <summary>A 16-digit card-like number is masked while an email next to it is kept; the URL user part stays readable.</summary>
    /// <remarks>Steps: run text with a card number, an email and a URL password; assert each outcome.</remarks>
    [Fact]
    public void CardNumber_IsMasked_EmailKept_UrlUserKept()
    {
        var result = new SecretsOnlyRedactionFilter().Redact("card 4111 1111 1111 1111 for ann.lee@example.com via https://svc:S3cretPw@db.example.com");
        Assert.DoesNotContain("4111", result, StringComparison.Ordinal);
        Assert.Contains("[REDACTED_NUMBER]", result, StringComparison.Ordinal);
        Assert.Contains("ann.lee@example.com", result, StringComparison.Ordinal);
        Assert.Contains("https://svc:[REDACTED_SECRET]@db.example.com", result, StringComparison.Ordinal);
    }

    /// <summary>The full filter also masks a URL password, and does not read it as an email.</summary>
    /// <remarks>Steps: run the full filter over a URL with a password; assert the password is gone and the placeholder is the secret one.</remarks>
    [Fact]
    public void FullFilter_MasksUrlPassword()
    {
        var result = new DefaultRedactionFilter().Redact("https://svc:S3cretPw@db.example.com");
        Assert.Equal("https://svc:[REDACTED_SECRET]@db.example.com", result);
    }

    /// <summary>URL passwords are masked whole for other schemes, an empty user, and passwords holding '@' or '/'; a later '@' in the query over-masks.</summary>
    /// <remarks>Steps: run both filters over each URL; assert the exact output and that no password text survives.</remarks>
    [Theory]
    [InlineData("ftp://user:pass@host", "ftp://user:[REDACTED_SECRET]@host", "pass")]
    [InlineData("https://svc:p@ss@db.example.com/x", "https://svc:[REDACTED_SECRET]@db.example.com/x", "p@ss")]
    [InlineData("https://svc:ab/cd9Z@db.example.com/x", "https://svc:[REDACTED_SECRET]@db.example.com/x", "ab/cd9Z")]
    [InlineData("redis://:pw0rd@cache.example.com:6379", "redis://:[REDACTED_SECRET]@cache.example.com:6379", "pw0rd")]
    [InlineData("https://svc:S3cretPw@db.example.com/p?email=a@b.com", "https://svc:[REDACTED_SECRET]@b.com", "S3cretPw")]
    public void UrlPasswords_AreMaskedWhole(string text, string expected, string password)
    {
        var secretsOnly = new SecretsOnlyRedactionFilter().Redact(text);
        Assert.Equal(expected, secretsOnly);
        Assert.DoesNotContain(password, secretsOnly, StringComparison.Ordinal);
        var full = new DefaultRedactionFilter().Redact(text);
        Assert.Equal(expected, full);
        Assert.DoesNotContain(password, full, StringComparison.Ordinal);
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
