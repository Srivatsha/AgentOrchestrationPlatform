// File: LlmProviderCallException.cs
// Wraps a fault raised by a concrete ILlmProviderClient (a failed HTTP call, a malformed
// response, a provider-reported rate-limit error) with the provider id attached, so callers
// upstream of the circuit breaker (and the circuit breaker itself) can distinguish "this
// provider failed" from an unrelated bug in the Gateway's own orchestration code. Per
// component-technical-specification.md §9's LSP note, every ILlmProviderClient must report
// failures uniformly - wrapping every provider's own exception type in this one Domain exception
// is what makes that uniformity real rather than aspirational.
namespace AgentPlatform.LlmGateway.Domain.Exceptions;

/// <summary>
/// Uniform failure shape every <see cref="Application.Interfaces.ILlmProviderClient"/> adapter's
/// call failure is normalized into before it reaches the Gateway's circuit breaker / retry logic.
/// </summary>
public sealed class LlmProviderCallException : Exception
{
    /// <summary>The provider id (<see cref="Application.Interfaces.ILlmProviderClient.ProviderId"/>) that failed.</summary>
    public string ProviderId { get; }

    /// <summary>Whether the provider reported this specifically as a rate-limit rejection, as opposed to any other failure.</summary>
    public bool IsRateLimitError { get; }

    /// <summary>
    /// Creates the exception, wrapping the provider's own failure as <see cref="Exception.InnerException"/>.
    /// </summary>
    /// <param name="providerId">The provider id that failed.</param>
    /// <param name="isRateLimitError">Whether the provider's response was specifically a rate-limit rejection.</param>
    /// <param name="message">A human-readable summary of the failure.</param>
    /// <param name="innerException">The provider adapter's own underlying exception, if any.</param>
    public LlmProviderCallException(string providerId, bool isRateLimitError, string message, Exception? innerException = null)
        : base(message, innerException)
    {
        ProviderId = providerId;
        IsRateLimitError = isRateLimitError;
    }
}
