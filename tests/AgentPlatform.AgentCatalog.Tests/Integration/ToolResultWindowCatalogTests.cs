// File: ToolResultWindowCatalogTests.cs
// build-agent-execution-performance (deliverable 2, settings): the tool-result window setting against the REAL SQL Server stores and services and
// raw SQL (migration 0064): an agent version stores an optional window (NULL = tenant default), a Draft's value can change, 0 to 50 is accepted and
// anything else is refused by the service and by the CHECK constraint, a Published version's window is frozen by the immutability trigger (also at publish),
// and the tenant default is read and written through the real settings store (null = platform default, reset, range, isolation per tenant).
// The tenant default is whole-tenant state, so the class holds the fixed Test Settings tenant (and Test Isolation as the other tenant) under their locks for each test (SettingsTenantTests).

using AgentPlatform.AgentCatalog.Application.Models;
using AgentPlatform.AgentCatalog.Domain.Exceptions;
using Microsoft.Data.SqlClient;
using Xunit;
using static AgentPlatform.AgentCatalog.Tests.Integration.CatalogTestSupport;

namespace AgentPlatform.AgentCatalog.Tests.Integration;

/// <summary>Version and tenant tool-result window settings on real SQL; see the file header.</summary>
public sealed class ToolResultWindowCatalogTests : SettingsTenantTests
{
    /// <summary>Holds Test Isolation too, as the other tenant whose default nobody else changes.</summary>
    protected override bool WithOther => true;

    /// <summary>The held tenant (or another held tenant) with an admin and an author, both fixed users.</summary>
    /// <param name="inTenant">The fixed tenant: null for Test Settings, or Test Isolation for "the other tenant".</param>
    private static async Task<(Guid TenantId, Actor Admin, Actor Author)> NewTenantAsync(Guid? inTenant = null)
    {
        var tenantId = await TenantAsync(inTenant ?? HeldTenant);
        return (tenantId, ActAs(tenantId, UserFor(tenantId, 0), AdminCodes), ActAs(tenantId, UserFor(tenantId, 1), AuthorCodes));
    }

    /// <summary>A draft saved without a window stores NULL; a supplied window is stored, returned on every read and editable while Draft, including 0 and 50.</summary>
    [Fact]
    public async Task VersionWindow_DefaultsToNull_IsStoredReadAndEditableOnDraft()
    {
        var (tenantId, _, author) = await NewTenantAsync();
        var agentId = await author.Agents.CreateAgentAsync(new CreateAgentRequest(null, FixedTestData.UniqueName("W"), "d"), default);

        var versionId = await author.Agents.SaveDraftVersionAsync(agentId, AgentDraft(), default);
        Assert.Null((await author.AgentReader.GetVersionAsync(tenantId, versionId, default))!.ToolResultWindow);

        await author.Agents.SaveDraftVersionAsync(agentId, AgentDraft() with { ToolResultWindow = 7 }, default);
        Assert.Equal(7, (await author.AgentReader.GetVersionAsync(tenantId, versionId, default))!.ToolResultWindow);
        Assert.Equal(7, (await author.AgentReader.GetAgentAsync(tenantId, agentId, default))!.Versions.Single().ToolResultWindow);

        await author.Agents.SaveDraftVersionAsync(agentId, AgentDraft() with { ToolResultWindow = 0 }, default);
        Assert.Equal(0, (await author.AgentReader.GetVersionAsync(tenantId, versionId, default))!.ToolResultWindow);
        await author.Agents.SaveDraftVersionAsync(agentId, AgentDraft() with { ToolResultWindow = 50 }, default);
        Assert.Equal(50, (await author.AgentReader.GetVersionAsync(tenantId, versionId, default))!.ToolResultWindow);
        await author.Agents.SaveDraftVersionAsync(agentId, AgentDraft(), default);
        Assert.Null((await author.AgentReader.GetVersionAsync(tenantId, versionId, default))!.ToolResultWindow);
    }

    /// <summary>A window below 0 or above 50 is a validation error and nothing is saved.</summary>
    [Theory]
    [InlineData(-1)]
    [InlineData(51)]
    public async Task VersionWindow_OutOfRange_IsRefusedOnSave(int window)
    {
        var (_, _, author) = await NewTenantAsync();
        var agentId = await author.Agents.CreateAgentAsync(new CreateAgentRequest(null, FixedTestData.UniqueName("agent"), null), default);

        var ex = await Assert.ThrowsAsync<AgentCatalogValidationException>(() => author.Agents.SaveDraftVersionAsync(agentId, AgentDraft() with { ToolResultWindow = window }, default));

        Assert.Contains("ToolResultWindow", ex.Message);
        Assert.Equal(0, await ScalarAsync("SELECT COUNT(*) FROM agents.AgentVersions WHERE AgentId = @A", ("@A", agentId)));
    }

