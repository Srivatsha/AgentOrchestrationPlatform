// File: CredentialIssuanceFailedException.cs
// Thrown by ICredentialBroker.RequestAsync when the request was ALLOWED by policy but no credential was issued, because something the Broker needs
// (the secret backend, the lease record write, the audit write) failed. Distinct from CredentialDeniedException: a denial is a decision, this is a
// fault. The message is deliberately generic and never carries a vault name, path, value or inner detail; the cause is logged by the Broker.
// Fail-closed contract: when this is thrown, any backend lease the Broker had already obtained has been revoked on a best-effort basis and the caller
// received no credential.

namespace AgentPlatform.CredentialBroker.Domain.Exceptions;

/// <summary>An allowed credential request that ended without issuing a credential.</summary>
public sealed class CredentialIssuanceFailedException : Exception
{
    /// <summary>The fixed, caller-safe message.</summary>
    public const string SafeMessage = "The credential could not be issued.";

    /// <summary>Creates the exception with the fixed message; the cause is kept for the Broker's own log only.</summary>
    /// <param name="inner">The underlying failure (never shown to the caller).</param>
    public CredentialIssuanceFailedException(Exception? inner = null)
        : base(SafeMessage, inner)
    {
    }
}
