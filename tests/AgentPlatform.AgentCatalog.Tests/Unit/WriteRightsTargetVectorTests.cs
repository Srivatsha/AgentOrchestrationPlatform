// File: WriteRightsTargetVectorTests.cs
// build-project-connections-b revision cycle 1 (SE-B11): the Platform API's side of the tested-target digest. The Runner (RelationalEngine) and the approval (AgentCatalog) must compute the SAME value from
// the same pair and destination, because the approval accepts a Connection Test as write-rights evidence only when the digest the Runner stored equals the digest of the revision's current target.
// Both call RelationalEngine.Domain WriteRightsTarget.Hash (one function, no copy); this file asserts the fixed test vector the RelationalEngine suite asserts too, so a change to the canonical form
// breaks both suites at once. No database.

using AgentPlatform.AgentCatalog.Application.Connectors;
using AgentPlatform.AgentCatalog.Application.Connectors.Wizard;
using AgentPlatform.RelationalEngine.Domain;
using Xunit;

namespace AgentPlatform.AgentCatalog.Tests.Unit;

/// <summary>The shared digest as the approval computes it.</summary>
public sealed class WriteRightsTargetVectorTests
{
    /// <summary>The vector of ServicesAndDescriptorTests.WriteRightsTarget_Hash_IsCanonical (RelationalEngine suite).</summary>
    private const string Vector = "9c7d4a5147d6acfc5cff89216cc6df1031f9df9b2fc1bae87e4a887687f13c98";

    /// <summary>The shared function gives the fixed vector, with the server and database matched case-insensitively.</summary>
    [Fact]
    public void Hash_GivesTheSharedVector()
    {
        Assert.Equal(Vector, WriteRightsTarget.Hash("Relational", "db-read", "db1.example.test", 1433, "DemoLab"));
        Assert.Equal(Vector, WriteRightsTarget.Hash("Relational", "db-read", "DB1.EXAMPLE.TEST", 1433, "DEMOLAB"));
    }

    /// <summary>The approval's <see cref="WriteRightsRule.TargetHash"/> over a revision row and its details is the same value.</summary>
    [Fact]
    public void TheApprovalsDigest_EqualsTheVector()
    {
        var revision = new ConnectionRevisionRecord(
            Guid.NewGuid(), Guid.NewGuid(), 1, "Draft", "relational:details", "{}", "Relational", "db-read", 1000, Guid.NewGuid(), DateTime.UtcNow, null, null, "AAAA");
        var details = new RelationalDetailsRecord("db1.example.test", 1433, "DemoLab", "Mandatory", false, true, "Default", null);

        Assert.Equal(Vector, WriteRightsRule.TargetHash(revision, details));
        Assert.NotEqual(Vector, WriteRightsRule.TargetHash(revision with { CredentialScopeName = "db-write" }, details));
        Assert.NotEqual(Vector, WriteRightsRule.TargetHash(revision, details with { Database = "Other" }));
    }
}
