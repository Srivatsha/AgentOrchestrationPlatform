// File: OutboundUrlAllowlistPolicyTests.cs
// Real-DNS tests of the SSRF policy itself (not just the pure IP classifier) - this is the
// security-critical component the chunk brief singled out for the hardest review, so it is
// verified against real name resolution (api.github.com, localhost), not a faked resolver.

using AgentPlatform.AgentToolkit.Domain.Exceptions;
using AgentPlatform.AgentToolkit.Infrastructure.Options;
using AgentPlatform.AgentToolkit.Infrastructure.Security;
using AgentPlatform.AgentToolkit.Tests.TestDoubles;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace AgentPlatform.AgentToolkit.Tests.Security;

/// <summary>Real-DNS tests of the SSRF allowlist policy — the security-critical component this chunk's brief singled out for the hardest review.</summary>
public sealed class OutboundUrlAllowlistPolicyTests
{
    /// <summary>Builds a policy configured with the given allowlist entries.</summary>
    /// <param name="allowedHosts">The exact hostnames/suffix patterns to allow.</param>
    /// <returns>A real <see cref="OutboundUrlAllowlistPolicy"/> instance.</returns>
    private static OutboundUrlAllowlistPolicy BuildPolicy(params string[] allowedHosts) =>
        new(Options.Create(new AgentToolkitOptions { AllowedHosts = allowedHosts }), NullLogger<OutboundUrlAllowlistPolicy>.Instance);

    /// <summary>A public host on the allowlist, resolved via real DNS, is accepted.</summary>
    [Fact]
    public async Task ValidateUrlAsync_AllowlistedPublicHost_Succeeds()
    {
        var policy = BuildPolicy("api.github.com");

        // Real DNS resolution against a real, stable public host - no exception means success.
        await policy.ValidateUrlAsync(new Uri("https://api.github.com/zen"), CancellationToken.None);
    }

    /// <summary>A host not on the configured allowlist is rejected, even though it resolves fine.</summary>
    [Fact]
    public async Task ValidateUrlAsync_HostNotOnAllowlist_ThrowsUnauthorizedTarget()
    {
        var policy = BuildPolicy("api.github.com");

        await Assert.ThrowsAsync<UnauthorizedTargetException>(
            () => policy.ValidateUrlAsync(new Uri("https://example.com/"), CancellationToken.None));
    }

    /// <summary>An empty (unconfigured) allowlist rejects every target — deny-by-default, never "allow everything not explicitly blocked."</summary>
    [Fact]
    public async Task ValidateUrlAsync_EmptyAllowlist_RejectsEverything_DenyByDefault()
    {
        var policy = BuildPolicy(); // no configured hosts at all

        await Assert.ThrowsAsync<UnauthorizedTargetException>(
            () => policy.ValidateUrlAsync(new Uri("https://api.github.com/zen"), CancellationToken.None));
    }

    /// <summary>Any scheme other than http/https is rejected outright, closing off file://, ftp://, and similar schemes some HTTP stacks would otherwise still attempt.</summary>
    [Theory]
    [InlineData("ftp://api.github.com/")]
    [InlineData("file:///etc/passwd")]
    public async Task ValidateUrlAsync_DisallowedScheme_ThrowsUnauthorizedTarget(string url)
    {
        var policy = BuildPolicy("api.github.com");

        await Assert.ThrowsAsync<UnauthorizedTargetException>(
            () => policy.ValidateUrlAsync(new Uri(url), CancellationToken.None));
    }

    /// <summary>A URL carrying embedded userinfo (user:pass@host) is rejected, closing off a classic trick for confusing a naive host check.</summary>
    [Fact]
    public async Task ValidateUrlAsync_EmbeddedUserInfo_ThrowsUnauthorizedTarget()
    {
        var policy = BuildPolicy("api.github.com");

        await Assert.ThrowsAsync<UnauthorizedTargetException>(
            () => policy.ValidateUrlAsync(new Uri("https://user:pass@api.github.com/"), CancellationToken.None));
    }

    /// <summary>The single most important SSRF regression case: allowlisting "localhost" by name must not grant access to loopback — IP classification is independent of the name allowlist.</summary>
    [Fact]
    public async Task ValidateUrlAsync_LoopbackHostAllowlistedByName_StillThrowsUnauthorizedTarget()
    {
        // The single most important SSRF regression case: an operator allowlisting "localhost"
        // by name (an easy misconfiguration) must NOT grant access to loopback - the IP
        // classification check is independent of, and cannot be overridden by, the name allowlist.
        var policy = BuildPolicy("localhost");

        await Assert.ThrowsAsync<UnauthorizedTargetException>(
            () => policy.ValidateUrlAsync(new Uri("http://localhost:9999/"), CancellationToken.None));
    }

