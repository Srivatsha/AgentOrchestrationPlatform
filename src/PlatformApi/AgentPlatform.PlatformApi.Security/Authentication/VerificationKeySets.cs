// File: VerificationKeySets.cs
// The Platform API's live key sets (VS-15, two keys: primary and secondary), swapped in place so a rotation needs no restart:
//   UserSigningKeys          the symmetric user-token keys. The dev token issuer signs with the ACTIVE key; the validator accepts a token signed
//                            by ANY key in the set (the old primary stays valid until the operator removes it in rotation step 3).
//   ServiceVerificationKeys  the Runner's PUBLIC keys. The validator accepts a service token signed by ANY listed key; the Platform API never
//                            holds a private key and a private PEM is refused.
// A key that is not listed is not accepted. Both start from the configuration value (a plain key/PEM, or the key-set JSON of docs/secrets.md) and are
// replaced by Apply when the secrets provider accepts a refreshed set. Nothing here logs a key, an id or a path.

namespace AgentPlatform.PlatformApi.Security.Authentication;

using AgentPlatform.Secrets.Application;
using AgentPlatform.Secrets.Domain;

using Microsoft.IdentityModel.Tokens;

/// <summary>The live set of symmetric keys that sign and validate user tokens.</summary>
public sealed class UserSigningKeys
{
    private sealed record Snapshot(string ActiveId, IReadOnlyList<SymmetricSecurityKey> Keys);

    private volatile Snapshot _snapshot;

    /// <summary>Creates the set from the configured value.</summary>
    /// <param name="configValue">A plain base64 32-byte key (the single "legacy" key) or the key-ring JSON.</param>
    /// <exception cref="InvalidOperationException">The value is not a valid key or ring (the message never echoes it).</exception>
    public UserSigningKeys(string configValue)
    {
        _snapshot = Build(Parse(configValue));
    }

    /// <summary>Gets the keys a user token may be signed with, the active one included.</summary>
    public IReadOnlyList<SecurityKey> VerificationKeys => _snapshot.Keys;

    /// <summary>Gets the key new tokens are signed with.</summary>
    public SymmetricSecurityKey ActiveKey => _snapshot.Keys.First(k => k.KeyId == _snapshot.ActiveId);

    /// <summary>Replaces the set with an accepted ring.</summary>
    /// <param name="ring">The ring the secrets provider accepted.</param>
    public void Apply(SecretKeyRing ring) => _snapshot = Build(ring);

    private static SecretKeyRing Parse(string configValue)
    {
        try
        {
            return SecretKeyRing.Parse(configValue, "config", allowLegacySingleKey: true);
        }
        catch (SecretConfigurationException)
        {
            throw new InvalidOperationException("Jwt:SigningKeyBase64 is not a valid 32-byte base64 key or key ring.");
        }
    }

    private static Snapshot Build(SecretKeyRing ring) =>
        new(ring.ActiveId, ring.KeyIds.Select(id => new SymmetricSecurityKey(ring.GetKey(id)!) { KeyId = id }).ToList());
}

/// <summary>The live set of public keys that validate service tokens.</summary>
public sealed class ServiceVerificationKeys
{
    private volatile IReadOnlyList<SecurityKey> _keys;

    /// <summary>Creates the set from the configured value.</summary>
    /// <param name="configValue">One public PEM, or the PEM key-set JSON.</param>
    /// <exception cref="InvalidOperationException">A key is not a usable RSA (2048 bits or more) or P-256 public key, or the value holds private material.</exception>
    public ServiceVerificationKeys(string configValue)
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

    /// <summary>Gets the public keys a service token may be signed with.</summary>
    public IReadOnlyList<SecurityKey> Keys => _keys;

    /// <summary>Replaces the set with an accepted PEM key set.</summary>
    /// <param name="set">The set the secrets provider accepted.</param>
    /// <exception cref="InvalidOperationException">A key is unusable; the previous set stays in place.</exception>
    public void Apply(SecretPemKeySet set) => _keys = Build(set);

    /// <summary>Tells whether this host could load every key of a set (public RSA 2048+ or P-256 only, no private material).</summary>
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

            var (key, _) = PlatformAuthenticationExtensions.LoadPublicKey(pem);
            key.KeyId = id;
            keys.Add(key);
        }

        return keys;
    }
}
