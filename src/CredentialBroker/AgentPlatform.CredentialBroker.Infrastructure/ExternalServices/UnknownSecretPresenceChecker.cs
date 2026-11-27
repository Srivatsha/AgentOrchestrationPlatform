// File: UnknownSecretPresenceChecker.cs
// The presence checker of a Broker with no secret store (the Development in-memory backend, which keeps no named logins): every check is Unknown, never Absent (build-project-connections R3-B4,
// SE-R04), because the platform cannot tell. It makes no call and reads nothing.

namespace AgentPlatform.CredentialBroker.Infrastructure.ExternalServices;

using AgentPlatform.CredentialBroker.Application.Interfaces;

/// <summary>Answers Unknown for every login (the in-memory backend holds no named logins).</summary>
public sealed class UnknownSecretPresenceChecker : ISecretPresenceChecker
{
    /// <inheritdoc/>
    /// <remarks>Steps: return Unknown at once; nothing is read.</remarks>
    public Task<PresenceResult> CheckAsync(Guid tenantId, string targetType, string scopeName, CancellationToken cancellationToken) =>
        Task.FromResult(PresenceResult.Unknown);
}