    /// <summary>The last-mile resolution method returns a real, public IP address for an allowlisted public host.</summary>
    [Fact]
    public async Task ResolveValidatedAddressAsync_AllowlistedPublicHost_ReturnsAPublicAddress()
    {
        var policy = BuildPolicy("api.github.com");

        var address = await policy.ResolveValidatedAddressAsync("api.github.com", CancellationToken.None);

        Assert.False(PrivateNetworkClassifier.IsPrivateOrReserved(address));
    }

    /// <summary>The last-mile resolution method independently enforces the allowlist too — it must not rely on a caller having already checked it.</summary>
    [Fact]
    public async Task ResolveValidatedAddressAsync_HostNotOnAllowlist_ThrowsUnauthorizedTarget()
    {
        var policy = BuildPolicy("api.github.com");

        await Assert.ThrowsAsync<UnauthorizedTargetException>(
            () => policy.ResolveValidatedAddressAsync("example.com", CancellationToken.None));
    }

    /// <summary>A host that fails DNS resolution entirely is rejected with a clear reason, not an unhandled exception.</summary>
    [Fact]
    public async Task ResolveValidatedAddressAsync_UnresolvableHost_ThrowsUnauthorizedTarget()
    {
        var policy = BuildPolicy("this-host-does-not-exist.invalid");

        await Assert.ThrowsAsync<UnauthorizedTargetException>(
            () => policy.ResolveValidatedAddressAsync("this-host-does-not-exist.invalid", CancellationToken.None));
    }

    /// <summary>
    /// Regression test for the security-agent review's blocking finding: a URL carrying embedded
    /// userinfo credentials must never have those credentials appear in the rejection log line —
    /// only the bare host may be logged. Failing this proves the exact secret-leakage bug that
    /// shipped before the fix (Reject() was passed <c>targetUrl.ToString()</c> instead of
    /// <c>targetUrl.Host</c>).
    /// </summary>
    [Fact]
    public async Task ValidateUrlAsync_EmbeddedUserInfo_NeverLogsTheCredentialsOrFullUrl()
    {
        var capturingLogger = new CapturingLogger<OutboundUrlAllowlistPolicy>();
        var policy = new OutboundUrlAllowlistPolicy(
            Options.Create(new AgentToolkitOptions { AllowedHosts = new[] { "api.github.com" } }),
            capturingLogger);

        // A distinctive, unmistakably-secret-looking username/password pair - distinct from any
        // word that could plausibly appear in the policy's own static reason text (which does
        // describe the generic shape "user:pass@host" in its wording), so this assertion can
        // only pass if the actual injected credentials never reach the log.
        await Assert.ThrowsAsync<UnauthorizedTargetException>(
            () => policy.ValidateUrlAsync(new Uri("https://attacker-svc-83f1:supersecretpassword-XYZ9@api.github.com/"), CancellationToken.None));

        Assert.NotEmpty(capturingLogger.Messages);
        foreach (var message in capturingLogger.Messages)
        {
            Assert.DoesNotContain("supersecretpassword-XYZ9", message);
            Assert.DoesNotContain("attacker-svc-83f1", message);
        }
    }

    /// <summary>
    /// The same regression, for the allowlist-rejection path specifically (the most common real
    /// rejection case, not just the attacker-crafted userinfo case): a rejected URL's query
    /// string (which may carry API keys/tokens) must never appear in the log.
    /// </summary>
    [Fact]
    public async Task ValidateUrlAsync_HostNotOnAllowlist_NeverLogsQueryStringContent()
    {
        var capturingLogger = new CapturingLogger<OutboundUrlAllowlistPolicy>();
        var policy = new OutboundUrlAllowlistPolicy(
            Options.Create(new AgentToolkitOptions { AllowedHosts = new[] { "api.github.com" } }),
            capturingLogger);

        await Assert.ThrowsAsync<UnauthorizedTargetException>(
            () => policy.ValidateUrlAsync(new Uri("https://not-allowlisted.example.com/path?api_key=super-secret-token"), CancellationToken.None));

        Assert.NotEmpty(capturingLogger.Messages);
        foreach (var message in capturingLogger.Messages)
        {
            Assert.DoesNotContain("super-secret-token", message);
            Assert.DoesNotContain("api_key", message);
        }
    }
}
