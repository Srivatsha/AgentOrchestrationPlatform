// File: CatalogPagingIntegrationTests.cs
// build-console-pagination: real-database proof that the agent and tool catalog readers cut ONE page inside the SQL query
// (count plus ORDER BY name with OFFSET/FETCH over the same WHERE clause). The fixed Test Isolation tenant (held under its cross-process lock, because a page total counts the
// whole tenant) is seeded set-based with 150 tenant-wide rows, 20 rows in a project and 10 archived rows, all under one unique "tst-" prefix that the test removes again. Page 2
// of size 25 returns exactly 25 rows with the right total, pages do not overlap and follow name order, the page size is capped at 100 by the store, a past-the-end page is
// empty, and the project and archived filters are applied before the count. Published rows that earlier holders of the tenant could not delete stay in it, so every total is
// asserted as "what the tenant held before plus what this test seeded" (the baseline is read under the lock, where nobody else can change it).

using AgentPlatform.AgentCatalog.Application.Models;
using Xunit;
using static AgentPlatform.AgentCatalog.Tests.Integration.CatalogTestSupport;

namespace AgentPlatform.AgentCatalog.Tests.Integration;

/// <summary>Query-level paging of the agent and tool lists; see this file's header.</summary>
public sealed class CatalogPagingIntegrationTests
{
    private const string Numbers = "(SELECT TOP (@Count) ROW_NUMBER() OVER (ORDER BY (SELECT NULL)) AS n FROM sys.all_objects a CROSS JOIN sys.all_objects b) nums";

    /// <summary>Takes the fixed Test Isolation tenant's owner and a project in it (the tenant is held by the caller).</summary>
    /// <returns>The tenant, the owner and the project ids.</returns>
    /// <remarks>Steps: 1. Make sure the fixed data and the HttpApi rows exist. 2. Use Test Isolation and its fixed Admin. 3. Create a uniquely named project (removed with the lock's reset and by id at the end of the process).</remarks>
    private static async Task<(Guid Tenant, Guid User, Guid Project)> SeedTenantAsync()
    {
        await MainTenantAsync();
        var tenant = FixedTestData.TestIsolation;
        var user = FixedTestData.Users.IsolationAdmin;
        var project = await CreateProjectAsync(tenant, user);
        return (tenant, user, project);
    }

    /// <summary>Inserts <paramref name="count"/> agents or tools in one set-based statement.</summary>
    /// <param name="agents">True for agents, false for tools.</param>
    /// <param name="tenant">The tenant.</param>
    /// <param name="user">The agent owner.</param>
    /// <param name="project">The project, or null for tenant-wide rows.</param>
    /// <param name="count">How many rows.</param>
    /// <param name="archived">True to archive the rows.</param>
    /// <param name="prefix">A unique name prefix.</param>
    private static Task SeedAsync(bool agents, Guid tenant, Guid user, Guid? project, int count, bool archived, string prefix) =>
        ExecAsync(agents
            ? $"INSERT INTO agents.Agents (AgentId, TenantId, ProjectId, Name, Description, OwnerUserId, CreatedAt, ArchivedAt) SELECT NEWID(), @T, @P, CONCAT(@Prefix, RIGHT(CONCAT('000', n), 3)), N'd', @U, SYSUTCDATETIME(), CASE WHEN @A = 1 THEN SYSUTCDATETIME() END FROM {Numbers};"
            : $"INSERT INTO agents.Tools (ToolId, TenantId, ProjectId, Name, Description, CreatedAt, ArchivedAt) SELECT NEWID(), @T, @P, CONCAT(@Prefix, RIGHT(CONCAT('000', n), 3)), N'd', SYSUTCDATETIME(), CASE WHEN @A = 1 THEN SYSUTCDATETIME() END FROM {Numbers};",
            ("@Count", count), ("@T", tenant), ("@P", project), ("@Prefix", prefix), ("@U", user), ("@A", archived ? 1 : 0));

    /// <summary>Removes the rows <see cref="SeedAsync"/> inserted under the test's unique prefix (they have no versions, so SQL accepts the delete).</summary>
    /// <param name="agents">True for agents, false for tools.</param>
    /// <param name="tenant">The held tenant.</param>
    /// <param name="prefix">The test's unique name prefix (it also starts with "tst-").</param>
    /// <returns>A task that completes when the rows are gone.</returns>
    private static Task RemoveSeededAsync(bool agents, Guid tenant, string prefix) =>
        ExecAsync(agents
            ? "DELETE FROM agents.Agents WHERE TenantId = @T AND Name LIKE @Like;"
            : "DELETE FROM agents.Tools WHERE TenantId = @T AND Name LIKE @Like;",
            ("@T", tenant), ("@Like", prefix + "%"));

