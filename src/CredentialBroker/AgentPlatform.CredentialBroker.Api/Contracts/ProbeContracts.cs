// File: ProbeContracts.cs
// The wire shapes of POST /credentials/probe (build-connector-credentials part 3). The request carries ONE member, the claimed connection test's id: no target type,
// scope name, tenant or TTL is accepted (a body that names any of them has them ignored; the Broker derives everything from the claimed row and the token).
// The response mirrors CredentialLeaseContract, with the connection test in place of the run, and has the same redaction rule: ToString shows the lease id and the
// field COUNT only, and the response is served no-store.

namespace AgentPlatform.CredentialBroker.Api.Contracts;

using System.Text;

/// <summary>What the Runner POSTs to <c>/credentials/probe</c>.</summary>
/// <param name="ConnectionTestId">The claimed connection test the credential is for; exactly one of this and <paramref name="RelationalJobId"/> must be given.</param>
/// <param name="RelationalJobId">The claimed relational Test or Introspection job the credential is for (build-connection-wizard W31).</param>
/// <param name="IntakeCycleId">The email intake cycle the credential is for (build-email-intake EI-C05).</param>
/// <param name="MailboxJobId">The mailbox Test or Discover job the credential is for (build-email-intake EI-C03).</param>
public sealed record ProbeRequestContract(Guid? ConnectionTestId = null, Guid? RelationalJobId = null, Guid? IntakeCycleId = null, Guid? MailboxJobId = null);

/// <summary>What the Api returns after a successful probe lease request.</summary>
/// <param name="LeaseId">The lease id; the only thing the caller sends back to revoke it (POST /credentials/revoke).</param>
/// <param name="ConnectionTestId">The connection test the lease was issued for, or null for a relational job lease.</param>
/// <param name="RelationalJobId">The relational job the lease was issued for, or null for a connection test lease.</param>
/// <param name="TargetType">The scope's target type, as read from the test's connection revision.</param>
/// <param name="ScopeName">The scope's name, as read from the test's connection revision.</param>
/// <param name="IssuedAt">When the backend issued the secret.</param>
/// <param name="ExpiresAt">The effective expiry: the probe TTL, never above the Broker maximum.</param>
/// <param name="Secret">The credential: named string fields, delivered once and never stored.</param>
/// <param name="ApprovedServer">WB-F01(b): the normalised host the Broker's binding decision approved (the revision's own destination), for every probe kind.</param>
/// <param name="ApprovedPort">WB-F01(b): the port the Broker's binding decision approved, for every probe kind.</param>
/// <param name="LinkId">build-project-connections SE-P12: the project link whose login an intake cycle lease issued (then <paramref name="TargetType"/> and <paramref name="ScopeName"/> are the link's frozen pair); null otherwise.</param>
/// <param name="LinkRevisionId">The Approved link revision the issued pair came from; null otherwise.</param>
public sealed record ProbeLeaseContract(
    Guid LeaseId,
    Guid? ConnectionTestId,
    Guid? RelationalJobId,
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
    /// <summary>Prints the lease id and the field count only; the record's default would print the secret dictionary.</summary>
    /// <param name="builder">The builder the generated ToString supplies.</param>
    /// <returns>True, as the generated pattern requires.</returns>
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("LeaseId = ").Append(LeaseId).Append(", Secret = [redacted, ").Append(Secret.Count).Append(" field(s)]");
        return true;
    }
}
