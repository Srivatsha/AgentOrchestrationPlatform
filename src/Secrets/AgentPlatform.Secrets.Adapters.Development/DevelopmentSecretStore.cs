// File: DevelopmentSecretStore.cs
// The Development adapter: reads secrets from IConfiguration (user secrets or an in-memory source in tests) under
// Secrets:Development:<logical name>, for example Secrets:Development:artifacts/kek-ring. It refuses to be constructed unless the host
// environment is Development, so it can never be the production provider. It is the last choice in the order of preference (workload
// identity, then a vault, then user secrets). A configuration key holds the value, so the version is the fixed label "dev".
// build-browser-connection-wizard A5: when Secrets:Development:CredentialsFile names a file (the scripts/.logs/dev-logins.json format), a name under credentials/ is looked up in
// that file FIRST (since build-project-connections revision 3 a developer adds a row with scripts/dev-add-vault-login.ps1; the Platform API no longer writes it) and only then in configuration as before. The file is
// re-read when its write time or length changes (and for two seconds after any change, so two quick writes of the same size are never missed), so a login added in the Console is
// used by the next test or run without restarting the Broker.

using AgentPlatform.Secrets.Application;
using AgentPlatform.Secrets.Domain;
using Microsoft.Extensions.Configuration;

namespace AgentPlatform.Secrets.Adapters.Development;

/// <summary>Reads secrets from the Development credentials file and configuration in Development only.</summary>
public sealed class DevelopmentSecretStore : ISecretStore, ISecretExistenceStore
{
    /// <summary>The configuration section the secrets live under.</summary>
    public const string SectionPath = "Secrets:Development";

    private static readonly TimeSpan RecentWindow = TimeSpan.FromSeconds(2);

    private readonly IConfiguration _configuration;
    private readonly TimeProvider _time;
    private readonly string? _credentialsFile;
    private readonly object _cacheGate = new();
    private Dictionary<string, string> _cache = new(StringComparer.Ordinal);
    private (long Ticks, long Length) _cacheStamp = (-1, -1);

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
        var file = configuration[DevelopmentCredentialFileStore.CredentialsFileKey];
        _credentialsFile = string.IsNullOrWhiteSpace(file) ? null : Path.GetFullPath(file);
    }

    /// <inheritdoc/>
    public Task<SecretValue> GetAsync(SecretName name, CancellationToken ct)
    {
        var text = Lookup(name);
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
        Task.FromResult<IReadOnlyList<SecretVersionInfo>>(string.IsNullOrEmpty(Lookup(name))
            ? Array.Empty<SecretVersionInfo>()
            : new[] { new SecretVersionInfo("dev", null, false) });

    /// <inheritdoc/>
    /// <remarks>
    /// build-project-connections R3-B4. Existence from the Development credentials file plus configuration, WITHOUT keeping or returning the value.
    /// Steps: look the name up as <see cref="GetAsync"/> does; a missing or empty entry is Absent; a JSON object entry is Present only when every one of its members is a non-empty
    /// string, number or boolean (so a row with a blank password is Absent, not half there); any other text is Present when non-empty. The text is dropped at once; a read problem is Unknown.
    /// </remarks>
    public Task<SecretExistence> ExistsAsync(SecretName name, CancellationToken ct)
    {
        try
        {
            var text = Lookup(name);
            if (string.IsNullOrEmpty(text))
            {
                return Task.FromResult(SecretExistence.Absent);
            }

            if (text.TrimStart().StartsWith('{'))
            {
                try
                {
                    using var doc = System.Text.Json.JsonDocument.Parse(text);
                    if (doc.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object)
                    {
                        var members = 0;
                        foreach (var member in doc.RootElement.EnumerateObject())
                        {
                            members++;
                            var complete = member.Value.ValueKind switch
                            {
                                System.Text.Json.JsonValueKind.String => !string.IsNullOrEmpty(member.Value.GetString()),
                                System.Text.Json.JsonValueKind.Number or System.Text.Json.JsonValueKind.True or System.Text.Json.JsonValueKind.False => true,
                                _ => false,
                            };
                            if (!complete)
                            {
                                return Task.FromResult(SecretExistence.Absent);
                            }
                        }

                        return Task.FromResult(members > 0 ? SecretExistence.Present : SecretExistence.Absent);
                    }
                }
                catch (System.Text.Json.JsonException)
                {
                    // Not JSON after all: a plain secret that starts with a brace.
                }
            }

            return Task.FromResult(SecretExistence.Present);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Task.FromResult(SecretExistence.Unknown);
        }
    }

    /// <summary>Finds a secret's text: the credentials file first (names under credentials/ only), then configuration.</summary>
    /// <param name="name">The logical name.</param>
    /// <returns>The text, or null.</returns>
    /// <remarks>
    /// Steps:
    /// 1. For a credentials/ name with a credentials file configured, refresh the cache when the file's stamp changed (or is recent) and answer from it when the name is there.
    /// 2. Otherwise read the configuration key as before. The configuration key that names the file itself is never served as a secret.
    /// </remarks>
    private string? Lookup(SecretName name)
    {
        if (_credentialsFile is not null && name.Value.StartsWith(CredentialSecretNaming.Prefix + "/", StringComparison.Ordinal))
        {
            var fromFile = FromFile(name.Value);
            if (fromFile is not null)
            {
                return fromFile;
            }
        }

        if (string.Equals(name.Value, "credentialsfile", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return _configuration[$"{SectionPath}:{name.Value}"];
    }

    /// <summary>Looks a name up in the (cached) credentials file.</summary>
    /// <param name="logicalName">The logical name.</param>
    /// <returns>The credential JSON, or null when the file has no such row.</returns>
    private string? FromFile(string logicalName)
    {
        lock (_cacheGate)
        {
            var stamp = DevLoginsFile.Stamp(_credentialsFile!);
            var recent = stamp.Ticks != 0 && _time.GetUtcNow().UtcDateTime - new DateTime(stamp.Ticks, DateTimeKind.Utc) < RecentWindow;
            if (stamp != _cacheStamp || recent)
            {
                _cache = DevLoginsFile.ReadSecrets(_credentialsFile!);
                _cacheStamp = stamp;
            }

            return _cache.TryGetValue(logicalName, out var text) ? text : null;
        }
    }
}
