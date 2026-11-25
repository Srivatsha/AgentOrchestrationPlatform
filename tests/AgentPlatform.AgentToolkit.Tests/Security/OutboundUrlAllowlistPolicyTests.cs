// File: OutboundUrlAllowlistPolicyTests.cs
// Tests of the HTTP outbound policy after the owner decision of 2026-11-20 (no host allow-list, no setting): the FIXED PROTECTIONS only. Verified with IP literals and localhost (which resolve
// without a network): cloud metadata and link-local addresses are refused in every environment, loopback only in Development, the platform's own endpoints are refused, private and intranet
// addresses are allowed, and a rejection log line never carries the URL's userinfo or query. The pure address matrix lives in CredentialHosts.Tests.FixedProtectionsTests; the classifier
// wrapper is checked here too.

using System.Net;
using AgentPlatform.AgentToolkit.Domain.Exceptions;
using AgentPlatform.AgentToolkit.Infrastructure.Security;
using AgentPlatform.AgentToolkit.Tests.TestDoubles;
using AgentPlatform.CredentialHosts.Domain;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace AgentPlatform.AgentToolkit.Tests.Security;

/// <summary>Tests of the fixed-protection outbound policy.</summary>
public sealed class OutboundUrlAllowlistPolicyTests
{
    /// <summary>Builds a policy for an environment with optional platform endpoints.</summary>
    /// <param name="development">True for the Development environment.</param>
    /// <param name="platformEndpoints">Platform endpoint texts.</param>
    /// <returns>A real policy.</returns>
    private static OutboundUrlAllowlistPolicy BuildPolicy(bool development, params string[] platformEndpoints) =>
        new(NullLogger<OutboundUrlAllowlistPolicy>.Instance, new DefaultNetworkAddressClassifier(development), new PlatformEndpointSet(platformEndpoints), development);

    /// <summary>Private and intranet literals are accepted (no list to be on) in every environment.</summary>
    /// <param name="url">The URL.</param>
    [Theory]
    [InlineData("https://10.20.30.40/x")]
    [InlineData("http://192.168.1.10:8080/x")]
    [InlineData("https://203.0.113.9/x")]
    public async Task ValidateUrlAsync_PrivateAndPublicLiterals_Succeed(string url)
    {
        await BuildPolicy(development: false).ValidateUrlAsync(new Uri(url), CancellationToken.None);
        await BuildPolicy(development: true).ValidateUrlAsync(new Uri(url), CancellationToken.None);
    }

    /// <summary>Cloud metadata and link-local targets are refused in Development too.</summary>
    /// <param name="url">The URL.</param>
    [Theory]
    [InlineData("http://169.254.169.254/latest/meta-data/")]
    [InlineData("http://[fe80::1]/")]
    [InlineData("http://100.100.100.200/")]
    [InlineData("http://metadata.google.internal/")]
    [InlineData("http://0.0.0.0/")]
    public async Task ValidateUrlAsync_MetadataAndLinkLocal_RefusedInEveryEnvironment(string url)
    {
        await Assert.ThrowsAsync<UnauthorizedTargetException>(() => BuildPolicy(development: false).ValidateUrlAsync(new Uri(url), CancellationToken.None));
        await Assert.ThrowsAsync<UnauthorizedTargetException>(() => BuildPolicy(development: true).ValidateUrlAsync(new Uri(url), CancellationToken.None));
    }

    /// <summary>Loopback (the literal, the name and the IPv6 form) is refused outside Development and allowed in it.</summary>
    /// <param name="url">The URL.</param>
    [Theory]
    [InlineData("http://127.0.0.1:9999/")]
    [InlineData("http://localhost:9999/")]
    [InlineData("http://[::1]:9999/")]
    public async Task ValidateUrlAsync_Loopback_OnlyInDevelopment(string url)
    {
        var refused = await Assert.ThrowsAsync<UnauthorizedTargetException>(() => BuildPolicy(development: false).ValidateUrlAsync(new Uri(url), CancellationToken.None));
        Assert.Equal(TargetRejectionReason.PrivateAddress, refused.Reason);
        await BuildPolicy(development: true).ValidateUrlAsync(new Uri(url), CancellationToken.None);
    }

