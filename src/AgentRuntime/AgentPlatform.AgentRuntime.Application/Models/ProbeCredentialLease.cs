// File: ProbeCredentialLease.cs
// What the Broker's run-less probe lease carries back to the Runner (build-connector-credentials part 3): the lease id (the only thing sent back to revoke it),
// the times, and the credential in a redacted LeasedSecret. A sealed class with a redacting ToString (never a record: a record would print the secret).

namespace AgentPlatform.AgentRuntime.Application.Models;

/// <summary>A probe lease: id, test, times and the redacted credential.</summary>
public sealed class ProbeCredentialLease
{
    /// <summary>Creates the lease.</summary>
    /// <param name="leaseId">The Broker's lease id.</param>
    /// <param name="connectionTestId">The test the lease belongs to.</param>
    /// <param name="issuedAt">When issued.</param>
    /// <param name="expiresAt">When it expires.</param>
    /// <param name="secret">The credential fields, or null when the Broker delivered none.</param>
    /// <param name="approvedServer">WB-F01(b): the normalised host the Broker's host decision approved (relational job leases); null when none was reported.</param>
    /// <param name="approvedPort">WB-F01(b): the port the Broker approved; null when none was reported.</param>
    /// <param name="scopeName">build-project-connections SE-P12: the scope name the Broker ISSUED (an intake cycle lease issues the project link's frozen pair); null when the Broker reported none.</param>
    /// <param name="linkId">The project link whose login was issued, or null.</param>
    /// <param name="linkRevisionId">The Approved link revision the issued pair came from, or null.</param>
    public ProbeCredentialLease(Guid leaseId, Guid connectionTestId, DateTimeOffset issuedAt, DateTimeOffset expiresAt, LeasedSecret? secret, string? approvedServer = null, int? approvedPort = null, string? scopeName = null, Guid? linkId = null, Guid? linkRevisionId = null)
    {
        ScopeName = scopeName;
        LinkId = linkId;
        LinkRevisionId = linkRevisionId;
        ApprovedServer = approvedServer;
        ApprovedPort = approvedPort;
        LeaseId = leaseId;
        ConnectionTestId = connectionTestId;
        IssuedAt = issuedAt;
        ExpiresAt = expiresAt;
        Secret = secret;
    }

    /// <summary>Gets the Broker's lease id.</summary>
    public Guid LeaseId { get; }

    /// <summary>Gets the test the lease belongs to.</summary>
    public Guid ConnectionTestId { get; }

    /// <summary>Gets when the lease was issued.</summary>
    public DateTimeOffset IssuedAt { get; }

    /// <summary>Gets when the lease expires.</summary>
    public DateTimeOffset ExpiresAt { get; }

    /// <summary>Gets the normalised host the Broker approved (WB-F01(b)), or null when the Broker reported none.</summary>
    public string? ApprovedServer { get; }

    /// <summary>Gets the port the Broker approved (WB-F01(b)), or null.</summary>
    public int? ApprovedPort { get; }

    /// <summary>Gets the scope name the Broker issued (the project link's frozen pair for an intake cycle lease), or null when none was reported.</summary>
    public string? ScopeName { get; }

    /// <summary>Gets the project link whose login was issued, or null.</summary>
    public Guid? LinkId { get; }

    /// <summary>Gets the Approved link revision the issued pair came from, or null.</summary>
    public Guid? LinkRevisionId { get; }

    /// <summary>Gets the credential (redacted holder), or null.</summary>
    public LeasedSecret? Secret { get; }

    /// <summary>Prints the lease id only.</summary>
    /// <returns>A fixed-shape text with no credential.</returns>
    public override string ToString() => $"ProbeCredentialLease {LeaseId} [redacted]";
}
