// File: CredentialCheckoutDeniedException.cs
// Thrown by ICredentialBrokerClient.RequestAsync when the real Credential Broker denies a
// checkout (its own CredentialDeniedException, surfaced across the HTTP boundary as a 403).
// Kept distinct from a plain HttpRequestException so ISessionProvider.OpenAsync (and its own
// callers) can tell "you are not authorized for this credential" apart from "the Broker was
// unreachable" - the former is fail-closed by design, the latter is a transient infrastructure
// failure a caller might legitimately retry.

namespace AgentPlatform.AgentRuntime.Domain.Exceptions;

/// <summary>
/// Thrown when the real Credential Broker denies a credential checkout for this session. Agent
/// Runtime must never open a connection in this case, regardless of caller retries - the same
/// fail-closed guarantee build-credential-broker's own <c>ICredentialBroker.RequestAsync</c>
/// makes on its own side of this call.
/// </summary>
public sealed class CredentialCheckoutDeniedException : Exception
{
    /// <summary>
    /// Creates a <see cref="CredentialCheckoutDeniedException"/> carrying the Broker's own
    /// denial reason text.
    /// </summary>
    /// <param name="reasonText">The Broker's human-readable denial reason, as returned in its 403 response body.</param>
    /// <param name="code">build-project-connections: the Broker's stable denial code when it sent one (PROJECT_NOT_LINKED, OPERATION_NOT_ALLOWED or LINK_LOGIN_INVALID); null otherwise.</param>
    public CredentialCheckoutDeniedException(string reasonText, string? code = null)
        : base($"Credential Broker denied this checkout: {reasonText}")
    {
        Code = code;
    }

    /// <summary>Gets the Broker's stable denial code (a project link refusal), or null for any other denial.</summary>
    public string? Code { get; }
}
