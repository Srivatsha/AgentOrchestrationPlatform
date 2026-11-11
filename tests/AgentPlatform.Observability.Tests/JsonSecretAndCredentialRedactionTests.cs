// File: JsonSecretAndCredentialRedactionTests.cs
// Pins the shared redaction filter's handling of secrets inside JSON text (quote before the separator),
// JWTs, and "Basic <token>" credentials, plus the prose cases that must stay untouched. Run step details
// show connector bodies (JSON held in a string), so these shapes reach the filter as plain text.

using AgentPlatform.Observability.Application.Services;
using Xunit;

namespace AgentPlatform.Observability.Tests;

/// <summary>Tests for the quote-tolerant assignment, JWT and Basic patterns of <see cref="DefaultRedactionFilter"/>.</summary>
public sealed class JsonSecretAndCredentialRedactionTests
{
    /// <summary>A JSON-shaped key with a closing quote before the colon is redacted, with or without a space or opening quote.</summary>
    [Theory]
    [InlineData("{\"apiKey\":\"sk-abcdefgh12345\"}", "sk-abcdefgh12345")]
    [InlineData("{\"password\": \"hunter2hunter2\"}", "hunter2hunter2")]
    [InlineData("{'token' : 'abcdefgh12345678'}", "abcdefgh12345678")]
    [InlineData("{\"client_secret\":\"s3cr3t-value-99\"", "s3cr3t-value-99")]
    public void Redact_QuotedKeyAssignment_ReplacesValue(string input, string secret)
    {
        var result = new DefaultRedactionFilter().Redact(input);

        Assert.DoesNotContain(secret, result);
        Assert.Contains("[REDACTED_SECRET]", result);
    }

    /// <summary>A JWT is replaced wherever it appears.</summary>
    [Fact]
    public void Redact_Jwt_IsReplaced()
    {
        const string jwt = "eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxMjM0NTY3ODkwIn0.dozjgNryP4J3jVmNHl0w5N_XgL0n3I9PlFUP0THsR8U";

        var result = new DefaultRedactionFilter().Redact("got " + jwt + " back; also " + jwt.Substring(0, jwt.LastIndexOf('.') + 1));

        Assert.DoesNotContain("eyJ", result);
    }

    /// <summary>"Basic &lt;base64&gt;" is replaced; ordinary "basic ..." prose is not.</summary>
    [Theory]
    [InlineData("Authorization: Basic dXNlcjpwYXNzd29yZA==", "dXNlcjpwYXNzd29yZA")]
    [InlineData("basic QWxhZGRpbjpvcGVuIHNlc2FtZQ", "QWxhZGRpbjpvcGVuIHNlc2FtZQ")]
    public void Redact_BasicCredential_IsReplaced(string input, string secret)
    {
        var result = new DefaultRedactionFilter().Redact(input);

        Assert.DoesNotContain(secret, result);
        Assert.Contains("[REDACTED_SECRET]", result);
    }

    /// <summary>Prose containing the trigger words without a credential is unchanged.</summary>
    [Theory]
    [InlineData("a basic understanding of the process")]
    [InlineData("Basic authentication is enabled")]
    [InlineData("the password policy and token budget were reviewed")]
    [InlineData("eyJ is just a prefix")]
    public void Redact_Prose_IsUnchanged(string input) =>
        Assert.Equal(input, new DefaultRedactionFilter().Redact(input));

    /// <summary>A long, pathological input finishes quickly (no catastrophic backtracking).</summary>
    [Fact]
    public void Redact_PathologicalInput_FinishesQuickly()
    {
        var input = new string('a', 200_000) + "\"\"\"\"" + new string(' ', 50_000) + "eyJ" + new string('A', 100_000) + " basic " + new string('A', 100_000);
        var watch = System.Diagnostics.Stopwatch.StartNew();

        new DefaultRedactionFilter().Redact(input);

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), watch.Elapsed.ToString());
    }
}
