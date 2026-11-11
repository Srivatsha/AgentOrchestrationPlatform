// File: BearerTokenRedactionTests.cs
// Pins the "Bearer <token>" case of the shared redaction filter. The filter's secret-assignment pattern
// needs a ':' or '=' after the word, so an Authorization header value ("Bearer eyJ...") with only a space
// used to pass through unredacted - and per-step HTTP payloads in the run step details are where that shows up.

using AgentPlatform.Observability.Application.Services;
using Xunit;

namespace AgentPlatform.Observability.Tests;

/// <summary>Tests for the Bearer token pattern of <see cref="DefaultRedactionFilter"/>.</summary>
public sealed class BearerTokenRedactionTests
{
    /// <summary>A Bearer token separated by a space is replaced, whatever its characters or the case of the word.</summary>
    [Theory]
    [InlineData("Authorization: Bearer abcdefgh12345678", "abcdefgh12345678")]
    [InlineData("bearer sk-live-9999-abcd", "sk-live-9999-abcd")]
    [InlineData("BEARER   eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxMjM0NTY3ODkwIn0.dozjgNryP4J3jVmNHl0w5N_XgL0n3I9PlFUP0THsR8U", "eyJhbGciOiJIUzI1NiJ9")]
    [InlineData("Authorization: Bearer YWJjZGVmZ2hpamtsbW5vcA==", "YWJjZGVmZ2hpamtsbW5vcA")]
    [InlineData("curl -H 'Authorization: Bearer abc/def+ghi~jkl.mno'", "abc/def+ghi~jkl.mno")]
    public void Redact_BearerWithSpace_ReplacesTheToken(string input, string secretFragment)
    {
        var result = new DefaultRedactionFilter().Redact(input);

        Assert.DoesNotContain(secretFragment, result);
        Assert.Contains("[REDACTED_SECRET]", result);
        Assert.Contains("earer", result, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The older "Bearer: token" form still works, and redacting twice changes nothing more.</summary>
    [Fact]
    public void Redact_ColonFormStillRedacted_AndFilterIsIdempotent()
    {
        var filter = new DefaultRedactionFilter();

        var colon = filter.Redact("Bearer: abcdefgh12345678");
        var spaced = filter.Redact("Bearer abcdefgh12345678");

        Assert.DoesNotContain("abcdefgh12345678", colon);
        Assert.Equal(spaced, filter.Redact(spaced));
        Assert.Equal(colon, filter.Redact(colon));
    }

    /// <summary>Ordinary text that merely contains the word, or a short word after it, is left alone.</summary>
    [Theory]
    [InlineData("the bearer of bad news")]
    [InlineData("Bearer of")]
    [InlineData("no credentials here")]
    public void Redact_ProseWithoutALongToken_IsUnchanged(string input)
    {
        Assert.Equal(input, new DefaultRedactionFilter().Redact(input));
    }
}
