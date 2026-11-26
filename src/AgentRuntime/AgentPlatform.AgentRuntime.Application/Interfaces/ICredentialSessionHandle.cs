// File: ICredentialSessionHandle.cs
// Implemented by a session handle that holds the credential lease it was opened with (build-connector-credentials part 2): it lets the code that makes the
// connector call read the lease id (for the audit record) and the delivered secret (to put on the wire) without the Runtime knowing anything about HTTP.
// The secret is the redacted LeasedSecret: reachable only through Reveal(), printed as a fixed marker everywhere else. It lives only as long as the session,
// which the caller closes (revoking the lease) when the step ends.

namespace AgentPlatform.AgentRuntime.Application.Interfaces;

using AgentPlatform.AgentRuntime.Application.Models;

/// <summary>A session whose credential lease (and the secret it delivered) the caller can read for the duration of one call.</summary>
public interface ICredentialSessionHandle
{
    /// <summary>Gets the Credential Broker's lease id for this session's credential.</summary>
    Guid LeaseId { get; }

    /// <summary>Gets the credential the Broker delivered with the lease, or null when none was delivered. Redacted in every text and JSON form.</summary>
    LeasedSecret? LeasedSecret { get; }

    /// <summary>build-project-connections SE-P12: the project link whose login this lease issued, or null when no link decided it. Default null (a handle that carries no link).</summary>
    Guid? LinkId => null;

    /// <summary>build-project-connections SE-P12: the Approved link revision the issued pair came from, or null.</summary>
    Guid? LinkRevisionId => null;

    /// <summary>build-project-connections SE-P12: the scope name the Broker ISSUED (the link's frozen pair, which can differ from the requested one), or null when the handle does not know it.</summary>
    string? IssuedScopeName => null;
}
