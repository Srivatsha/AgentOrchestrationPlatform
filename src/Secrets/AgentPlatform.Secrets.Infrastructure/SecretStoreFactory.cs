// File: SecretStoreFactory.cs
// The one place that turns "Secrets:Provider" into an adapter. Adding a fifth vault is one adapter project plus one case in the switch
// below. Nothing else in the platform names a vault. The adapter gets its own HttpClient (TLS validation on, a connection lifetime so DNS
// changes are honoured, the per-request timeout enforced by the adapter itself, and redirects are NEVER followed so a vault token header
// cannot be forwarded to another host).
// The Broker builds its store with purpose "Broker": the adapter section is read from Secrets:<Provider> and then overridden by
// Secrets:Broker:<Provider>, so the Broker uses a different path prefix and identity than the platform provider while sharing the code.

using AgentPlatform.Secrets.Adapters.AzureKeyVault;
using AgentPlatform.Secrets.Adapters.CyberArkConjur;
using AgentPlatform.Secrets.Adapters.Development;
using AgentPlatform.Secrets.Adapters.HashiCorpVault;
using AgentPlatform.Secrets.Application;
using AgentPlatform.Secrets.Domain;
using Microsoft.Extensions.Configuration;

namespace AgentPlatform.Secrets.Infrastructure;

/// <summary>Builds the configured <see cref="ISecretStore"/>.</summary>
public static class SecretStoreFactory
{
    /// <summary>The configuration section whose adapter sections override the platform ones for the Broker.</summary>
    public const string BrokerSection = "Secrets:Broker";

    /// <summary>Resolves the effective provider name.</summary>
    /// <param name="options">The bound settings.</param>
    /// <param name="isDevelopment">Whether the host environment is Development.</param>
    /// <returns>The provider name; Development when none is configured in Development.</returns>
    /// <exception cref="SecretConfigurationException">No provider is configured outside Development.</exception>
    public static string ResolveProvider(SecretsOptions options, bool isDevelopment)
    {
        if (!string.IsNullOrWhiteSpace(options.Provider))
        {
            return options.Provider.Trim();
        }

        return isDevelopment
            ? SecretsOptions.Development
            : throw new SecretConfigurationException("Secrets:Provider is required outside Development (HashiCorp, AzureKeyVault or CyberArkConjur).");
    }

    /// <summary>Returns the path prefix a purpose would use for the configured provider (null for the Development provider).</summary>
    /// <param name="configuration">Host configuration.</param>
    /// <param name="options">The bound settings.</param>
    /// <param name="isDevelopment">Whether the host environment is Development.</param>
    /// <param name="broker">True for the Broker's effective prefix (Secrets:Broker overrides applied).</param>
    /// <returns>The normalised, lower-case prefix, or null when the provider has none.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Resolve the provider and bind its adapter options (with the Broker overrides when asked).
    /// 2. Return the PathPrefix with surrounding '/' and '-' trimmed, lower-cased for comparison.
    /// </remarks>
    public static string? EffectivePrefix(IConfiguration configuration, SecretsOptions options, bool isDevelopment, bool broker)
    {
        var provider = ResolveProvider(options, isDevelopment);
        string? prefix = null;
        if (provider.Equals(SecretsOptions.HashiCorp, StringComparison.OrdinalIgnoreCase))
        {
            prefix = Bind<HashiCorpVaultOptions>(configuration, HashiCorpVaultOptions.SectionPath, broker).PathPrefix;
        }
        else if (provider.Equals(SecretsOptions.AzureKeyVault, StringComparison.OrdinalIgnoreCase))
        {
            prefix = Bind<AzureKeyVaultOptions>(configuration, AzureKeyVaultOptions.SectionPath, broker).PathPrefix;
        }
        else if (provider.Equals(SecretsOptions.CyberArkConjur, StringComparison.OrdinalIgnoreCase))
        {
            prefix = Bind<ConjurOptions>(configuration, ConjurOptions.SectionPath, broker).PathPrefix;
        }

        return prefix?.Trim('/', '-').ToLowerInvariant();
    }

