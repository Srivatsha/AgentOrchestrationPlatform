// File: CredentialDeniedException.cs
// Thrown by ICredentialBroker.RequestAsync on any Deny decision, per
// component-technical-specification.md §11's exact contract text: "on Deny, write an audit
// entry and throw CredentialDeniedException - never issue on a Deny regardless of caller
// retries." Carrying the structured CredentialDenyReason (not just a message) lets callers
// and tests distinguish "run not active" from "quota exceeded" without parsing prose.

namespace AgentPlatform.CredentialBroker.Domain.Exceptions;

using AgentPlatform.CredentialBroker.Domain.Enums;

/// <summary>
/// Thrown when a credential request is denied by policy. Never thrown for any reason other
/// than an explicit <see cref="Enums.PolicyDecisionResult.Deny"/> decision - a transient
/// infrastructure failure (e.g. the database being unreachable) is a different exception type,
/// since collapsing "denied by policy" and "couldn't evaluate policy" into one exception type
/// would make it impossible for a caller to tell "you are not authorized" apart from "try again."
/// </summary>
public sealed class CredentialDeniedException : Exception
{
    /// <summary>The structured reason the request was denied.</summary>
    public CredentialDenyReason Reason { get; }

    /// <summary>
    /// Creates a <see cref="CredentialDeniedException"/> for the given structured reason and
    /// human-readable explanation.
    /// </summary>
    /// <param name="reason">The structured deny reason (never <see cref="CredentialDenyReason.None"/>).</param>
    /// <param name="message">The human-readable explanation, already written to the audit log by the caller.</param>
    /// <exception cref="ArgumentException">Thrown when <paramref name="reason"/> is <see cref="CredentialDenyReason.None"/> - that value only ever describes an Allow decision.</exception>
    public CredentialDeniedException(CredentialDenyReason reason, string message)
        : base(message)
    {
        if (reason == CredentialDenyReason.None)
        {
            throw new ArgumentException("A CredentialDeniedException must carry an actual deny reason.", nameof(reason));
        }

        Reason = reason;
    }
}
