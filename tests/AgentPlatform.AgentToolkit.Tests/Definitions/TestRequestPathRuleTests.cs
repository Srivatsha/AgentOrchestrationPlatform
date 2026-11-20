// File: TestRequestPathRuleTests.cs
// Control W11 of the connection wizard threat model, rule level (connection-wizard.md 5.3 step 3): the path of a credentialed test request is validated as hard as a request target.
// The HTTP-level proof (status codes, no row inserted, audit) is in the WebApiGateway suite (ConnectionTestRequestTests); this class pins the rule itself with valid and invalid
// shapes, so the Runner's second, authoritative check is the same code.

using AgentPlatform.AgentToolkit.Application.Definitions;
using Xunit;

namespace AgentPlatform.AgentToolkit.Tests.Definitions;

/// <summary>W11: the test request path rule.</summary>
public sealed class TestRequestPathRuleTests
{
    /// <summary>Plain paths, a trailing slash, the root and well-formed percent escapes and queries are accepted.</summary>
    /// <param name="path">The path.</param>
    [Theory]
    [InlineData("/")]
    [InlineData("/users")]
    [InlineData("/users/")]
    [InlineData("/users/42/orders")]
    [InlineData("/users/a%20b")]
    [InlineData("/v1/items?page=2&limit=10")]
    [InlineData("/search?q=hello%20world")]
    [InlineData("/a?x=1&y=2&z=3")]
    [InlineData("/health")]
    public void Valid(string path) => Assert.Null(TestRequestPathRule.Check(path));

    /// <summary>Every hostile or malformed shape is refused with the one code.</summary>
    /// <param name="path">The path.</param>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("users")]
    [InlineData("//evil.example.org/x")]
    [InlineData("/a/../b")]
    [InlineData("/a/./b")]
    [InlineData("/./")]
    [InlineData("/a//b")]
    [InlineData("/a/%2e%2e/b")]
    [InlineData("/a/%2E%2E/b")]
    [InlineData("/a/%252e%252e/b")]
    [InlineData("/a%2Fb")]
    [InlineData("/a%5Cb")]
    [InlineData("/a\\b")]
    [InlineData("/a@b")]
    [InlineData("/a#b")]
    [InlineData("/a b")]
    [InlineData("/a\tb")]
    [InlineData("/a\nb")]
    [InlineData("/a\u0000b")]
    [InlineData("/a%")]
    [InlineData("/a%2")]
    [InlineData("/a%zz")]
    [InlineData("/a?")]
    [InlineData("/a?=1")]
    [InlineData("/a?n m=1")]
    [InlineData("/a?x=%zz")]
    [InlineData("/a?x=1&&y=2")]
    [InlineData("/a?x=1&")]
    [InlineData("/a?" + "n" + "=1&n!=2")]
    public void Invalid(string? path) => Assert.Equal(TestRequestPathRule.InvalidCode, TestRequestPathRule.Check(path));

    /// <summary>Length limits: 1,024 characters in all, 20 query pairs, 256 characters per value, 64 per name.</summary>
    [Fact]
    public void Limits()
    {
        Assert.Null(TestRequestPathRule.Check("/" + new string('a', 1023)));
        Assert.NotNull(TestRequestPathRule.Check("/" + new string('a', 1024)));
        Assert.Null(TestRequestPathRule.Check("/a?" + string.Join('&', Enumerable.Range(0, 20).Select(i => "p" + i + "=1"))));
        Assert.NotNull(TestRequestPathRule.Check("/a?" + string.Join('&', Enumerable.Range(0, 21).Select(i => "p" + i + "=1"))));
        Assert.Null(TestRequestPathRule.Check("/a?p=" + new string('v', 256)));
        Assert.NotNull(TestRequestPathRule.Check("/a?p=" + new string('v', 257)));
        Assert.Null(TestRequestPathRule.Check("/a?" + new string('n', 64) + "=1"));
        Assert.NotNull(TestRequestPathRule.Check("/a?" + new string('n', 65) + "=1"));
    }

    /// <summary>Secret-like query names, secret-shaped values and secret-shaped path segments are refused; so is the name of the parameter the credential occupies (any letter case).</summary>
    [Fact]
    public void Secrets()
    {
        foreach (var name in new[] { "token", "api_key", "apikey", "api-key", "password", "pwd", "secret", "sig", "signature", "auth", "authorization", "access_token", "client_secret" })
        {
            Assert.NotNull(TestRequestPathRule.Check("/a?" + name + "=1"));
        }

        Assert.NotNull(TestRequestPathRule.Check("/a?q=eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxIn0.c2ln"));
        Assert.NotNull(TestRequestPathRule.Check("/a?q=Bearer%20abc123"));
        Assert.NotNull(TestRequestPathRule.Check("/a?q=AKIAIOSFODNN7EXAMPLE"));
        Assert.NotNull(TestRequestPathRule.Check("/eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxIn0.c2ln/x"));
        Assert.Null(TestRequestPathRule.Check("/a?page=2"));
        Assert.NotNull(TestRequestPathRule.Check("/a?sessionid=1", "sessionid"));
        Assert.NotNull(TestRequestPathRule.Check("/a?SessionId=1", "sessionid"));
        Assert.Null(TestRequestPathRule.Check("/a?page=1", "sessionid"));
    }

    /// <summary>Split returns the path and only the query NAMES (never a value), for display and logs.</summary>
    [Fact]
    public void Split_ReturnsNamesOnly()
    {
        var (path, names) = TestRequestPathRule.Split("/v1/items?page=2&limit=10&flag");
        Assert.Equal("/v1/items", path);
        Assert.Equal(new[] { "page", "limit", "flag" }, names);
        Assert.Empty(TestRequestPathRule.Split("/v1/items").QueryNames);
    }
}
