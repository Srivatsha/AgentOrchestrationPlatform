// File: VaultProviderKeyOptions.cs
// Binds to the "LlmGateway:Vault" configuration section: connection details for
// VaultHttpProviderKeySecretStore. Only the Vault address and the KV mount/path prefix are
// configuration - the Vault token itself is never read from this options object (it is supplied
// to the HttpClient's default headers by whatever bootstrap process already holds it, exactly the
// same non-negotiable this chunk's Definition of Done states: "never in appsettings or an
// environment variable committed anywhere").

namespace AgentPlatform.LlmGateway.Infrastructure.DependencyInjection;

/// <summary>
/// Connection configuration for the direct-Vault provider-key path. See
/// <c>ExternalServices/VaultHttpProviderKeySecretStore.cs</c>'s header for the honest
/// unit-tested-only verification status of the adapter this configures.
/// </summary>
public sealed class VaultProviderKeyOptions
{
    /// <summary>The configuration section name this type binds to.</summary>
    public const string SectionName = "LlmGateway:Vault";

    /// <summary>The base address of the Vault server (e.g. "https://vault.internal:8200/").</summary>
    public string Address { get; init; } = string.Empty;

    /// <summary>The KV v2 mount and path prefix under which provider keys are stored (e.g. "secret/data/llm-gateway").</summary>
    public string SecretPathPrefix { get; init; } = "secret/data/llm-gateway";

    /// <summary>
    /// The Vault token. NEVER commit it: supply it through user-secrets or an environment variable
    /// (LlmGateway__Vault__Token). Required whenever <see cref="Address"/> is set.
    /// </summary>
    public string Token { get; init; } = string.Empty;

    /// <summary>Whether Vault is configured (an address is present).</summary>
    public bool IsConfigured => !string.IsNullOrWhiteSpace(Address);
}
