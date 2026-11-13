// File: ProviderKeyDecryptionException.cs
// Thrown when a stored, encrypted provider key cannot be decrypted: the wrong key-encryption key, a
// tampered row, or a ciphertext copied to a different tenant, project or provider (the associated data no
// longer matches). The message carries no key material.

namespace AgentPlatform.LlmGateway.Domain.Exceptions;

/// <summary>Raised when stored ciphertext fails authentication or decryption.</summary>
public sealed class ProviderKeyDecryptionException : Exception
{
    /// <summary>Creates the exception.</summary>
    /// <param name="innerException">The cryptographic failure, if any (never contains the key).</param>
    public ProviderKeyDecryptionException(Exception? innerException = null)
        : base("The stored provider key could not be decrypted (wrong key-encryption key, or the row does not belong to this scope).", innerException)
    {
    }
}
