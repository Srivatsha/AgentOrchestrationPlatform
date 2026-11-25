// File: CredentialHostNormalizerTests.cs
// Control W1 (threat model connection-wizard.md 5.1.2, kept by the owner decision of 2026-11-20): one normaliser for URLs and database or mailbox servers. Canonical forms are compared
// ordinally afterwards by the binding rule, so these tests pin every trick the threat model names: case, trailing dot, U-label vs A-label, IPv4 shorthand, IPv4-mapped IPv6, zone ids,
// default vs explicit port, userinfo, whitespace and invalid IDNA. A refusal is a stable reason code and never echoes the input. (List entries and wildcards no longer exist.)

using AgentPlatform.CredentialHosts.Domain;
using Xunit;

namespace AgentPlatform.CredentialHosts.Tests;

/// <summary>W1: host normalisation.</summary>
public sealed class CredentialHostNormalizerTests
{
    /// <summary>URLs and servers reduce to one canonical (name, port) form.</summary>
    /// <param name="input">The raw text (a URL when it starts with http, else a server).</param>
    /// <param name="port">The server port (ignored for a URL).</param>
    /// <param name="expectedName">The canonical name.</param>
    /// <param name="expectedPort">The canonical port.</param>
    [Theory]
    [InlineData("Example.COM.", 443, "example.com", 443)]
    [InlineData("example.com", 8443, "example.com", 8443)]
    [InlineData("bücher.example", 443, "xn--bcher-kva.example", 443)]
    [InlineData("BÜCHER.example", 9443, "xn--bcher-kva.example", 9443)]
    [InlineData("203.0.113.5", 443, "203.0.113.5", 443)]
    [InlineData("https://[::FFFF:203.0.113.5]/", 0, "203.0.113.5", 443)]
    [InlineData("https://API.Example.com/x", 0, "api.example.com", 443)]
    [InlineData("http://api.example.com/x", 0, "api.example.com", 80)]
    [InlineData("https://api.example.com:8443/x", 0, "api.example.com", 8443)]
    [InlineData("https://intranet-api/x", 0, "intranet-api", 443)]
    public void CanonicalForms(string input, int port, string expectedName, int expectedPort)
    {
        var host = input.StartsWith("http", StringComparison.Ordinal)
            ? CredentialHostNormalizer.FromUrl(new Uri(input)).Value
            : CredentialHostNormalizer.FromServer(input, port).Value;
        Assert.NotNull(host);
        Assert.Equal(expectedName, host!.Name);
        Assert.Equal(expectedPort, host.Port);
    }

    /// <summary>IPv4 shorthand typed in a URL is already canonical (the Uri class converts it): the normaliser sees the dotted quad.</summary>
    [Fact]
    public void UrlIpv4Shorthand_ArrivesCanonical()
    {
        var host = CredentialHostNormalizer.FromUrl(new Uri("https://127.1/")).Value;
        Assert.Equal("127.0.0.1", host!.Name);
        Assert.True(host.IsIpLiteral);
    }

    /// <summary>Server forms: a host\instance keeps its host part; IP literals stay literals; single-label intranet names are accepted.</summary>
    [Fact]
    public void ServerForms()
    {
        Assert.Equal("sqlhost", CredentialHostNormalizer.FromServer("SQLHOST\\SRI", 1433).Value!.Name);
        Assert.Equal(1433, CredentialHostNormalizer.FromServer("sqlhost", 1433).Value!.Port);
        Assert.True(CredentialHostNormalizer.FromServer("10.1.2.3", 1433).Value!.IsIpLiteral);
        Assert.Equal("db.example.com", CredentialHostNormalizer.FromServer("DB.Example.com.", 14330).Value!.Name);
        Assert.Equal("localhost", CredentialHostNormalizer.FromServer("localhost\\SRI", 1433).Value!.Name);
    }

