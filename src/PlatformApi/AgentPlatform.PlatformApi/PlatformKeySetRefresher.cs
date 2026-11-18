// File: PlatformKeySetRefresher.cs
// Keeps the Platform API's live verification keys in step with the vault (VS-15, no restart):
//   auth/user-token-signing-key        -> UserSigningKeys          (the dev issuer signs with the active key; validation accepts every listed key)
//   service-auth/runner-public-key     -> ServiceVerificationKeys  (service tokens are accepted from every listed public key)
// It only applies a set the secrets provider has ACCEPTED (PlatformSecretProvider applies the VS-08 change policy), so a refused refresh leaves the
// last good keys in place. A secret the vault does not hold is skipped (the configured value stays in use). Nothing here logs a key, an id or a path.

using AgentPlatform.PlatformApi.Security.Authentication;
using AgentPlatform.Secrets.Application;
using AgentPlatform.Secrets.Domain;

namespace AgentPlatform.PlatformApi;

/// <summary>Applies accepted user-token and service-token key sets to the live validators.</summary>
public sealed class PlatformKeySetRefresher : IHostedService
{
    private readonly IPlatformSecretProvider _provider;
    private readonly UserSigningKeys _userKeys;
    private readonly ServiceVerificationKeys _serviceKeys;
    private readonly ILogger<PlatformKeySetRefresher> _logger;
    private bool _userManaged;
    private bool _serviceManaged;

    /// <summary>Creates the refresher.</summary>
    /// <param name="provider">The secrets provider.</param>
    /// <param name="userKeys">The live user-token key set.</param>
    /// <param name="serviceKeys">The live service-token public key set.</param>
    /// <param name="logger">The logger (counts and exception type names only).</param>
    public PlatformKeySetRefresher(IPlatformSecretProvider provider, UserSigningKeys userKeys, ServiceVerificationKeys serviceKeys, ILogger<PlatformKeySetRefresher> logger)
    {
        _provider = provider;
        _userKeys = userKeys;
        _serviceKeys = serviceKeys;
        _logger = logger;

        // The provider must not accept a public set this host cannot load (an unparsable PEM, a private key, the wrong key type).
        _provider.RegisterKeySetValidator(SecretNames.RunnerPublicKey, ServiceVerificationKeys.CanLoad);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. For each of the two secrets, read it through the provider (this caches it, so the provider can notice a new version); a missing secret
    ///    means the host runs on configuration for that key and is skipped.
    /// 2. Apply the accepted set once, then subscribe to rotation.
    /// </remarks>
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        _userManaged = await TryReadAsync(SecretNames.UserTokenSigningKey, cancellationToken).ConfigureAwait(false);
        _serviceManaged = await TryReadAsync(SecretNames.RunnerPublicKey, cancellationToken).ConfigureAwait(false);
        Apply(SecretNames.UserTokenSigningKey);
        Apply(SecretNames.RunnerPublicKey);
        _provider.Rotated += OnRotated;
    }

    /// <inheritdoc/>
    public Task StopAsync(CancellationToken cancellationToken)
    {
        _provider.Rotated -= OnRotated;
        return Task.CompletedTask;
    }

    private async Task<bool> TryReadAsync(SecretName name, CancellationToken ct)
    {
        try
        {
            await _provider.GetAsync(name, ct).ConfigureAwait(false);
            return true;
        }
        catch (SecretNotFoundException)
        {
            return false;
        }
    }

    private void OnRotated(SecretRotatedEventArgs args) => Apply(args.Name);

    /// <summary>Applies the accepted set of one name to its live validator; a failure keeps the previous keys.</summary>
    /// <param name="name">The logical name that rotated (any other name is ignored).</param>
    /// <remarks>Steps: ask the provider for the accepted set (never the raw refused text), then swap it into the validator's key list atomically.</remarks>
    private void Apply(SecretName name)
    {
        try
        {
            if (name == SecretNames.UserTokenSigningKey && _userManaged)
            {
                _userKeys.Apply(_provider.GetSigningKeyRingAsync(name).GetAwaiter().GetResult());
            }
            else if (name == SecretNames.RunnerPublicKey && _serviceManaged)
            {
                _serviceKeys.Apply(_provider.GetPemKeySetAsync(name).GetAwaiter().GetResult());
            }
        }
        catch (Exception ex) when (ex is SecretException or InvalidOperationException)
        {
            _logger.LogWarning("A refreshed verification key set could not be applied ({Failure}); the previous keys stay in use.", ex.GetType().Name);
        }
    }
}