    /// <summary>Creates the adapter for the configured provider.</summary>
    /// <param name="configuration">Host configuration.</param>
    /// <param name="options">The bound, validated settings.</param>
    /// <param name="isDevelopment">Whether the host environment is Development.</param>
    /// <param name="time">The clock.</param>
    /// <param name="environment">Looks up an environment variable (the Azure workload identity inputs).</param>
    /// <param name="broker">True to apply the Broker section overrides.</param>
    /// <param name="handler">An optional HTTP handler (tests); null uses a pooled SocketsHttpHandler with default TLS validation.</param>
    /// <returns>The store.</returns>
    /// <exception cref="SecretConfigurationException">Unknown provider or invalid adapter settings.</exception>
    /// <remarks>
    /// Steps:
    /// 1. Resolve the provider name; build one HttpClient (infinite client timeout: the adapter applies the per-request timeout; automatic
    ///    redirects are off, so a 3xx from a vault is an error and credentials are never forwarded).
    /// 2. Switch on the name; bind the adapter's section (and, for the Broker, its override section); construct the adapter.
    /// </remarks>
    public static ISecretStore Create(IConfiguration configuration, SecretsOptions options, bool isDevelopment, TimeProvider time, Func<string, string?> environment, bool broker = false, HttpMessageHandler? handler = null)
    {
        var provider = ResolveProvider(options, isDevelopment);
        var http = new HttpClient(handler ?? new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5), AllowAutoRedirect = false }, disposeHandler: true)
        {
            Timeout = Timeout.InfiniteTimeSpan,
        };

        if (provider.Equals(SecretsOptions.HashiCorp, StringComparison.OrdinalIgnoreCase))
        {
            return new HashiCorpVaultSecretStore(http, Bind<HashiCorpVaultOptions>(configuration, HashiCorpVaultOptions.SectionPath, broker), isDevelopment, time, options.RequestTimeout);
        }

        if (provider.Equals(SecretsOptions.AzureKeyVault, StringComparison.OrdinalIgnoreCase))
        {
            return new AzureKeyVaultSecretStore(http, Bind<AzureKeyVaultOptions>(configuration, AzureKeyVaultOptions.SectionPath, broker), environment, time, options.RequestTimeout, isDevelopment);
        }

        if (provider.Equals(SecretsOptions.CyberArkConjur, StringComparison.OrdinalIgnoreCase))
        {
            return new ConjurSecretStore(http, Bind<ConjurOptions>(configuration, ConjurOptions.SectionPath, broker), isDevelopment, time, options.RequestTimeout);
        }

        if (provider.Equals(SecretsOptions.Development, StringComparison.OrdinalIgnoreCase))
        {
            http.Dispose();
            return new DevelopmentSecretStore(configuration, isDevelopment, time);
        }

        http.Dispose();
        throw new SecretConfigurationException("Secrets:Provider must be HashiCorp, AzureKeyVault, CyberArkConjur or Development.");
    }

    /// <summary>Binds an adapter's options, applying the Broker overrides when asked.</summary>
    /// <typeparam name="T">The options type.</typeparam>
    /// <param name="configuration">Host configuration.</param>
    /// <param name="sectionPath">The platform section path (for example Secrets:HashiCorp).</param>
    /// <param name="broker">True to bind Secrets:Broker:&lt;adapter&gt; over it.</param>
    /// <returns>The options.</returns>
    private static T Bind<T>(IConfiguration configuration, string sectionPath, bool broker)
        where T : new()
    {
        var value = new T();
        configuration.GetSection(sectionPath).Bind(value);
        if (broker)
        {
            var adapter = sectionPath[(sectionPath.LastIndexOf(':') + 1)..];
            configuration.GetSection($"{BrokerSection}:{adapter}").Bind(value);
        }

        return value;
    }
}
