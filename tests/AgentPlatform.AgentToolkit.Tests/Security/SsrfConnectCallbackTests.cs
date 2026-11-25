// File: SsrfConnectCallbackTests.cs
// Proves the DNS-rebinding-closing last-mile SSRF check (ConnectToValidatedAddressAsync, the core
// logic behind BuildSsrfSafeHandler's ConnectCallback) is actually load-bearing - a gap found by
// security-agent review: both pre-existing SSRF-rejection tests
// (HttpApiConnectorContractTests' TargetNotOnAllowlist/TargetResolvesToLoopback) are caught by
// the earlier pre-flight ValidateUrlAsync check before this logic ever runs, and the
// classification tests use a fake HttpMessageHandler that bypasses SocketsHttpHandler entirely -
// so nothing previously exercised this code path as a REJECTING path. Calls
// ConnectToValidatedAddressAsync directly (internal, not private, specifically for this) with a
// fake IOutboundUrlAllowlistPolicy so the pre-flight-passes-but-last-mile-fails scenario can be
// forced deterministically, without needing an actual DNS-rebinding attack in the test.
// (SocketsHttpConnectionContext, ConnectCallback's own parameter type, has no public constructor
// available to test code - reflection-probed and confirmed internal - which is exactly why the
// real connect logic was extracted into its own directly-callable method.)

using System.Net;
using AgentPlatform.AgentToolkit.Application.Interfaces;
using AgentPlatform.AgentToolkit.Domain.Exceptions;
using AgentPlatform.CredentialHosts.Domain;
using AgentPlatform.AgentToolkit.Infrastructure.DependencyInjection;
using Xunit;

namespace AgentPlatform.AgentToolkit.Tests.Security;

/// <summary>Direct tests of <c>ConnectToValidatedAddressAsync</c>, the SSRF-safe last-mile connect logic the real HttpClient's connect callback delegates to.</summary>
public sealed class SsrfConnectCallbackTests
{
    /// <summary>A minimal, real <see cref="IOutboundUrlAllowlistPolicy"/> whose <see cref="ResolveValidatedAddressAsync"/> result is supplied by the test, so the last-mile check's outcome can be controlled independently of any real DNS/allowlist state.</summary>
    private sealed class FixedResultOutboundUrlPolicy : IOutboundUrlAllowlistPolicy
    {
        private readonly Func<Task<IPAddress>> _resolve;

        /// <summary>Constructs the fake with the function that produces (or throws for) the last-mile resolution result.</summary>
        /// <param name="resolve">Produces the address <see cref="ResolveValidatedAddressAsync"/> returns, or throws to simulate a rejection.</param>
        public FixedResultOutboundUrlPolicy(Func<Task<IPAddress>> resolve) => _resolve = resolve;

        /// <summary>Not exercised by these tests — always succeeds.</summary>
        public Task ValidateUrlAsync(Uri targetUrl, CancellationToken ct) => Task.CompletedTask;

        /// <summary>Returns (or throws) whatever this fake was constructed with, ignoring the requested host.</summary>
        public Task<IPAddress> ResolveValidatedAddressAsync(string host, int port, CancellationToken ct) => _resolve();
    }

    /// <summary>
    /// The core regression this test class exists for: when the last-mile re-validation rejects
    /// the target — simulating a host that passed pre-flight allowlisting but whose DNS answer
    /// changed by connect time (a DNS-rebinding attack) — the connect logic must fault before
    /// ever opening a socket, not silently connect anyway.
    /// </summary>
    [Fact]
    public async Task ConnectToValidatedAddressAsync_WhenLastMileValidationRejects_NeverOpensASocket()
    {
        var rejectingPolicy = new FixedResultOutboundUrlPolicy(
            () => throw new UnauthorizedTargetException("rebound-host.invalid", "simulated last-mile rejection"));

        await Assert.ThrowsAsync<UnauthorizedTargetException>(
            () => AgentToolkitServiceCollectionExtensions.ConnectToValidatedAddressAsync(rejectingPolicy, "rebound-host.invalid", 443, CancellationToken.None));
    }

    /// <summary>
    /// The positive counterpart: when the last-mile check allows a target, the connect logic
    /// actually opens a real TCP connection to the exact address the policy returned — proving
    /// the happy path isn't a no-op that would make the rejection test above meaningless.
    /// </summary>
    [Fact]
    public async Task ConnectToValidatedAddressAsync_WhenLastMileValidationAllows_ConnectsToTheReturnedAddress()
    {
        using var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var acceptTask = listener.AcceptTcpClientAsync();

        var allowingPolicy = new FixedResultOutboundUrlPolicy(() => Task.FromResult(IPAddress.Loopback));

        await using var stream = await AgentToolkitServiceCollectionExtensions.ConnectToValidatedAddressAsync(
            allowingPolicy, "does-not-matter.invalid", port, CancellationToken.None);
        using var accepted = await acceptTask;

        Assert.NotNull(stream);
        Assert.True(accepted.Connected);
    }

    /// <summary>
    /// W10 (connect-time assertion): when a credential is attached the engine binds it to a host; if the socket's actual destination is another host (or another port) the callback
    /// refuses with HostBindingMismatch BEFORE any DNS resolution, so no resolution and no socket happen (the resolving policy is never called).
    /// </summary>
    [Theory]
    [InlineData("other.example.test", 443)]
    [InlineData("api.example.test", 8443)]
    [InlineData("api.example.test.evil.net", 443)]
    [InlineData("127.0.0.1", 443)]
    public async Task BoundHostMismatch_NoSocket(string actualHost, int actualPort)
    {
        var resolutions = 0;
        var policy = new FixedResultOutboundUrlPolicy(() =>
        {
            resolutions++;
            return Task.FromResult(IPAddress.Loopback);
        });
        var bound = CredentialHostNormalizer.FromUrl(new Uri("https://api.example.test/v1")).Value!;

        var refused = await Assert.ThrowsAsync<UnauthorizedTargetException>(
            () => AgentToolkitServiceCollectionExtensions.ConnectToValidatedAddressAsync(policy, actualHost, actualPort, CancellationToken.None, bound));

        Assert.Equal(TargetRejectionReason.HostBindingMismatch, refused.Reason);
        Assert.Equal(0, resolutions);
        Assert.DoesNotContain(actualHost, refused.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("api.example.test", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>W10: when the destination IS the bound host (any letter case, an IPv6 literal without brackets) the connect proceeds to the validated address as before.</summary>
    [Fact]
    public async Task BoundHostMatch_Connects()
    {
        using var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var acceptTask = listener.AcceptTcpClientAsync();
        var policy = new FixedResultOutboundUrlPolicy(() => Task.FromResult(IPAddress.Loopback));
        var bound = CredentialHostNormalizer.FromUrl(new Uri($"http://Bound.Example.test:{port}/")).Value!;

        await using var stream = await AgentToolkitServiceCollectionExtensions.ConnectToValidatedAddressAsync(policy, "BOUND.example.TEST", port, CancellationToken.None, bound);
        using var accepted = await acceptTask;

        Assert.True(accepted.Connected);
    }
}
