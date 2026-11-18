// File: ProductionSecretGuard.cs
// Refuses to start a host, outside Development, when a secret would come from configuration or the environment instead of the provider.
// Extends the repository's NoCommittedArtifactSecrets idea from "no committed file holds a secret" to "no configuration source of any kind
// holds one at run time". Three rules (the thrown message names setting KEYS, never a value):
//   (a) Secrets:Provider is unset or "Development" outside Development.
//   (b) a setting from the registered secret-bearing key list is non-empty in IConfiguration (any source: files, environment, user secrets).
//   (c) a generic heuristic: a non-empty setting whose last name segment ends Secret, Password, Pwd, PrivateKey, PrivateKeyPem, Token,
//       ApiKey, AccountKey, SigningKey, SecretKey, Passphrase or Credentials and is not on the allowlist of non-secret names. For a numbered
//       array entry (Keycloak:ClientSecrets:0) the parent name is checked too (also in its singular form). File PATH settings
//       (PrivateKeyPath, SecretIdPath, JwtPath) never match.
// Two value rules apply to every key: a connection string (a ConnectionStrings:* entry, or ANY setting whose name ends ConnectionString, such as
// DurableTask:ConnectionString) must not carry Password= or Pwd=, and no value may contain a PEM private key block ("PRIVATE KEY-----").
// Keys with no ':' (plain process environment variables such as GITHUB_TOKEN) are ignored by rule (c): they are not platform settings.
// Settings the secrets seam itself overlays (database connection strings fetched from the vault) come from a provider this guard skips.

using System.Text.RegularExpressions;
using AgentPlatform.Secrets.Application;
using AgentPlatform.Secrets.Domain;
using Microsoft.Extensions.Configuration;

namespace AgentPlatform.Secrets.Infrastructure;

/// <summary>Start-up checks that keep secrets out of configuration in production.</summary>
public static partial class ProductionSecretGuard
{
    /// <summary>Exact setting keys that carry secret material (rule b), compared case-insensitively. A trailing ":" means "any child".</summary>
    public static readonly IReadOnlyList<string> SecretBearingKeys = new[]
    {
        "Artifacts:Encryption:KeyEncryptionKeys:",
        "Artifacts:S3:AccessKeyId",
        "Artifacts:S3:SecretAccessKey",
        "LlmGateway:ProviderKeys:KeyEncryptionKey",
        "LlmGateway:ProviderKeys:KeyEncryptionKeys:",
        "LlmGateway:Vault:Token",
        "ServiceAuth:PrivateKeyPem",
        "Jwt:SigningKeyBase64",
        "Observability:Otlp:Headers",
        "Secrets:HashiCorp:Token",
        "Secrets:CyberArkConjur:ApiKey",
        "Secrets:Development:",
    };

    /// <summary>Name suffixes treated as secret-shaped by the heuristic (rule c).</summary>
    public static readonly IReadOnlyList<string> SecretSuffixes = new[]
    {
        "Secret", "Password", "Pwd", "PrivateKey", "PrivateKeyPem", "Token", "ApiKey", "AccountKey", "SigningKey", "SecretKey", "Passphrase", "Credentials",
    };

