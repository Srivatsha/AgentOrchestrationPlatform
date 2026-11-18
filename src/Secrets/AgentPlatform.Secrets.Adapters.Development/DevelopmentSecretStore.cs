// File: DevelopmentSecretStore.cs
// The Development adapter: reads secrets from IConfiguration (user secrets or an in-memory source in tests) under
// Secrets:Development:<logical name>, for example Secrets:Development:artifacts/kek-ring. It refuses to be constructed unless the host
// environment is Development, so it can never be the production provider. It is the last choice in the order of preference (workload
// identity, then a vault, then user secrets). A configuration key holds the value, so the version is the fixed label "dev".

using AgentPlatform.Secrets.Application;
using AgentPlatform.Secrets.Domain;
using Microsoft.Extensions.Configuration;

namespace AgentPlatform.Secrets.Adapters.Development;

/// <summary>Reads secrets from configuration in Development only.</summary>
public sealed class DevelopmentSecretStore : ISecretStore
{
    /// <summary>The configuration section the secrets live under.</summary>
    public const string SectionPath = "Secrets:Development";

    private readonly IConfiguration _configuration;
    private readonly TimeProvider _time;

    /// <summary>Creates the store.</summary>
    /// <param name="configuration">Host configuration (user secrets included).</param>
    /// <param name="isDevelopment">Whether the host environment is Development.</param>
    /// <param name="time">The clock.</param>
    /// <exception cref="SecretConfigurationException">The environment is not Development.</exception>
    public DevelopmentSecretStore(IConfiguration configuration, bool isDevelopment, TimeProvider time)
    {
        if (!isDevelopment)
        {
            throw new SecretConfigurationException("The Development secrets provider can only be used when the host environment is Development.");
        }

        _configuration = configuration;
        _time = time;
    }

    /// <inheritdoc/>
    public Task<SecretValue> GetAsync(SecretName name, CancellationToken ct)
    {
        var text = _configuration[$"{SectionPath}:{name.Value}"];
        if (string.IsNullOrEmpty(text))
        {
            throw new SecretNotFoundException();
        }

        return Task.FromResult(new SecretValue(text, "dev", _time.GetUtcNow()));
    }

    /// <inheritdoc/>
    /// <remarks>Only the single fixed version "dev" exists.</remarks>
    public Task<SecretValue> GetVersionAsync(SecretName name, string version, CancellationToken ct) =>
        version == "dev" ? GetAsync(name, ct) : throw new SecretNotFoundException();

    /// <inheritdoc/>
    public Task<IReadOnlyList<SecretVersionInfo>> ListVersionsAsync(SecretName name, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<SecretVersionInfo>>(string.IsNullOrEmpty(_configuration[$"{SectionPath}:{name.Value}"])
            ? Array.Empty<SecretVersionInfo>()
            : new[] { new SecretVersionInfo("dev", null, false) });
}
