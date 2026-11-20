// File: AllowAllOutboundUrlPolicy.cs
// A real, minimal IOutboundUrlAllowlistPolicy stub that never rejects - used only by
// HttpApiConnectorClassificationTests, which tests HTTP status-code/transport-failure
// classification in isolation from SSRF policy behavior (the real policy is tested exhaustively,
// against real DNS resolution, in OutboundUrlAllowlistPolicyTests and PrivateNetworkClassifierTests).

using System.Net;
using AgentPlatform.AgentToolkit.Application.Interfaces;

namespace AgentPlatform.AgentToolkit.Tests.TestDoubles;

/// <summary>An <see cref="IOutboundUrlAllowlistPolicy"/> that allows every target — for isolating classification-logic tests from SSRF policy behavior.</summary>
public sealed class AllowAllOutboundUrlPolicy : IOutboundUrlAllowlistPolicy
{
    /// <summary>Always succeeds.</summary>
    public Task ValidateUrlAsync(Uri targetUrl, CancellationToken ct) => Task.CompletedTask;

    /// <summary>Always succeeds, returning a fixed placeholder address (never actually connected to in these tests, since the HTTP client's handler is a fake).</summary>
    public Task<IPAddress> ResolveValidatedAddressAsync(string host, int port, CancellationToken ct) => Task.FromResult(IPAddress.Loopback);
}
