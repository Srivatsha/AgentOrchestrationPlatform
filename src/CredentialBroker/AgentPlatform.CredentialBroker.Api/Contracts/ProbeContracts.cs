// File: ProbeContracts.cs
// The wire shapes of POST /credentials/probe (build-connector-credentials part 3). The request carries ONE member, the claimed connection test's id: no target type,
// scope name, tenant or TTL is accepted (a body that names any of them has them ignored; the Broker derives everything from the claimed row and the token).
// The response mirrors CredentialLeaseContract, with the connection test in place of the run, and has the same redaction rule: ToString shows the lease id and the
// field COUNT only, and the response is served no-store.

namespace AgentPlatform.CredentialBroker.Api.Contracts;

using System.Text;

/// <summary>What the Runner POSTs to <c>/credentials/probe</c>.</summary>
/// <param name="ConnectionTestId">The claimed connection test the credential is for.</param>
public sealed record ProbeRequestContract(Guid ConnectionTestId);

/// <summary>What the Api returns after a successful probe lease request.</summary>
/// <param name="LeaseId">The lease id; the only thing the caller sends back to revoke it (POST /credentials/revoke).</param>
/// <param name="ConnectionTestId">The connection test the lease was issued for.</param>
/// <param name="TargetType">The scope's target type, as read from the test's connection revision.</param>
/// <param name="ScopeName">The scope's name, as read from the test's connection revision.</param>
/// <param name="IssuedAt">When the backend issued the secret.</param>
/// <param name="ExpiresAt">The effective expiry: the probe TTL, never above the Broker maximum.</param>
/// <param name="Secret">The credential: named string fields, delivered once and never stored.</param>
public sealed record ProbeLeaseContract(
    Guid LeaseId,
    Guid ConnectionTestId,
    string TargetType,
    string ScopeName,
    DateTimeOffset IssuedAt,
    DateTimeOffset ExpiresAt,
    IReadOnlyDictionary<string, string> Secret)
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
