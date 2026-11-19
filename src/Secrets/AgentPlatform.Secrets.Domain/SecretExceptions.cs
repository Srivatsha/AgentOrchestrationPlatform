// File: SecretExceptions.cs
// The typed failures every adapter maps its vault's errors to. Their messages are FIXED text: they never carry a vault path, a secret name
// beyond the logical one, a key id or a value, so an exception can be logged or shown without leaking. Only the logical name is attached
// (as a property, not in the message) for a caller that wants to react.

namespace AgentPlatform.Secrets.Domain;

/// <summary>Base of every secrets-seam failure.</summary>
public abstract class SecretException : Exception
{
    /// <summary>Creates the exception.</summary>
    /// <param name="message">A fixed message with no secret material, path or key id.</param>
    /// <param name="inner">The underlying failure, if any (its message is never copied).</param>
    protected SecretException(string message, Exception? inner = null)
        : base(message, inner)
    {
    }
}

/// <summary>The vault has no such secret (or version).</summary>
public sealed class SecretNotFoundException : SecretException
{
    /// <summary>Creates the exception.</summary>
    /// <param name="inner">The underlying failure, if any.</param>
    public SecretNotFoundException(Exception? inner = null)
        : base("The requested secret or version does not exist in the vault.", inner)
    {
    }
}

/// <summary>The vault refused the platform's identity or the identity may not read the secret.</summary>
public sealed class SecretAccessDeniedException : SecretException
{
    /// <summary>Creates the exception.</summary>
    /// <param name="inner">The underlying failure, if any.</param>
    public SecretAccessDeniedException(Exception? inner = null)
        : base("The vault denied access to the requested secret.", inner)
    {
    }
}

/// <summary>The vault could not be reached in time, answered with a server error, or returned an unusable body.</summary>
public sealed class SecretProviderUnavailableException : SecretException
{
    /// <summary>Creates the exception.</summary>
    /// <param name="message">A fixed message with no secret material.</param>
    /// <param name="inner">The underlying failure, if any.</param>
    public SecretProviderUnavailableException(string message = "The secret vault is unavailable.", Exception? inner = null)
        : base(message, inner)
    {
    }
}

/// <summary>A cached secret is older than the configured maximum staleness and could not be refreshed.</summary>
public sealed class SecretStaleException : SecretException
{
    /// <summary>Creates the exception.</summary>
    /// <param name="inner">The last refresh failure, if any.</param>
    public SecretStaleException(Exception? inner = null)
        : base("A cached secret exceeded the maximum staleness and the vault could not refresh it.", inner)
    {
    }
}

/// <summary>The secrets configuration is invalid or forbidden in this environment (the host refuses to start).</summary>
public sealed class SecretConfigurationException : SecretException
{
    /// <summary>Creates the exception.</summary>
    /// <param name="message">What is wrong; may name a configuration KEY but never a value.</param>
    public SecretConfigurationException(string message)
        : base(message)
    {
    }
}