    /// <summary>Setting leaf names that end like a secret but are not one (rule c allowlist), compared case-insensitively.</summary>
    public static readonly IReadOnlySet<string> NonSecretNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "ActiveKeyEncryptionKeyId",
        "TokenEndpoint",
        "TokenUrl",
        "TokenAudience",
        "TokenLifetime",
        "TokenType",
        "PublicKeyPem",
    };

    [GeneratedRegex(@"(?i)(^|;)\s*(password|pwd)\s*=\s*[^;\s]")]
    private static partial Regex PasswordInConnectionString();

    /// <summary>Lists the violations; empty means the configuration is acceptable.</summary>
    /// <param name="configuration">Host configuration (all sources).</param>
    /// <param name="isDevelopment">Whether the host environment is Development.</param>
    /// <returns>Messages naming setting keys, never values.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Development: nothing is checked (user secrets and legacy settings keep working).
    /// 2. Rule (a): the provider must be set and not Development.
    /// 3. Walk every non-empty setting (skipping the vault overlay): rule (b) key list, rule (c) heuristic, and Password= in connection strings.
    /// </remarks>
    public static IReadOnlyList<string> Evaluate(IConfiguration configuration, bool isDevelopment)
    {
        var violations = new List<string>();
        if (isDevelopment)
        {
            return violations;
        }

        var provider = configuration[$"{SecretsOptions.SectionName}:Provider"];
        if (string.IsNullOrWhiteSpace(provider))
        {
            violations.Add("Secrets:Provider is not set; outside Development a vault provider (HashiCorp, AzureKeyVault or CyberArkConjur) is required.");
        }
        else if (string.Equals(provider, SecretsOptions.Development, StringComparison.OrdinalIgnoreCase))
        {
            violations.Add("Secrets:Provider=Development is not allowed outside the Development environment.");
        }

        foreach (var (key, value) in Settings(configuration))
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                continue;
            }

            if (SecretBearingKeys.Any(k => k.EndsWith(':') ? key.StartsWith(k, StringComparison.OrdinalIgnoreCase) : key.Equals(k, StringComparison.OrdinalIgnoreCase)))
            {
                violations.Add($"{key} holds secret material in configuration; supply it through the secrets provider instead.");
                continue;
            }

            if (value.Contains("PRIVATE KEY-----", StringComparison.Ordinal))
            {
                violations.Add($"{key} holds a private key (PEM) in configuration; supply it through the secrets provider instead.");
                continue;
            }

            if (IsConnectionStringKey(key) && PasswordInConnectionString().IsMatch(value))
            {
                violations.Add($"{key} carries a password; keep the connection string in the secrets provider (db/<component>-connection) or use integrated or workload identity.");
                continue;
            }

            if (key.Contains(':') && LooksSecret(key))
            {
                violations.Add($"{key} looks like a secret ({LeafName(key)}); supply it through the secrets provider or add it to the documented non-secret allowlist.");
            }
        }

        return violations;
    }

    /// <summary>Throws when <see cref="Evaluate"/> finds any violation.</summary>
    /// <param name="configuration">Host configuration.</param>
    /// <param name="isDevelopment">Whether the host environment is Development.</param>
    /// <exception cref="SecretConfigurationException">At least one violation; the message lists setting keys only.</exception>
    public static void Enforce(IConfiguration configuration, bool isDevelopment)
    {
        var violations = Evaluate(configuration, isDevelopment);
        if (violations.Count > 0)
        {
            throw new SecretConfigurationException("Refusing to start: " + string.Join(" ", violations));
        }
    }

    /// <summary>Enumerates the settings of every configuration source except the vault overlay.</summary>
    /// <param name="configuration">Host configuration.</param>
    /// <returns>Key and value pairs of leaf settings.</returns>
    private static IEnumerable<(string Key, string? Value)> Settings(IConfiguration configuration)
    {
        if (configuration is IConfigurationRoot root)
        {
            foreach (var provider in root.Providers.Where(p => p is not VaultOverlayConfigurationProvider))
            {
                foreach (var key in ChildKeys(provider, null, new HashSet<string>(StringComparer.OrdinalIgnoreCase)))
                {
                    if (provider.TryGet(key, out var value))
                    {
                        yield return (key, value);
                    }
                }
            }

            yield break;
        }

        foreach (var pair in configuration.AsEnumerable())
        {
            yield return (pair.Key, pair.Value);
        }
    }

    /// <summary>Recursively lists the full keys a provider holds.</summary>
    /// <param name="provider">The provider.</param>
    /// <param name="parentPath">The path so far.</param>
    /// <param name="seen">Keys already returned (a key in two sources is checked once).</param>
    /// <returns>Full keys.</returns>
    private static IEnumerable<string> ChildKeys(IConfigurationProvider provider, string? parentPath, HashSet<string> seen)
    {
        foreach (var child in provider.GetChildKeys(Enumerable.Empty<string>(), parentPath).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var full = parentPath is null ? child : parentPath + ":" + child;
            if (provider.TryGet(full, out _) && seen.Add(full))
            {
                yield return full;
            }

            foreach (var nested in ChildKeys(provider, full, seen))
            {
                yield return nested;
            }
        }
    }

    /// <summary>Tells whether a key names a connection string.</summary>
    /// <param name="key">The full key.</param>
    /// <returns>True for a ConnectionStrings:* entry or any setting whose leaf name ends ConnectionString.</returns>
    private static bool IsConnectionStringKey(string key) =>
        key.StartsWith("ConnectionStrings:", StringComparison.OrdinalIgnoreCase) || LeafName(key).EndsWith("ConnectionString", StringComparison.OrdinalIgnoreCase);

    /// <summary>Returns the last name segment of a key, without an array index.</summary>
    /// <param name="key">The full key.</param>
    /// <returns>The leaf name.</returns>
    private static string LeafName(string key) => key[(key.LastIndexOf(':') + 1)..];

    /// <summary>Applies rule (c) to one key.</summary>
    /// <param name="key">The full key.</param>
    /// <returns>True when the leaf ends with a secret-like suffix and is not allow-listed.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Take the last name segment; when it is a number (an array entry) also take the parent segment and its singular form.
    /// 2. A name on the allowlist never matches; otherwise any candidate ending with a secret-like suffix matches.
    /// </remarks>
    private static bool LooksSecret(string key)
    {
        var segments = key.Split(':');
        var names = new List<string> { segments[^1] };
        if (segments.Length > 1 && segments[^1].All(char.IsAsciiDigit))
        {
            var parent = segments[^2];
            names.Add(parent);
            if (parent.EndsWith('s') || parent.EndsWith('S'))
            {
                names.Add(parent[..^1]);
            }
        }

        return names.Any(n => !NonSecretNames.Contains(n) && SecretSuffixes.Any(s => n.EndsWith(s, StringComparison.OrdinalIgnoreCase)));
    }
}
