// File: ProviderKeyRingSeam.cs
// How the LLM Gateway takes its provider-key key-encryption-key ring from the platform secrets provider (build-vault-secrets):
//   Register                 requires llm/provider-kek-ring at host start, builds the AesGcmProviderKeyCipher from it when first resolved and
//                            registers the refresher.
//   ProviderKeyRingRefresher swaps the new ring into the same cipher when the provider reports a rotation (no restart); the new ring still
//                            holds the old key ids so rows written under them keep decrypting and the rotation service can re-encrypt them.
// VaultTokenFileHandler    puts the Vault token for the existing per-tenant provider-key Vault path on each request from a mounted file, so
//                            the token needs no configuration value (the production guard refuses LlmGateway:Vault:Token).
// No key, key id or token is logged here.

using AgentPlatform.LlmGateway.Infrastructure.Security;
using AgentPlatform.Secrets.Application;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace AgentPlatform.LlmGateway.Infrastructure.DependencyInjection;

/// <summary>Registrations for the provider-backed provider-key ring.</summary>
public static class ProviderKeyRingSeam
{
    /// <summary>Registers the requirement, the cipher and the rotation refresher.</summary>
    /// <param name="services">The service collection.</param>
    /// <remarks>
    /// Steps:
    /// 1. Require llm/provider-kek-ring at host start (the warm-up fails the host when it is missing or invalid).
    /// 2. Build the cipher from the provider's ring when first resolved.
    /// 3. Register the refresher that replaces the cipher's ring on rotation.
    /// </remarks>
    public static void Register(IServiceCollection services)
    {
        services.RequireSecret(SecretNames.LlmProviderKekRing);
        services.AddSingleton(sp =>
        {
            var ring = sp.GetRequiredService<IPlatformSecretProvider>().GetKeyRingAsync(SecretNames.LlmProviderKekRing).GetAwaiter().GetResult();
            return new AesGcmProviderKeyCipher(ring.ToByteMap(), ring.ActiveId);
        });
        services.AddSingleton<IHostedService, ProviderKeyRingRefresher>();
    }
}

/// <summary>Replaces the cipher's key ring when the provider reports a rotation.</summary>
public sealed class ProviderKeyRingRefresher : IHostedService
{
    private readonly AesGcmProviderKeyCipher _cipher;
    private readonly IPlatformSecretProvider _provider;

    /// <summary>Creates the refresher.</summary>
    /// <param name="cipher">The shared cipher.</param>
    /// <param name="provider">The secrets provider.</param>
    public ProviderKeyRingRefresher(AesGcmProviderKeyCipher cipher, IPlatformSecretProvider provider)
    {
        _cipher = cipher;
        _provider = provider;
    }

    /// <summary>Re-reads the provider's ring and swaps it into the cipher.</summary>
    /// <remarks>Steps: read the current ring (cached or fresh) and replace the cipher's ring snapshot atomically.</remarks>
    public void Apply()
    {
        var ring = _provider.GetKeyRingAsync(SecretNames.LlmProviderKekRing).GetAwaiter().GetResult();
        _cipher.ReplaceRing(ring.ToByteMap(), ring.ActiveId);
    }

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

    private void OnRotated(SecretRotatedEventArgs args)
    {
        if (args.Name == SecretNames.LlmProviderKekRing)
        {
            Apply();
        }
    }
}

/// <summary>Adds X-Vault-Token from a mounted file to each outgoing request.</summary>
public sealed class VaultTokenFileHandler : DelegatingHandler
{
    private readonly string _path;

    /// <summary>Creates the handler.</summary>
    /// <param name="path">The token file path.</param>
    public VaultTokenFileHandler(string path) => _path = path;

    /// <inheritdoc/>
    /// <remarks>Steps: read the token file (fresh each request), set the header, send. An unreadable file fails the request without naming the path.</remarks>
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        string token;
        try
        {
            token = (await File.ReadAllTextAsync(_path, cancellationToken).ConfigureAwait(false)).Trim();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new HttpRequestException("The Vault token file could not be read.");
        }

        request.Headers.Remove("X-Vault-Token");
        request.Headers.Add("X-Vault-Token", token);
        return await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
    }
}
