// File: VaultOverlayConfiguration.cs
// Database connection strings that carry credentials live in the vault (db/<component>-connection), but most components read them with
// configuration.GetConnectionString(...) at registration. UseVaultConnectionStrings reads those secrets once, synchronously, at host build
// time and overlays them as ConnectionStrings:<name> in a configuration provider the production guard knows to skip, so no component code
// changes and the guard still refuses a password supplied through any OTHER source. A connection string the vault does not hold (integrated
// security, workload identity) is left as configured.

using AgentPlatform.Secrets.Application;
using AgentPlatform.Secrets.Domain;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;

namespace AgentPlatform.Secrets.Infrastructure;

/// <summary>Configuration source for secrets fetched from the vault at start.</summary>
internal sealed class VaultOverlayConfigurationSource : IConfigurationSource
{
    private readonly Dictionary<string, string?> _values;

    public VaultOverlayConfigurationSource(Dictionary<string, string?> values) => _values = values;

    /// <inheritdoc/>
    public IConfigurationProvider Build(IConfigurationBuilder builder) => new VaultOverlayConfigurationProvider(_values);
}

/// <summary>Holds the overlaid values; the production guard skips providers of this type.</summary>
internal sealed class VaultOverlayConfigurationProvider : ConfigurationProvider
{
    public VaultOverlayConfigurationProvider(Dictionary<string, string?> values) => Data = new Dictionary<string, string?>(values, StringComparer.OrdinalIgnoreCase);
}

/// <summary>Overlays vault-held connection strings onto configuration.</summary>
public static class VaultConnectionStrings
{
    /// <summary>Reads each mapped connection string secret and overlays it as ConnectionStrings:&lt;name&gt;.</summary>
    /// <param name="builder">The configuration builder to add the overlay to.</param>
    /// <param name="current">The configuration as built so far (used to find the provider and to run the guard).</param>
    /// <param name="environment">The host environment.</param>
    /// <param name="map">Connection string name to the logical secret name.</param>
    /// <param name="time">An optional clock (tests).</param>
    /// <param name="handler">An optional HTTP handler (tests).</param>
    /// <exception cref="SecretConfigurationException">The production guard refused the configuration, or the provider is invalid.</exception>
    /// <exception cref="SecretException">A vault failure other than "not found" (the host must not start with a half-configured database).</exception>
    /// <remarks>
    /// Steps:
    /// 1. Bind the options; run the production guard (outside Development) before any vault call.
    /// 2. When the seam is inactive, stop: legacy configuration stays as it is.
    /// 3. Build the adapter, read each mapped secret once; skip the ones the vault does not hold.
    /// 4. Add the overlay source.
    /// </remarks>
    public static void Overlay(IConfigurationBuilder builder, IConfiguration current, IHostEnvironment environment, IReadOnlyDictionary<string, SecretName> map, TimeProvider? time = null, HttpMessageHandler? handler = null)
    {
        var options = new SecretsOptions();
        current.GetSection(SecretsOptions.SectionName).Bind(options);
        options.Validate();
        var isDevelopment = environment.IsDevelopment();
        ProductionSecretGuard.Enforce(current, isDevelopment);
        if (!(options.IsExplicit || !isDevelopment))
        {
            return;
        }

        var store = SecretStoreFactory.Create(current, options, isDevelopment, time ?? TimeProvider.System, Environment.GetEnvironmentVariable, broker: false, handler);
        var values = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, secret) in map)
        {
            try
            {
                var value = store.GetAsync(secret, CancellationToken.None).GetAwaiter().GetResult();
                values[$"ConnectionStrings:{name}"] = value.Reveal();
            }
            catch (SecretNotFoundException)
            {
                // Not stored in the vault: the configured (integrated security) connection string stays in use.
            }
        }

        if (values.Count > 0)
        {
            builder.Add(new VaultOverlayConfigurationSource(values));
        }
    }
}
