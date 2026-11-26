// File: CredentialLeaseContract.cs
// The wire-level shape of a successful credential-issuance response (build-connector-credentials, E2). It carries the lease's identity and times and,
// for the FIRST AND ONLY time, the credential value in "secret": a JSON object of named string fields, for example {"apiKey": "..."} or
// {"username": "...", "password": "..."}; a static vault secret that is plain text arrives as {"value": "..."}.
// Rules: the response is served with Cache-Control: no-store; the value is never persisted by the Broker (not in the lease table, the audit log or a
// log); and this record can not print it: PrintMembers is overridden, so ToString() (and so any logger or exception that formats the object) shows
// the lease id and the field COUNT only, never a name or a value.

namespace AgentPlatform.CredentialBroker.Api.Contracts;

using System.Text;

/// <summary>What the Api returns after a successful <c>POST /credentials</c> request.</summary>
/// <param name="LeaseId">This broker's own identifier for the lease; the only thing the caller sends back to revoke it.</param>
/// <param name="RunId">The run the lease was issued for.</param>
/// <param name="TargetType">The scope's target type.</param>
/// <param name="ScopeName">The scope's name.</param>
/// <param name="IssuedAt">When the backend issued the secret.</param>
/// <param name="ExpiresAt">The effective expiry: min(vault grant, requested TTL, the Broker's maximum).</param>
/// <param name="Secret">The credential: named string fields, delivered once and never stored.</param>
/// <param name="ApprovedServer">WB-F01(b): the normalised host the Broker's host decision approved (a relational connection's server); null when no destination applied.</param>
/// <param name="ApprovedPort">WB-F01(b): the port the Broker's host decision approved; null when no destination applied.</param>
/// <param name="LinkId">build-project-connections SE-P12: the project link whose login was issued (then <paramref name="TargetType"/> and <paramref name="ScopeName"/> are the link's frozen pair, not the requested one); null when no link decided the lease.</param>
/// <param name="LinkRevisionId">The Approved link revision the issued pair came from; null when no link decided the lease.</param>
public sealed record CredentialLeaseContract(
    Guid LeaseId,
    Guid RunId,
    string TargetType,
    string ScopeName,
    DateTimeOffset IssuedAt,
    DateTimeOffset ExpiresAt,
    IReadOnlyDictionary<string, string> Secret,
    string? ApprovedServer = null,
    int? ApprovedPort = null,
    Guid? LinkId = null,
    Guid? LinkRevisionId = null)
{
    /// <summary>Prints the lease id and the field count only; the record's default would print every member including the secret dictionary.</summary>
    /// <param name="builder">The builder the generated ToString supplies.</param>
    /// <returns>True, as the generated pattern requires.</returns>
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("LeaseId = ").Append(LeaseId).Append(", Secret = [redacted, ").Append(Secret.Count).Append(" field(s)]");
        return true;
    }
}
