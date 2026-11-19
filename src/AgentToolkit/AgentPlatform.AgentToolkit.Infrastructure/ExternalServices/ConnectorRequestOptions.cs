// File: ConnectorRequestOptions.cs
// The request option the connector engines and the SSRF-safe connect callback agree on (build-connection-wizard W10; threat model connection-wizard.md 5.2): the host a credential
// attached to a request is BOUND to. The engine (and the connection probe) puts it in HttpRequestMessage.Options whenever a credential is attached, after the allowed-hosts decision
// for that very URL; the connect callback compares it with the socket's actual destination BEFORE any DNS resolution and refuses a mismatch (HostBindingMismatch), so a decision made
// for one host can never be spent on another.

using AgentPlatform.CredentialHosts.Domain;

namespace AgentPlatform.AgentToolkit.Infrastructure.ExternalServices;

/// <summary>Keys of <see cref="HttpRequestMessage.Options"/> the connector engines and the connect callback agree on.</summary>
public static class ConnectorRequestOptions
{
    /// <summary>The host (normalised name and port) a credential attached to this request may be sent to; checked by the connect callback against the socket's destination.</summary>
    public static readonly HttpRequestOptionsKey<CredentialHost> CredentialBoundHost = new("AgentPlatform.CredentialBoundHost");
}