    /// <summary>The tenant default is null with no row; it is stored, read back, reset by a save without it, validated, and isolated per tenant.</summary>
    [Fact]
    public async Task TenantWindow_IsStoredReadResetValidatedAndIsolated()
    {
        var (tenantId, admin, _) = await NewTenantAsync();
        var (otherTenantId, _, _) = await NewTenantAsync(HeldOtherTenant);
        var settings = SettingsService();

        Assert.Null((await settings.GetAsync(tenantId, default)).ToolResultWindow);

        var saved = await settings.SetAsync(tenantId, 8, 32, admin.UserId, default, toolResultWindow: 5);
        Assert.Equal(5, saved.ToolResultWindow);
        Assert.Equal(5, (await settings.GetAsync(tenantId, default)).ToolResultWindow);
        Assert.Null((await settings.GetAsync(otherTenantId, default)).ToolResultWindow);

        await settings.SetAsync(tenantId, 8, 32, admin.UserId, default, toolResultWindow: 0);
        Assert.Equal(0, (await settings.GetAsync(tenantId, default)).ToolResultWindow);

        await settings.SetAsync(tenantId, 8, 32, admin.UserId, default);
        Assert.Null((await settings.GetAsync(tenantId, default)).ToolResultWindow);

        var bad = await Assert.ThrowsAsync<AgentCatalogValidationException>(() => settings.SetAsync(tenantId, 8, 32, admin.UserId, default, toolResultWindow: 51));
        Assert.Contains("ToolResultWindow", bad.Message);
    }

    /// <summary>Raw SQL: the CHECKs refuse -1 and 51 on both tables; a Published version's window cannot change, and a publish cannot alter it.</summary>
    [Fact]
    public async Task Sql_ChecksAndPublishedImmutability_HoldForTheWindow()
    {
        var tenantId = await HeldTenantAsync();
        var user = HeldUser(6);
        var agentId = Guid.NewGuid();
        var versionId = Guid.NewGuid();
        await ExecAsync("INSERT INTO agents.Agents (AgentId, TenantId, Name, OwnerUserId) VALUES (@A, @T, @N, @U);", ("@A", agentId), ("@T", tenantId), ("@N", FixedTestData.UniqueName("win")), ("@U", user));
        TrackAgent(agentId);
        await ExecAsync(
            @"INSERT INTO agents.AgentVersions (AgentVersionId, AgentId, VersionNumber, Status, SystemInstructions, ModelAlias, MaxIterations, MaxContextTokens, AuthoredBy, ToolResultWindow)
              VALUES (@V, @A, 1, 'Draft', 'hello', 'standard', 5, 1000, @U, 4);",
            ("@V", versionId), ("@A", agentId), ("@U", user));

        foreach (var bad in new[] { -1, 51 })
        {
            await Assert.ThrowsAsync<SqlException>(() => ExecAsync("UPDATE agents.AgentVersions SET ToolResultWindow = @W WHERE AgentVersionId = @V;", ("@W", bad), ("@V", versionId)));
            await Assert.ThrowsAsync<SqlException>(() => ExecAsync("INSERT INTO agents.TenantAgentSettings (TenantId, MaxToolCallsPerResponse, MaxToolCallsPerNode, ToolResultWindow) VALUES (@T, 8, 32, @W);", ("@T", tenantId), ("@W", bad)));
        }

        var publishWithChange = await Assert.ThrowsAsync<SqlException>(() => ExecAsync(
            "UPDATE agents.AgentVersions SET Status = 'Published', PublishedBy = @U, PublishedAt = SYSUTCDATETIME(), ToolResultWindow = 5 WHERE AgentVersionId = @V;", ("@U", user), ("@V", versionId)));
        Assert.Equal(50322, publishWithChange.Number);
        var publishDroppingIt = await Assert.ThrowsAsync<SqlException>(() => ExecAsync(
            "UPDATE agents.AgentVersions SET Status = 'Published', PublishedBy = @U, PublishedAt = SYSUTCDATETIME(), ToolResultWindow = NULL WHERE AgentVersionId = @V;", ("@U", user), ("@V", versionId)));
        Assert.Equal(50322, publishDroppingIt.Number);

        await ExecAsync("UPDATE agents.AgentVersions SET Status = 'Published', PublishedBy = @U, PublishedAt = SYSUTCDATETIME() WHERE AgentVersionId = @V;", ("@U", user), ("@V", versionId));
        var frozen = await Assert.ThrowsAsync<SqlException>(() => ExecAsync("UPDATE agents.AgentVersions SET ToolResultWindow = 9 WHERE AgentVersionId = @V;", ("@V", versionId)));
        Assert.Equal(50321, frozen.Number);
        Assert.Equal(4, await ScalarAsync("SELECT ToolResultWindow FROM agents.AgentVersions WHERE AgentVersionId = @V;", ("@V", versionId)));
    }
}