    /// <summary>Every refusal has a stable code; the input is never echoed.</summary>
    /// <param name="input">The raw server text.</param>
    /// <param name="expectedCode">The reason code.</param>
    [Theory]
    [InlineData("127.1", CredentialHostNormalizer.HostIpShorthand)]
    [InlineData("0x7f.0.0.1", CredentialHostNormalizer.HostIpShorthand)]
    [InlineData("2130706433", CredentialHostNormalizer.HostIpShorthand)]
    [InlineData("0177.0.0.1", CredentialHostNormalizer.HostIpShorthand)]
    [InlineData("1.2.3.04", CredentialHostNormalizer.HostIpShorthand)]
    [InlineData("fe80::1%eth0", CredentialHostNormalizer.HostInvalid)]
    [InlineData("example.com..", CredentialHostNormalizer.HostInvalid)]
    [InlineData("example .com", CredentialHostNormalizer.HostInvalid)]
    [InlineData("example.com\t", CredentialHostNormalizer.HostInvalid)]
    [InlineData("user@example.com", CredentialHostNormalizer.HostInvalid)]
    [InlineData("exa​mple.com", CredentialHostNormalizer.HostInvalid)]
    [InlineData("exa‮mple.com", CredentialHostNormalizer.HostInvalid)]
    [InlineData("example.com/path", CredentialHostNormalizer.HostInvalid)]
    [InlineData("exa;mple.com", CredentialHostNormalizer.HostInvalid)]
    [InlineData("", CredentialHostNormalizer.HostInvalid)]
    [InlineData("-bad.example.com", CredentialHostNormalizer.HostIdnaFailed)]
    [InlineData("a_b.example.com", CredentialHostNormalizer.HostIdnaFailed)]
    public void Refusals(string input, string expectedCode)
    {
        var result = CredentialHostNormalizer.FromServer(input, 1433);
        Assert.False(result.IsOk);
        Assert.Equal(expectedCode, result.ReasonCode);
    }

    /// <summary>A 64-character label and over-long names are refused.</summary>
    [Fact]
    public void Refusals_LongLabelAndOverlongHost()
    {
        Assert.False(CredentialHostNormalizer.FromServer(new string('a', 64) + ".example.com", 1433).IsOk);
        Assert.Equal(CredentialHostNormalizer.HostInvalid, CredentialHostNormalizer.FromServer(new string('a', 254), 1433).ReasonCode);
        Assert.False(CredentialHostNormalizer.FromServer("a..b.example.com", 1433).IsOk);
    }

    /// <summary>URLs with user information or the wrong scheme are refused; a relative or null URI is refused.</summary>
    [Fact]
    public void UrlRefusals()
    {
        Assert.False(CredentialHostNormalizer.FromUrl(new Uri("https://user:pw@example.com/")).IsOk);
        Assert.False(CredentialHostNormalizer.FromUrl(new Uri("ftp://example.com/")).IsOk);
        Assert.False(CredentialHostNormalizer.FromUrl(new Uri("/relative", UriKind.Relative)).IsOk);
        Assert.False(CredentialHostNormalizer.FromUrl(null).IsOk);
    }

    /// <summary>Ports 0 and 65536 are refused.</summary>
    [Fact]
    public void PortRefusals()
    {
        Assert.Equal(CredentialHostNormalizer.PortInvalid, CredentialHostNormalizer.FromServer("example.com", 0).ReasonCode);
        Assert.Equal(CredentialHostNormalizer.PortInvalid, CredentialHostNormalizer.FromServer("example.com", 65536).ReasonCode);
    }

    /// <summary>The default port depends on the target type; an unknown type has none.</summary>
    [Fact]
    public void DefaultPortsByTargetType()
    {
        Assert.Equal(443, CredentialHostNormalizer.DefaultPort("HttpApi"));
        Assert.Equal(443, CredentialHostNormalizer.DefaultPort("Browser"));
        Assert.Equal(1433, CredentialHostNormalizer.DefaultPort("Relational"));
        Assert.Equal(993, CredentialHostNormalizer.DefaultPort("Mailbox"));
        Assert.Null(CredentialHostNormalizer.DefaultPort("Mainframe"));
    }

    /// <summary>No refusal echoes the submitted text: the result carries only a fixed code.</summary>
    [Fact]
    public void Refusal_NeverEchoesTheInput()
    {
        const string marker = "SECRET-LOOKING-INPUT@host";
        var result = CredentialHostNormalizer.FromServer(marker, 443);
        Assert.False(result.IsOk);
        Assert.DoesNotContain("SECRET", result.ReasonCode!, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The Domain's copy of the scope-name shape equals the catalog's rule (they must never drift).</summary>
    [Theory]
    [InlineData("db-read", true)]
    [InlineData("a", true)]
    [InlineData("-a", false)]
    [InlineData("a-", false)]
    [InlineData("a_b", false)]
    [InlineData("", false)]
    public void ScopeNameShape_MatchesTheCatalogRule(string name, bool valid)
    {
        Assert.Equal(valid, CredentialHostRules.IsValidScopeName(name));
        Assert.Equal(AgentPlatform.AgentCatalog.Domain.Rules.CredentialScopeNameRule.IsValid(name), CredentialHostRules.IsValidScopeName(name));
    }
}
