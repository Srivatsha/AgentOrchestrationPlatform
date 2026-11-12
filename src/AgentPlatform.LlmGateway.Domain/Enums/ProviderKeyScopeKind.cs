// File: ProviderKeyScopeKind.cs
// Which scope a resolved provider key came from, so logs and tests can say "project key" or "tenant
// default" without exposing the key.

namespace AgentPlatform.LlmGateway.Domain.Enums;

/// <summary>The scope a provider key was resolved from.</summary>
public enum ProviderKeyScopeKind
{
    /// <summary>The tenant's default key for the provider.</summary>
    TenantDefault,

    /// <summary>The project's own key for the provider.</summary>
    Project
}
