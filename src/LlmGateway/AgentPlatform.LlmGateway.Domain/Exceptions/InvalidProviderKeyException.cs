// File: InvalidProviderKeyException.cs
// Thrown when an input provider key or provider id fails validation. The message states the rule that
// failed and never includes the offending value, so it is safe to return to the caller and to log.

namespace AgentPlatform.LlmGateway.Domain.Exceptions;

/// <summary>Raised when a submitted provider key or provider id is not acceptable.</summary>
public sealed class InvalidProviderKeyException : Exception
{
    /// <summary>Creates the exception with a value-free reason.</summary>
    /// <param name="reason">A description of the failed rule that contains no key material.</param>
    public InvalidProviderKeyException(string reason)
        : base(reason)
    {
    }
}
