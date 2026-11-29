// File: AgentToolCallCapsSqlTests.cs
// Proves migration 0038 (tool-call caps) holds in SQL Server itself, with raw SQL that bypasses every
// service: new agent versions default to 8 per response and 32 per node, a Draft's caps can change, a
// Published version's caps cannot (update refused, and a publish that alters them refused), the CHECK
// constraints refuse 0, 65, 1001 and per-response above per-node, and agents.TenantAgentSettings enforces
// the same ranges with one row per tenant.

using Microsoft.Data.SqlClient;
using Xunit;
using static AgentPlatform.AgentCatalog.Tests.Integration.CatalogTestSupport;

namespace AgentPlatform.AgentCatalog.Tests.Integration;

/// <summary>Direct-SQL tests of the 0038 columns, constraints, trigger and settings table; see the file header.</summary>
public sealed class AgentToolCallCapsSqlTests
{
    /// <summary>Takes the fixed Test Main tenant and a fixed user, and creates an agent (removed by id when the test process ends) and one Draft version that omits the cap columns.</summary>
    /// <returns>Tenant, user and version ids.</returns>
    private static async Task<(Guid TenantId, Guid UserId, Guid VersionId)> SeedDraftAsync()
    {
        var tenantId = await MainTenantAsync();
        var user = FixedUser(0);
        var agentId = Guid.NewGuid();
        var versionId = Guid.NewGuid();
        await ExecAsync("INSERT INTO agents.Agents (AgentId, TenantId, Name, OwnerUserId) VALUES (@A, @T, @N, @U);", ("@A", agentId), ("@T", tenantId), ("@N", FixedTestData.UniqueName("caps")), ("@U", user));
        TrackAgent(agentId);
        await ExecAsync(
            @"INSERT INTO agents.AgentVersions (AgentVersionId, AgentId, VersionNumber, Status, SystemInstructions, ModelAlias, MaxIterations, MaxContextTokens, AuthoredBy)
              VALUES (@V, @A, 1, 'Draft', 'hello', 'standard', 5, 1000, @U);",
            ("@V", versionId), ("@A", agentId), ("@U", user));
        return (tenantId, user, versionId);
    }

    /// <summary>Runs a statement that must be refused and returns the error.</summary>
    /// <param name="sql">The parameterized statement.</param>
    /// <param name="parameters">Name and value pairs.</param>
    /// <returns>The SqlException.</returns>
    private static async Task<SqlException> FailsAsync(string sql, params (string Name, object? Value)[] parameters) =>
        await Assert.ThrowsAsync<SqlException>(() => ExecAsync(sql, parameters));

    /// <summary>A version inserted without caps gets the named defaults 8 and 32.</summary>
    [Fact]
    public async Task NewVersion_DefaultsToEightAndThirtyTwo()
    {
        var (_, _, v) = await SeedDraftAsync();
        Assert.Equal(8, await ScalarAsync("SELECT MaxToolCallsPerResponse FROM agents.AgentVersions WHERE AgentVersionId = @V;", ("@V", v)));
        Assert.Equal(32, await ScalarAsync("SELECT MaxToolCallsPerNode FROM agents.AgentVersions WHERE AgentVersionId = @V;", ("@V", v)));
    }

    /// <summary>A Draft's caps can change; once Published they cannot, and a publish cannot alter them.</summary>
    [Fact]
    public async Task Caps_AreEditableOnDraft_FrozenOnPublished_AndNotChangeableWhilePublishing()
    {
        var (_, user, v) = await SeedDraftAsync();
        await ExecAsync("UPDATE agents.AgentVersions SET MaxToolCallsPerResponse = 3, MaxToolCallsPerNode = 10 WHERE AgentVersionId = @V;", ("@V", v));
        Assert.Equal(3, await ScalarAsync("SELECT MaxToolCallsPerResponse FROM agents.AgentVersions WHERE AgentVersionId = @V;", ("@V", v)));

        var publishWithChange = await FailsAsync(
            "UPDATE agents.AgentVersions SET Status = 'Published', PublishedBy = @U, PublishedAt = SYSUTCDATETIME(), MaxToolCallsPerNode = 11 WHERE AgentVersionId = @V;",
            ("@U", user), ("@V", v));
        Assert.Equal(50322, publishWithChange.Number);

        await ExecAsync("UPDATE agents.AgentVersions SET Status = 'Published', PublishedBy = @U, PublishedAt = SYSUTCDATETIME() WHERE AgentVersionId = @V;", ("@U", user), ("@V", v));
        Assert.Equal(50321, (await FailsAsync("UPDATE agents.AgentVersions SET MaxToolCallsPerResponse = 4 WHERE AgentVersionId = @V;", ("@V", v))).Number);
        Assert.Equal(50321, (await FailsAsync("UPDATE agents.AgentVersions SET MaxToolCallsPerNode = 40 WHERE AgentVersionId = @V;", ("@V", v))).Number);
        Assert.Equal(3, await ScalarAsync("SELECT MaxToolCallsPerResponse FROM agents.AgentVersions WHERE AgentVersionId = @V;", ("@V", v)));
        Assert.Equal(10, await ScalarAsync("SELECT MaxToolCallsPerNode FROM agents.AgentVersions WHERE AgentVersionId = @V;", ("@V", v)));
    }