    /// <summary>The platform's own endpoints are refused even in Development (host and port, every loopback spelling); another port on the same host is not the endpoint.</summary>
    [Fact]
    public async Task ValidateUrlAsync_PlatformEndpoint_Refused()
    {
        var policy = BuildPolicy(development: true, "localhost:5000");

        await Assert.ThrowsAsync<UnauthorizedTargetException>(() => policy.ValidateUrlAsync(new Uri("http://localhost:5000/api"), CancellationToken.None));
        await Assert.ThrowsAsync<UnauthorizedTargetException>(() => policy.ValidateUrlAsync(new Uri("http://127.0.0.1:5000/api"), CancellationToken.None));
        await policy.ValidateUrlAsync(new Uri("http://localhost:5001/api"), CancellationToken.None);
    }

    /// <summary>SE-D05: a NAMED platform endpoint is also refused by its resolved address: the bare IP literal of the server and another alias of it (here localhost, which resolves to the address the refresher published) are refused on that port, in every environment.</summary>
    [Fact]
    public async Task ValidateUrlAsync_PlatformEndpoint_IpLiteralAndAlias_Refused()
    {
        var endpoints = new PlatformEndpointSet(new[] { "platform-api.corp.example:5000", "broker.corp.example:8443" });
        endpoints.UpdateResolvedAddresses(new (IPAddress, int?)[] { (IPAddress.Parse("10.20.30.40"), 5000), (IPAddress.Parse("127.0.0.1"), 8443), (IPAddress.Parse("::1"), 8443) });
        var production = new OutboundUrlAllowlistPolicy(NullLogger<OutboundUrlAllowlistPolicy>.Instance, new DefaultNetworkAddressClassifier(false), endpoints, false);
        var development = new OutboundUrlAllowlistPolicy(NullLogger<OutboundUrlAllowlistPolicy>.Instance, new DefaultNetworkAddressClassifier(true), endpoints, true);

        // the IP literal of the named endpoint
        await Assert.ThrowsAsync<UnauthorizedTargetException>(() => production.ValidateUrlAsync(new Uri("https://10.20.30.40:5000/api"), CancellationToken.None));
        await Assert.ThrowsAsync<UnauthorizedTargetException>(() => production.ResolveValidatedAddressAsync("10.20.30.40", 5000, CancellationToken.None));
        // another alias of the named endpoint (localhost resolves to 127.0.0.1 / ::1, the broker's published addresses), refused even in Development where loopback is otherwise allowed
        await Assert.ThrowsAsync<UnauthorizedTargetException>(() => development.ValidateUrlAsync(new Uri("http://localhost:8443/"), CancellationToken.None));
        // the same address on another port is not the endpoint
        await production.ValidateUrlAsync(new Uri("https://10.20.30.40:5001/api"), CancellationToken.None);
        await development.ValidateUrlAsync(new Uri("http://localhost:8444/"), CancellationToken.None);
    }

    /// <summary>Any scheme other than http/https is rejected outright.</summary>
    /// <param name="url">The URL.</param>
    [Theory]
    [InlineData("ftp://10.0.0.5/")]
    [InlineData("file:///etc/passwd")]
    public async Task ValidateUrlAsync_DisallowedScheme_ThrowsUnauthorizedTarget(string url) =>
        await Assert.ThrowsAsync<UnauthorizedTargetException>(() => BuildPolicy(development: true).ValidateUrlAsync(new Uri(url), CancellationToken.None));

    /// <summary>A URL carrying embedded userinfo is rejected.</summary>
    [Fact]
    public async Task ValidateUrlAsync_EmbeddedUserInfo_ThrowsUnauthorizedTarget() =>
        await Assert.ThrowsAsync<UnauthorizedTargetException>(() => BuildPolicy(development: true).ValidateUrlAsync(new Uri("https://user:pass@10.0.0.5/"), CancellationToken.None));

