// File: ProviderCredential.cs
// The resolved provider API key for exactly one call, plus its opaque key id. It is the only object that
// carries plaintext on the call path. It deliberately has no public property exposing the value (Reveal
// is a method, called once by the HTTP handler that attaches the header), and ToString, which a record's
// generated ToString on LlmRequest would call, prints no key material. It is not serializable on purpose.

namespace AgentPlatform.LlmGateway.Application.Dtos;

/// <summary>A resolved provider API key and its opaque id, held only for the life of one call.</summary>
public sealed class ProviderCredential
{
    private readonly string _apiKey;

    /// <summary>Creates the credential.</summary>
    /// <param name="providerKeyId">The opaque key id recorded as the cost ledger's ProviderKeyRef.</param>
    /// <param name="apiKey">The plaintext key.</param>
    public ProviderCredential(Guid providerKeyId, string apiKey)
    {
        ProviderKeyId = providerKeyId;
        _apiKey = apiKey;
    }

    /// <summary>The opaque key id (safe to log, store and export).</summary>
    public Guid ProviderKeyId { get; }

    /// <summary>Returns the plaintext key for attaching to one outbound request.</summary>
    /// <returns>The key. Callers must not log, store or return it.</returns>
    public string Reveal() => _apiKey;

    /// <summary>Prints the key id only, never the key.</summary>
    /// <returns>A redacted description.</returns>
    public override string ToString() => $"ProviderCredential(KeyId={ProviderKeyId}, value redacted)";
}
