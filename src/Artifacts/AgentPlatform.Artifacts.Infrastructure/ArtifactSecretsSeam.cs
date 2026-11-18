// File: ArtifactSecretsSeam.cs
// How the artifact store takes its secrets from the platform secrets provider (build-vault-secrets):
//   ArtifactKeyRingRefresher         builds the artifact KeyRing from the logical secret artifacts/kek-ring and, on every rotation the provider
//                                    reports, swaps the new ring into the SAME KeyRing instance every service already holds (no restart). The
//                                    new ring still holds the old key ids, so existing ciphertext decrypts while new writes use the new active id.
// No value, key id or path is logged here.

using AgentPlatform.Artifacts.Application;
using AgentPlatform.Artifacts.Application.Crypto;
using AgentPlatform.Secrets.Application;
using AgentPlatform.Secrets.Domain;
using Microsoft.Extensions.Hosting;

namespace AgentPlatform.Artifacts.Infrastructure;

/// <summary>Keeps the artifact <see cref="KeyRing"/> in step with the provider's key ring.</summary>
public sealed class ArtifactKeyRingRefresher : IHostedService
{
    private readonly KeyRing _ring;
    private readonly IPlatformSecretProvider _provider;

    /// <summary>Creates the refresher.</summary>
    /// <param name="ring">The shared ring instance the artifact services hold.</param>
    /// <param name="provider">The secrets provider.</param>
    public ArtifactKeyRingRefresher(KeyRing ring, IPlatformSecretProvider provider)
    {
        _ring = ring;
        _provider = provider;
    }

    /// <summary>Builds a validated artifact ring from the provider's current key ring.</summary>
    /// <param name="provider">The secrets provider.</param>
    /// <returns>A new ring.</returns>
    /// <exception cref="SecretException">The secret is missing, unreadable or not a valid ring.</exception>
    public static KeyRing Build(IPlatformSecretProvider provider)
    {
        var ring = provider.GetKeyRingAsync(SecretNames.ArtifactKekRing).GetAwaiter().GetResult();
        return KeyRing.Create(ring.ToBase64Map(), ring.ActiveId);
    }

    /// <summary>Re-reads the provider's ring and swaps it into the shared ring.</summary>
    /// <remarks>Steps: build a new validated ring from the provider (cached or fresh), then replace the shared ring's snapshot atomically.</remarks>
    public void Apply() => _ring.ReplaceWith(Build(_provider));

    /// <inheritdoc/>
    public Task StartAsync(CancellationToken cancellationToken)
    {
        _provider.Rotated += OnRotated;
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public Task StopAsync(CancellationToken cancellationToken)
    {
        _provider.Rotated -= OnRotated;
        return Task.CompletedTask;
    }

    /// <summary>Handles a provider rotation notification for the artifact key ring.</summary>
    /// <param name="args">The rotated secret.</param>
    private void OnRotated(SecretRotatedEventArgs args)
    {
        if (args.Name == SecretNames.ArtifactKekRing)
        {
            Apply();
        }
    }
}
