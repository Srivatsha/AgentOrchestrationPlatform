// File: SecretsOptions.cs
// Settings of the secrets seam, bound from the "Secrets" configuration section:
//   Secrets:Provider         HashiCorp | AzureKeyVault | CyberArkConjur | Development. Missing outside Development = the host refuses to start.
//   Secrets:RefreshInterval  how often a cached secret is re-read (default 5 minutes, minimum 10 seconds).
//   Secrets:MaxStaleness     how long the last good value is served when refreshes fail (default 1 hour, never below the refresh interval).
//   Secrets:RequestTimeout   per vault request (default 10 seconds, 1 to 120).
//   Secrets:Rotation:MaxAgeDays  a key older than this (by the ring's createdAt; absent = unknown = not flagged) is reported RotationNeeded (default 90).
// Per-adapter settings live in the adapter's own section (Secrets:HashiCorp, Secrets:AzureKeyVault, Secrets:CyberArkConjur, Secrets:Development).

using AgentPlatform.Secrets.Domain;

namespace AgentPlatform.Secrets.Application;

/// <summary>The provider-independent secrets settings.</summary>
public sealed class SecretsOptions
{
    /// <summary>The configuration section name.</summary>
    public const string SectionName = "Secrets";

    /// <summary>The HashiCorp Vault provider name.</summary>
    public const string HashiCorp = "HashiCorp";

    /// <summary>The Azure Key Vault provider name.</summary>
    public const string AzureKeyVault = "AzureKeyVault";

    /// <summary>The CyberArk Conjur provider name.</summary>
    public const string CyberArkConjur = "CyberArkConjur";

    /// <summary>The Development (user secrets) provider name.</summary>
    public const string Development = "Development";

    /// <summary>The minimum refresh interval.</summary>
    public static readonly TimeSpan MinRefreshInterval = TimeSpan.FromSeconds(10);

    /// <summary>Gets or sets the provider name; empty means unset.</summary>
    public string? Provider { get; set; }

    /// <summary>Gets or sets how often a cached secret is re-read.</summary>
    public TimeSpan RefreshInterval { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>Gets or sets how long the last good value is served after refreshes start failing.</summary>
    public TimeSpan MaxStaleness { get; set; } = TimeSpan.FromHours(1);

    /// <summary>Gets or sets the per-request timeout toward the vault.</summary>
    public TimeSpan RequestTimeout { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>Gets or sets the rotation settings (Secrets:Rotation).</summary>
    public RotationOptions Rotation { get; set; } = new();

    /// <summary>Gets a value indicating whether a provider is named at all (the seam is explicitly configured).</summary>
    public bool IsExplicit => !string.IsNullOrWhiteSpace(Provider);

    /// <summary>Checks the intervals.</summary>
    /// <exception cref="SecretConfigurationException">An interval is out of range (the host refuses to start).</exception>
    public void Validate()
    {
        if (RefreshInterval < MinRefreshInterval)
        {
            throw new SecretConfigurationException("Secrets:RefreshInterval must be at least 10 seconds.");
        }

        if (MaxStaleness < RefreshInterval)
        {
            throw new SecretConfigurationException("Secrets:MaxStaleness must not be shorter than Secrets:RefreshInterval.");
        }

        if (RequestTimeout < TimeSpan.FromSeconds(1) || RequestTimeout > TimeSpan.FromSeconds(120))
        {
            throw new SecretConfigurationException("Secrets:RequestTimeout must be between 1 and 120 seconds.");
        }

        if (Rotation.MaxAgeDays is < 1 or > 3650)
        {
            throw new SecretConfigurationException("Secrets:Rotation:MaxAgeDays must be between 1 and 3650.");
        }
    }
}

/// <summary>Rotation settings (Secrets:Rotation).</summary>
public sealed class RotationOptions
{
    /// <summary>Gets or sets the age in days after which a key whose ring records "createdAt" is reported as needing rotation (default 90).</summary>
    public int MaxAgeDays { get; set; } = 90;
}