    /// <summary>The last-mile method returns an allowed address for a private literal, refuses a metadata literal, a platform endpoint and an unresolvable name.</summary>
    [Fact]
    public async Task ResolveValidatedAddressAsync_LastMileRules()
    {
        var policy = BuildPolicy(development: false, "10.9.9.9:8443");

        Assert.Equal(IPAddress.Parse("10.1.2.3"), await policy.ResolveValidatedAddressAsync("10.1.2.3", 443, CancellationToken.None));
        await Assert.ThrowsAsync<UnauthorizedTargetException>(() => policy.ResolveValidatedAddressAsync("169.254.169.254", 80, CancellationToken.None));
        await Assert.ThrowsAsync<UnauthorizedTargetException>(() => policy.ResolveValidatedAddressAsync("10.9.9.9", 8443, CancellationToken.None));
        Assert.Equal(IPAddress.Parse("10.9.9.9"), await policy.ResolveValidatedAddressAsync("10.9.9.9", 443, CancellationToken.None));
        await Assert.ThrowsAsync<UnauthorizedTargetException>(() => policy.ResolveValidatedAddressAsync("this-host-does-not-exist.invalid", 443, CancellationToken.None));
    }

    /// <summary>The default classifier is the fixed protections: metadata always, loopback only in Development, private allowed.</summary>
    [Fact]
    public void DefaultClassifier_IsTheFixedProtections()
    {
        var production = new DefaultNetworkAddressClassifier(false);
        var development = new DefaultNetworkAddressClassifier(true);
        Assert.True(production.IsPrivateOrReserved(IPAddress.Parse("169.254.169.254")));
        Assert.True(development.IsPrivateOrReserved(IPAddress.Parse("169.254.169.254")));
        Assert.True(production.IsPrivateOrReserved(IPAddress.Loopback));
        Assert.False(development.IsPrivateOrReserved(IPAddress.Loopback));
        Assert.False(production.IsPrivateOrReserved(IPAddress.Parse("10.0.0.1")));
        Assert.False(production.IsPrivateOrReserved(IPAddress.Parse("8.8.8.8")));
    }

    /// <summary>
    /// A URL carrying embedded userinfo credentials must never have those credentials appear in the rejection log line, only the bare host.
    /// </summary>
    [Fact]
    public async Task ValidateUrlAsync_EmbeddedUserInfo_NeverLogsTheCredentialsOrFullUrl()
    {
        var capturingLogger = new CapturingLogger<OutboundUrlAllowlistPolicy>();
        var policy = new OutboundUrlAllowlistPolicy(capturingLogger, new DefaultNetworkAddressClassifier(false), PlatformEndpointSet.Empty, false);

        await Assert.ThrowsAsync<UnauthorizedTargetException>(
            () => policy.ValidateUrlAsync(new Uri("https://attacker-svc-83f1:supersecretpassword-XYZ9@10.0.0.5/"), CancellationToken.None));

        Assert.NotEmpty(capturingLogger.Messages);
        foreach (var message in capturingLogger.Messages)
        {
            Assert.DoesNotContain("supersecretpassword-XYZ9", message);
            Assert.DoesNotContain("attacker-svc-83f1", message);
        }
    }

    /// <summary>A rejected URL's query string (which may carry API keys or tokens) never appears in the log.</summary>
    [Fact]
    public async Task ValidateUrlAsync_RefusedTarget_NeverLogsQueryStringContent()
    {
        var capturingLogger = new CapturingLogger<OutboundUrlAllowlistPolicy>();
        var policy = new OutboundUrlAllowlistPolicy(capturingLogger, new DefaultNetworkAddressClassifier(false), PlatformEndpointSet.Empty, false);

        await Assert.ThrowsAsync<UnauthorizedTargetException>(
            () => policy.ValidateUrlAsync(new Uri("http://169.254.169.254/path?api_key=super-secret-token"), CancellationToken.None));

        Assert.NotEmpty(capturingLogger.Messages);
        foreach (var message in capturingLogger.Messages)
        {
            Assert.DoesNotContain("super-secret-token", message);
            Assert.DoesNotContain("api_key", message);
        }
    }
}
