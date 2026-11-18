// File: CredentialCheckoutDeniedException.cs
// Thrown by ICredentialBrokerClient.RequestAsync when the real Credential Broker denies a checkout
// (its own CredentialDeniedException, surfaced across the HTTP boundary as a 403) - field-for-field
// mirror of AgentPlatform.AgentRuntime.Domain.Exceptions.CredentialCheckoutDeniedException.cs.
// Kept distinct from a plain HttpRequestException so IAssetReader.GetCredentialAsync's callers can
// tell "this pointer is not authorized for this run" apart from "the Broker was unreachable" - the
// former is fail-closed by design (this chunk's Do-not list: "an unauthorized pointer simply
// Denies, fail-closed, the first time GetCredentialAsync is actually called for a real run"), the
// latter is a transient infrastructure failure a caller might legitimately retry.

namespace AgentPlatform.AssetsService.Domain.Exceptions;

/// <summary>
/// Thrown when the real Credential Broker denies a credential checkout for an asset's stored
/// <c>(TargetType, ScopeName)</c> pointer. This service never issues a lease in this case,
/// regardless of caller retries - the same fail-closed guarantee build-credential-broker's own
/// <c>ICredentialBroker.RequestAsync</c> makes on its own side of this call.
/// </summary>
public sealed class CredentialCheckoutDeniedException : Exception
{
    /// <summary>
    /// Creates a <see cref="CredentialCheckoutDeniedException"/> carrying the Broker's own denial
    /// reason text.
    /// </summary>
    /// <param name="reasonText">The Broker's human-readable denial reason, as returned in its 403 response body.</param>
    public CredentialCheckoutDeniedException(string reasonText)
        : base($"Credential Broker denied this checkout: {reasonText}")
    {
    }
}