    /// <summary>The CHECK constraints refuse 0, 65, 1001 and a per-response cap above the per-node cap, and accept the edges.</summary>
    [Theory]
    [InlineData(0, 32)]
    [InlineData(65, 100)]
    [InlineData(8, 0)]
    [InlineData(8, 1001)]
    [InlineData(10, 9)]
    public async Task Checks_RefuseOutOfRangeAndMisorderedCaps(int perResponse, int perNode)
    {
        var (_, _, v) = await SeedDraftAsync();
        var error = await FailsAsync(
            "UPDATE agents.AgentVersions SET MaxToolCallsPerResponse = @R, MaxToolCallsPerNode = @N WHERE AgentVersionId = @V;",
            ("@R", perResponse), ("@N", perNode), ("@V", v));
        Assert.Equal(547, error.Number);

        await ExecAsync("UPDATE agents.AgentVersions SET MaxToolCallsPerResponse = 64, MaxToolCallsPerNode = 1000 WHERE AgentVersionId = @V;", ("@V", v));
        await ExecAsync("UPDATE agents.AgentVersions SET MaxToolCallsPerResponse = 1, MaxToolCallsPerNode = 1 WHERE AgentVersionId = @V;", ("@V", v));
    }

    /// <summary>The tenant settings table takes one row per tenant, enforces the same ranges and ordering, and the tenant must exist.</summary>
    [Fact]
    public async Task TenantAgentSettings_EnforcesKeyRangesAndOrdering()
    {
        // The settings row is whole-tenant state (one per tenant), so the test holds Test Settings; its reset removes the row again at release.
        await using var settings = await HoldSecondTenantAsync();
        var tenantId = FixedTestData.TestSettings;
        await ExecAsync("INSERT INTO agents.TenantAgentSettings (TenantId, MaxToolCallsPerResponse, MaxToolCallsPerNode) VALUES (@T, 16, 100);", ("@T", tenantId));
        Assert.NotEqual(0, await ScalarAsync("SELECT DATEDIFF(YEAR, '2000-01-01', UpdatedAt) FROM agents.TenantAgentSettings WHERE TenantId = @T;", ("@T", tenantId)));

        Assert.Equal(2627, (await FailsAsync("INSERT INTO agents.TenantAgentSettings (TenantId, MaxToolCallsPerResponse, MaxToolCallsPerNode) VALUES (@T, 1, 1);", ("@T", tenantId))).Number);
        Assert.Equal(547, (await FailsAsync("UPDATE agents.TenantAgentSettings SET MaxToolCallsPerResponse = 0 WHERE TenantId = @T;", ("@T", tenantId))).Number);
        Assert.Equal(547, (await FailsAsync("UPDATE agents.TenantAgentSettings SET MaxToolCallsPerResponse = 65 WHERE TenantId = @T;", ("@T", tenantId))).Number);
        Assert.Equal(547, (await FailsAsync("UPDATE agents.TenantAgentSettings SET MaxToolCallsPerNode = 1001 WHERE TenantId = @T;", ("@T", tenantId))).Number);
        Assert.Equal(547, (await FailsAsync("UPDATE agents.TenantAgentSettings SET MaxToolCallsPerResponse = 20, MaxToolCallsPerNode = 19 WHERE TenantId = @T;", ("@T", tenantId))).Number);
        Assert.Equal(547, (await FailsAsync("INSERT INTO agents.TenantAgentSettings (TenantId, MaxToolCallsPerResponse, MaxToolCallsPerNode) VALUES (@T, 8, 32);", ("@T", Guid.NewGuid()))).Number);
    }

    /// <summary>Altering the immutability trigger kept its First ordering (50324 stays ahead of the other publish guard).</summary>
    [Fact]
    public async Task ImmutabilityTrigger_StillRunsFirstOnUpdate()
    {
        var isFirst = await ScalarAsync(
            @"SELECT COUNT(*) FROM sys.triggers t
              WHERE t.name = 'TR_AgentVersions_PublishedImmutable' AND OBJECTPROPERTY(t.object_id, 'ExecIsFirstUpdateTrigger') = 1;");
        Assert.Equal(1, isFirst);
    }
}