    /// <summary>Agents: page 2 of 25 is 25 rows by name; the total counts only live rows visible for the project filter.</summary>
    /// <remarks>
    /// Steps:
    /// 1. Hold Test Isolation, read the totals it already has (the baseline), then seed 150 tenant-wide, 20 project and 10 archived agents under one unique prefix.
    /// 2. Read the pages and assert every total as the baseline plus the seeded rows.
    /// 3. Remove the seeded rows in a finally block, then release the lock.
    /// </remarks>
    [Fact]
    public async Task Agents_ListPage_Page2Size25_Returns25Rows_FiltersBeforeCount()
    {
        await using var isolation = await FixedTestData.LockAsync(FixedTestData.TestIsolation);
        var (tenant, user, project) = await SeedTenantAsync();
        var reader = ActAs(tenant, user, AdminCodes).AgentReader;
        var baseline = (await reader.ListPageAsync(tenant, null, 1, 25, default)).TotalCount;
        var baselineOtherProject = (await reader.ListPageAsync(tenant, Guid.NewGuid(), 1, 25, default)).TotalCount;
        var prefix = FixedTestData.UniqueName("pg");
        try
        {
            await SeedAsync(true, tenant, user, null, 150, false, prefix + "-w-");
            await SeedAsync(true, tenant, user, project, 20, false, prefix + "-p-");
            await SeedAsync(true, tenant, user, null, 10, true, prefix + "-x-");

            var page1 = await reader.ListPageAsync(tenant, null, 1, 25, default);
            var page2 = await reader.ListPageAsync(tenant, null, 2, 25, default);
            var capped = await reader.ListPageAsync(tenant, null, 1, 1000, default);
            var past = await reader.ListPageAsync(tenant, null, 99, 25, default);
            var otherProject = await reader.ListPageAsync(tenant, Guid.NewGuid(), 1, 25, default);

            Assert.Equal(baseline + 170, page2.TotalCount);
            Assert.Equal(25, page1.Items.Count);
            Assert.Equal(25, page2.Items.Count);
            Assert.Empty(page1.Items.Select(a => a.AgentId).Intersect(page2.Items.Select(a => a.AgentId)));
            Assert.True(string.CompareOrdinal(page1.Items[^1].Name, page2.Items[0].Name) < 0, "name order across pages");
            Assert.Equal(100, capped.Items.Count);
            Assert.Empty(past.Items);
            Assert.Equal(baseline + 170, past.TotalCount);
            Assert.Equal(baselineOtherProject + 150, otherProject.TotalCount);
            Assert.Equal((await reader.ListAsync(tenant, null, default)).Count, page1.TotalCount);
        }
        finally
        {
            await RemoveSeededAsync(true, tenant, prefix);
        }
    }

    /// <summary>Tools: page 2 of 25 is 25 rows by name; archived rows count only when asked for.</summary>
    /// <remarks>
    /// Steps:
    /// 1. Hold Test Isolation, read the totals it already has (the baseline, with and without archived rows), then seed 150 tenant-wide, 20 project and 10 archived tools under one unique prefix.
    /// 2. Read the pages and assert every total as the baseline plus the seeded rows.
    /// 3. Remove the seeded rows in a finally block, then release the lock.
    /// </remarks>
    [Fact]
    public async Task Tools_ListPage_Page2Size25_Returns25Rows_ArchivedFilterBeforeCount()
    {
        await using var isolation = await FixedTestData.LockAsync(FixedTestData.TestIsolation);
        var (tenant, user, project) = await SeedTenantAsync();
        var reader = ActAs(tenant, user, AdminCodes).ToolReader;
        var baseline = (await reader.ListPageAsync(tenant, null, false, 1, 25, default)).TotalCount;
        var baselineWithArchived = (await reader.ListPageAsync(tenant, null, true, 1, 25, default)).TotalCount;
        var prefix = FixedTestData.UniqueName("pg");
        try
        {
            await SeedAsync(false, tenant, user, null, 150, false, prefix + "-w-");
            await SeedAsync(false, tenant, user, project, 20, false, prefix + "-p-");
            await SeedAsync(false, tenant, user, null, 10, true, prefix + "-x-");

            var page1 = await reader.ListPageAsync(tenant, null, false, 1, 25, default);
            var page2 = await reader.ListPageAsync(tenant, null, false, 2, 25, default);
            var capped = await reader.ListPageAsync(tenant, null, false, 1, 1000, default);
            var withArchived = await reader.ListPageAsync(tenant, null, true, 1, 25, default);

            Assert.Equal(baseline + 170, page2.TotalCount);
            Assert.Equal(25, page2.Items.Count);
            Assert.Empty(page1.Items.Select(t => t.ToolId).Intersect(page2.Items.Select(t => t.ToolId)));
            Assert.True(string.CompareOrdinal(page1.Items[^1].Name, page2.Items[0].Name) < 0, "name order across pages");
            Assert.Equal(100, capped.Items.Count);
            Assert.Equal(baselineWithArchived + 180, withArchived.TotalCount);
            Assert.Equal((await reader.ListAsync(tenant, null, false, default)).Count, page1.TotalCount);
        }
        finally
        {
            await RemoveSeededAsync(false, tenant, prefix);
        }
    }
}
