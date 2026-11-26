// File: CredentialLeaseRequest.cs
// The Application-layer request shape ICredentialBrokerClient.RequestAsync takes - a plain
// projection of build-credential-broker's own CredentialRequestContract wire shape, as seen
// from this component's side of the HTTP boundary.

namespace AgentPlatform.AgentRuntime.Application.Models;

using AgentPlatform.AgentRuntime.Domain.ValueObjects;

/// <summary>What this component asks the real Credential Broker for.</summary>
/// <param name="RunId">The run this session is opened on behalf of.</param>
/// <param name="Scope">The target type and scope name being requested.</param>
/// <param name="RequestedTtl">
/// An optional caller-requested TTL. <see langword="null"/> means "use the Broker's configured
/// default." The Broker clamps this to its own hard maximum regardless of what is requested here.
/// </param>
/// <param name="ConnectionId">build-connection-wizard: the connection whose Active revision the credential is for; the Broker derives the destination host from it. Null when none applies.</param>
/// <param name="OperationKey">build-project-connections D4: the connection operation the call is for (1 to 200 characters), asserted from the tool's pin; the Broker checks it against a Selected project link. Null for calls that name no operation.</param>
public sealed record CredentialLeaseRequest(RunId RunId, CredentialScope Scope, TimeSpan? RequestedTtl, Guid? ConnectionId = null, string? OperationKey = null);
