// File: CredentialHostNormalizerTests.cs
// Control W1 (threat model connection-wizard.md 5.1.2): one normaliser for list entries, URLs and database servers. Canonical forms are compared ordinally afterwards, so
// these tests pin every trick the threat model names: case, trailing dot, U-label vs A-label, IPv4 shorthand, IPv4-mapped IPv6, zone ids, default vs explicit port,
// userinfo, whitespace and invalid IDNA. A refusal is a stable reason code and never echoes the input.

using AgentPlatform.CredentialHosts.Domain;
using Xunit;

namespace AgentPlatform.CredentialHosts.Tests;

/// <summary>W1: host normalisation.</summary>
public sealed class CredentialHostNormalizerTests
{
    /// <summary>Entries and URLs reduce to one canonical (name, port) form.</summary>
    /// <param name="input">The raw text (entry form unless it starts with http).</param>
    /// <param name="expectedName">The canonical name.</param>
    /// <param name="expectedPort">The canonical port.</param>
    [Theory]
    [InlineData("Example.COM.", "example.com", 443)]
    [InlineData("example.com", "example.com", 443)]
    [InlineData("example.com:443", "example.com", 443)]
    [InlineData("example.com:8443", "example.com", 8443)]
    [InlineData("bücher.example", "xn--bcher-kva.example", 443)]
    [InlineData("BÜCHER.example:9443", "xn--bcher-kva.example", 9443)]
    [InlineData("203.0.113.5", "203.0.113.5", 443)]
    [InlineData("[::FFFF:203.0.113.5]:8443", "203.0.113.5", 8443)]
    [InlineData("[2001:DB8::1]:443", "2001:db8::1", 443)]
    [InlineData("https://[::FFFF:203.0.113.5]/", "203.0.113.5", 443)]
    [InlineData("https://API.Example.com/x", "api.example.com", 443)]
    [InlineData("http://api.example.com/x", "api.example.com", 80)]
    [InlineData("https://api.example.com:8443/x", "api.example.com", 8443)]
    public void CanonicalForms(string input, string expectedName, int expectedPort)
    {
        CredentialHost? host;
        if (input.StartsWith("http", StringComparison.Ordinal))
        {
            host = CredentialHostNormalizer.FromUrl(new Uri(input)).Value;
        }
        else
        {
            var pattern = CredentialHostNormalizer.FromEntry(input, null, "HttpApi").Value;
            Assert.NotNull(pattern);
            Assert.False(pattern!.IsWildcard);
            Assert.Equal(expectedName, pattern.Name);
            Assert.Equal(expectedPort, pattern.Port);
            return;
        }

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

    /// <summary>Server forms: a Development host\instance keeps its host part; IP literals stay literals.</summary>
    [Fact]
    public void ServerForms()
    {
        Assert.Equal("sqlhost", CredentialHostNormalizer.FromServer("SQLHOST\\SRI", 1433).Value!.Name);
        Assert.Equal(1433, CredentialHostNormalizer.FromServer("sqlhost", 1433).Value!.Port);
        Assert.True(CredentialHostNormalizer.FromServer("10.1.2.3", 1433).Value!.IsIpLiteral);
        Assert.Equal("db.example.com", CredentialHostNormalizer.FromServer("DB.Example.com.", 14330).Value!.Name);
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

    /// <summary>A 64-character label, over-long names and invalid IDNA are refused by every entry point.</summary>
    [Fact]
    public void Refusals_LongLabelOverlongHostAndInvalidIdna()
    {
        var longLabel = new string('a', 64) + ".example.com";
        Assert.False(CredentialHostNormalizer.FromEntry(longLabel, null, "HttpApi").IsOk);
        Assert.False(CredentialHostNormalizer.FromServer(longLabel, 1433).IsOk);
        Assert.Equal(CredentialHostNormalizer.HostInvalid, CredentialHostNormalizer.FromEntry(new string('a', 254), null, "HttpApi").ReasonCode);
        Assert.Equal(CredentialHostNormalizer.HostIdnaFailed, CredentialHostNormalizer.FromEntry("-x.example.com", null, "HttpApi").ReasonCode);
        Assert.False(CredentialHostNormalizer.FromEntry("a..b.example.com", null, "HttpApi").IsOk);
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

    /// <summary>Ports: 0 and 65536 are refused, as are non-numeric ports and a port that disagrees with the one in the text.</summary>
    [Fact]
    public void PortRefusals()
    {
        Assert.Equal(CredentialHostNormalizer.PortInvalid, CredentialHostNormalizer.FromEntry("example.com:0", null, "HttpApi").ReasonCode);
        Assert.Equal(CredentialHostNormalizer.PortInvalid, CredentialHostNormalizer.FromEntry("example.com:65536", null, "HttpApi").ReasonCode);
        Assert.Equal(CredentialHostNormalizer.PortInvalid, CredentialHostNormalizer.FromEntry("example.com:80x", null, "HttpApi").ReasonCode);
        Assert.Equal(CredentialHostNormalizer.PortInvalid, CredentialHostNormalizer.FromEntry("example.com:8443", 9443, "HttpApi").ReasonCode);
        Assert.Equal(CredentialHostNormalizer.PortInvalid, CredentialHostNormalizer.FromServer("example.com", 0).ReasonCode);
        Assert.Equal(8443, CredentialHostNormalizer.FromEntry("example.com:8443", 8443, "HttpApi").Value!.Port);
    }

    /// <summary>The default port depends on the target type: 443 for HttpApi and Browser, 1433 for Relational; an unknown type is refused.</summary>
    [Fact]
    public void DefaultPortsByTargetType()
    {
        Assert.Equal(443, CredentialHostNormalizer.FromEntry("example.com", null, "HttpApi").Value!.Port);
        Assert.Equal(443, CredentialHostNormalizer.FromEntry("example.com", null, "Browser").Value!.Port);
        Assert.Equal(1433, CredentialHostNormalizer.FromEntry("sqlhost.example.com", null, "Relational").Value!.Port);
        Assert.False(CredentialHostNormalizer.FromEntry("example.com", null, "Mainframe").IsOk);
    }

    /// <summary>No refusal echoes the submitted text: the result carries only a fixed code.</summary>
    [Fact]
    public void Refusal_NeverEchoesTheInput()
    {
        const string marker = "SECRET-LOOKING-INPUT@host";
        var result = CredentialHostNormalizer.FromEntry(marker, null, "HttpApi");
        Assert.False(result.IsOk);
        Assert.DoesNotContain("SECRET", result.ReasonCode!, StringComparison.OrdinalIgnoreCase);
    }
}
