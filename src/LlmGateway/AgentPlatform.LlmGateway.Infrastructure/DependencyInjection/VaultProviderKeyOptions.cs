// File: VaultProviderKeyOptions.cs
// Binds to the "LlmGateway:Vault" configuration section: connection details for
// VaultHttpProviderKeyVault (the per-tenant, per-project provider-key store). The Vault address, the
// KV v2 mount/path prefix and the Vault token are all bound from this section; the token is read here
// only so the composition root can place it on the Vault HttpClient's default X-Vault-Token header (the
// one place it is used). It must be supplied through user-secrets or the LlmGateway__Vault__Token
// environment variable, never committed in appsettings, and it is never logged.

namespace AgentPlatform.LlmGateway.Infrastructure.DependencyInjection;

/// <summary>
/// Connection configuration for the direct-Vault provider-key path. See
/// <c>ExternalServices/VaultHttpProviderKeyVault.cs</c>'s header for the honest
/// unit-tested-only verification status of the adapter this configures.
/// </summary>
public sealed class VaultProviderKeyOptions
{
    /// <summary>The configuration section name this type binds to.</summary>
    public const string SectionName = "LlmGateway:Vault";

    /// <summary>The base address of the Vault server (e.g. "https://vault.internal:8200/").</summary>
    public string Address { get; init; } = string.Empty;

    /// <summary>The KV v2 mount and path prefix under which provider keys are stored (e.g. "secret/data/llm-gateway"); it must contain the /data/ segment of a KV v2 mount, or startup fails.</summary>
    public string SecretPathPrefix { get; init; } = "secret/data/llm-gateway";

    /// <summary>Earlier prefixes (each a KV v2 data path) whose old secrets the Gateway may delete after the prefix is changed; a stored path under any other prefix is never deleted. Validated like <see cref="SecretPathPrefix"/>.</summary>
    public List<string> PreviousSecretPathPrefixes { get; init; } = new();

    /// <summary>
    /// The Vault token. NEVER commit it: supply it through user-secrets or an environment variable
    /// (LlmGateway__Vault__Token). Required whenever <see cref="Address"/> is set.
    /// </summary>
    public string Token { get; init; } = string.Empty;

    /// <summary>
    /// Path of a mounted file holding the Vault token (for example a Vault Agent sink). Read on every request so a renewed token is used without
    /// a restart. The way to supply the token outside Development (a static <see cref="Token"/> is refused by the production secret guard).
    /// </summary>
    public string TokenPath { get; init; } = string.Empty;

    /// <summary>Whether Vault is configured (an address is present).</summary>
    public bool IsConfigured => !string.IsNullOrWhiteSpace(Address);
}
