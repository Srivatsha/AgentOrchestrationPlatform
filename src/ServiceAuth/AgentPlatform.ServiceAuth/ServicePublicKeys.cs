// File: ServicePublicKeys.cs
// The shared service-token verification keys (build-connector-credentials; moved out of the Platform API's security library so the Credential Broker
// uses the very same code):
//   ServicePublicKeyLoader  turns one public PEM into a validation key and its single allowed algorithm (RS256 for RSA 2048+, ES256 for P-256).
//   ServicePublicKeySet     the live set of the Runner's PUBLIC keys (primary and secondary, VS-15), swapped in place when the secrets provider accepts a
//                           refreshed set. A host holding this can validate a service token but can never mint one: a private PEM is refused.
// Nothing here logs a key, an id or a path.

using System.Security.Cryptography;
using AgentPlatform.Secrets.Application;
using AgentPlatform.Secrets.Domain;
using Microsoft.IdentityModel.Tokens;

namespace AgentPlatform.ServiceAuth;

/// <summary>Loads a service public key from PEM text.</summary>
public static class ServicePublicKeyLoader
{
    /// <summary>Builds the validation key and its single allowed algorithm from a public PEM.</summary>
    /// <param name="pem">The public key PEM.</param>
    /// <returns>The key and algorithm (RS256 for RSA, ES256 for P-256).</returns>
    /// <exception cref="InvalidOperationException">The PEM is not a usable RSA (2048 bits or more) or P-256 public key.</exception>
    /// <remarks>
    /// Steps:
    /// 1. Try RSA: import the PEM and require at least 2048 bits (RS256).
    /// 2. Otherwise try EC: import the PEM and require curve P-256 (ES256).
    /// 3. Anything else is refused with a value-free message.
    /// </remarks>
    public static (SecurityKey Key, string Algorithm) LoadPublicKey(string pem)
    {
        try
        {
            var rsa = RSA.Create();
            rsa.ImportFromPem(pem);
            if (rsa.KeySize < 2048)
            {
                throw new InvalidOperationException("The service RSA public key must be at least 2048 bits.");
            }

            return (new RsaSecurityKey(rsa), SecurityAlgorithms.RsaSha256);
        }
        catch (Exception ex) when (ex is CryptographicException or ArgumentException)
        {
            // Not an RSA key; try EC below.
        }

        try
        {
            var ec = ECDsa.Create();
            ec.ImportFromPem(pem);
            if (ec.KeySize != 256)
            {
                throw new InvalidOperationException("The service EC public key must be on curve P-256 (ES256).");
            }

            return (new ECDsaSecurityKey(ec), SecurityAlgorithms.EcdsaSha256);
        }
        catch (Exception ex) when (ex is CryptographicException or ArgumentException)
        {
            throw new InvalidOperationException("ServiceAuth public key is not a valid RSA or P-256 public key PEM.", ex);
        }
    }
}

/// <summary>The live set of public keys that validate service tokens.</summary>
public sealed class ServicePublicKeySet
{
    private volatile IReadOnlyList<SecurityKey> _keys;

    /// <summary>Creates the set from the configured value.</summary>
    /// <param name="configValue">One public PEM, or the PEM key-set JSON.</param>
    /// <exception cref="InvalidOperationException">A key is not a usable RSA (2048 bits or more) or P-256 public key, or the value holds private material.</exception>
    public ServicePublicKeySet(string configValue)
    {
        SecretPemKeySet set;
        try
        {
            set = SecretPemKeySet.Parse(configValue, "config");
        }
        catch (SecretConfigurationException)
        {
            throw new InvalidOperationException("ServiceAuth public key is not a valid RSA or P-256 public key PEM (or key set).");
        }

        _keys = Build(set);
    }

    private ServicePublicKeySet() => _keys = Array.Empty<SecurityKey>();

    /// <summary>Creates a set with no key at all: every token fails signature validation until a set is applied (fail closed).</summary>
    /// <returns>The empty set.</returns>
    public static ServicePublicKeySet Empty() => new();

    /// <summary>Gets the public keys a service token may be signed with.</summary>
    public IReadOnlyList<SecurityKey> Keys => _keys;

    /// <summary>Replaces the set with an accepted PEM key set.</summary>
    /// <param name="set">The set the secrets provider accepted.</param>
    /// <exception cref="InvalidOperationException">A key is unusable; the previous set stays in place.</exception>
    public void Apply(SecretPemKeySet set) => _keys = Build(set);

    /// <summary>Tells whether a host could load every key of a set (public RSA 2048+ or P-256 only, no private material).</summary>
    /// <param name="set">The candidate set.</param>
    /// <returns>True when <see cref="Apply"/> would succeed; used by the secrets provider to refuse a set before accepting it.</returns>
    public static bool CanLoad(IVersionedKeySet set)
    {
        try
        {
            _ = Build((SecretPemKeySet)set);
            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or InvalidCastException)
        {
            return false;
        }
    }

    private static IReadOnlyList<SecurityKey> Build(SecretPemKeySet set)
    {
        var keys = new List<SecurityKey>();
        foreach (var (id, pem) in set.ToPemMap())
        {
            if (pem.Contains("PRIVATE KEY", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("The service key configuration contains private key material. Configure the PUBLIC keys only; the Platform API must be unable to mint service tokens.");
            }

            var (key, _) = ServicePublicKeyLoader.LoadPublicKey(pem);
            key.KeyId = id;
            keys.Add(key);
        }

        return keys;
    }
}
