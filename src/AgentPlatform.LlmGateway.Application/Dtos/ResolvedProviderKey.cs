// File: ResolvedProviderKey.cs
// What IProviderKeyResolver returns for one (tenant, project, provider): the credential to attach to the
// call and which scope supplied it.

using AgentPlatform.LlmGateway.Domain.Enums;

namespace AgentPlatform.LlmGateway.Application.Dtos;

/// <summary>A resolved key together with the scope that supplied it.</summary>
/// <param name="Credential">The credential (plaintext inside; its ToString is redacted).</param>
/// <param name="Scope">Whether the project's own key or the tenant default was used.</param>
public sealed record ResolvedProviderKey(ProviderCredential Credential, ProviderKeyScopeKind Scope)
{
    /// <summary>The opaque key id.</summary>
    public Guid ProviderKeyId => Credential.ProviderKeyId;
}
