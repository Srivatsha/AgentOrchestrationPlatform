// File: ConnectorOperationCatalogStoreTests.cs
// Real-database tests of the connector operations catalog reads (build-connector-operations-catalog): the real
// EfConnectorCatalogStore and the real ConnectorOperationCatalogService over the migrated test database (migration 0044's
// Planned seed plus the HttpApi 'request' row arranged by ConnectorCatalogTestSeed): summaries with counts and platform features, category/status/search filters, LIKE-wildcard escaping, ordering, the
// unknown-connector null, and the service's filter validation.

using AgentPlatform.AgentToolkit.Application.Dtos;
using AgentPlatform.AgentToolkit.Application.Services;
using AgentPlatform.AgentToolkit.Domain.Enums;
using AgentPlatform.AgentToolkit.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace AgentPlatform.AgentToolkit.Tests.Persistence;

/// <summary>Reads of the operations catalog through the real store and service; see the file header.</summary>
public sealed class ConnectorOperationCatalogStoreTests
{
    private static readonly string ConnectionString = TestDatabase.ConnectionString();

    private static (EfConnectorCatalogStore Store, ConnectorOperationCatalogService Service, AgentToolkitDbContext Context) Build()
    {
        var context = new AgentToolkitDbContext(new DbContextOptionsBuilder<AgentToolkitDbContext>().UseSqlServer(ConnectionString).Options);
        var store = new EfConnectorCatalogStore(context);
        return (store, new ConnectorOperationCatalogService(store), context);
    }

    /// <summary>The summaries carry exact seeded counts, available plus planned equal total, and the platform features come from ConnectorCapabilities.</summary>
    [Fact]
    public async Task ListSummaries_HasCountsAndPlatformFeatures()
    {
        await ConnectorCatalogTestSeed.EnsureHttpApiRequestOperationAsync(ConnectionString); // HttpApi registers itself at Runner start; arrange its row
        var (store, _, context) = Build();
        await using var _c = context;

        var summaries = await store.ListSummariesAsync(CancellationToken.None);

        var http = summaries.Single(s => s.ConnectorType == "HttpApi");
        Assert.Equal((1, 1, 0), (http.TotalOperations, http.AvailableOperations, http.PlannedOperations)); // request only: the internal 'definition' entry is not counted
        var browser = summaries.Single(s => s.ConnectorType == "BrowserAutomation");
        Assert.Equal(34, browser.TotalOperations); Assert.Contains((browser.AvailableOperations, browser.PlannedOperations), new[] { (0, 34), (24, 10) }); // 24 once a Runner with the Browser engine registered
        Assert.Equal(new[] { "FileUpload", "ScreenRecording", "Screenshot" }, browser.PlatformFeatures.ToArray());
        Assert.Equal(2, summaries.Single(s => s.ConnectorType == "Slack").TotalOperations);
        Assert.All(summaries, s => Assert.Equal(s.TotalOperations, s.AvailableOperations + s.PlannedOperations));
        Assert.Equal(summaries.Select(s => s.DisplayName).OrderBy(n => n, StringComparer.OrdinalIgnoreCase), summaries.Select(s => s.DisplayName));
    }

    /// <summary>Each filter narrows the set; filters combine with AND; the order is the catalog's display order and stable.</summary>
    [Fact]
    public async Task GetOperations_FiltersByCategoryStatusAndSearch()
    {
        await ConnectorCatalogTestSeed.EnsureHttpApiRequestOperationAsync(ConnectionString); // HttpApi registers itself at Runner start; arrange its row
        var (store, _, context) = Build();
        await using var _c = context;
        var none = new ConnectorOperationFilter(null, null, null);

        var all = (await store.GetOperationsAsync("BrowserAutomation", none, CancellationToken.None))!;
        Assert.Equal(34, all.Count);
        Assert.Equal(all.Select(o => (o.SortOrder, o.OperationKey)).OrderBy(x => x.SortOrder).ThenBy(x => x.OperationKey, StringComparer.Ordinal), all.Select(o => (o.SortOrder, o.OperationKey)));

        var highRisk = (await store.GetOperationsAsync("BrowserAutomation", new ConnectorOperationFilter("High risk", null, null), CancellationToken.None))!;
        Assert.Equal(3, highRisk.Count);
        Assert.All(highRisk, o => Assert.Equal(ConnectorOperationRisk.High, o.Risk));

        Assert.Contains((await store.GetOperationsAsync("BrowserAutomation", new ConnectorOperationFilter(null, ConnectorOperationStatus.Available, null), CancellationToken.None))!.Count, new[] { 0, 24 });
        var planned = (await store.GetOperationsAsync("BrowserAutomation", new ConnectorOperationFilter(null, ConnectorOperationStatus.Planned, null), CancellationToken.None))!;
        Assert.Contains(planned.Count, new[] { 34, 10 });

        var combined = (await store.GetOperationsAsync("BrowserAutomation", new ConnectorOperationFilter("High risk", ConnectorOperationStatus.Planned, "javascript"), CancellationToken.None))!;
        Assert.Equal("inject_javascript", Assert.Single(combined).OperationKey);

        var httpOperations = (await store.GetOperationsAsync("HttpApi", none, CancellationToken.None))!;
        Assert.Equal(new[] { "request" }, httpOperations.Select(o => o.OperationKey).ToArray()); // the internal 'definition' entry is never listed
        Assert.All(httpOperations, o => Assert.False(o.IsInternal));
        var request = httpOperations[0];
        Assert.Equal(ConnectorOperationStatus.Available, request.Status);
        Assert.Equal("request", request.OperationKey);
        Assert.Equal(ConnectorOperationSideEffect.Write, request.SideEffect);
    }


    /// <summary>LIKE wildcards and brackets in the search text match literally; a key fragment with an underscore finds only that.</summary>
    [Theory]
    [InlineData("%", 0)]
    [InlineData("c_ick", 0)]
    [InlineData("[a-z]", 0)]
    [InlineData("\\", 0)]
    [InlineData("type_into", 1)]
    public async Task Search_IsLiteral(string text, int expected)
    {
        var (store, _, context) = Build();
        await using var _c = context;

        var found = await store.GetOperationsAsync("BrowserAutomation", new ConnectorOperationFilter(null, null, text), CancellationToken.None);

        Assert.True(found!.Count >= expected);
        if (expected == 0)
        {
            Assert.Empty(found);
        }
        else
        {
            Assert.Contains(found, o => o.OperationKey == "type_into");
        }
    }

    /// <summary>An unknown connector type is null (the API answers 404), not an empty list.</summary>
    [Fact]
    public async Task UnknownConnector_ReturnsNull()
    {
        var (store, _, context) = Build();
        await using var _c = context;

        Assert.Null(await store.GetOperationsAsync("NoSuchConnector", new ConnectorOperationFilter(null, null, null), CancellationToken.None));
    }

    /// <summary>The service parses status text case-insensitively and refuses an unknown status or an over-long search before touching the database.</summary>
    [Fact]
    public async Task Service_ValidatesFilters()
    {
        await ConnectorCatalogTestSeed.EnsureHttpApiRequestOperationAsync(ConnectionString); // HttpApi registers itself at Runner start; arrange its row
        var (_, service, context) = Build();
        await using var _c = context;

        Assert.Contains((await service.ListOperationsAsync("BrowserAutomation", " ", "planned", null, CancellationToken.None))!.Count, new[] { 34, 10 });
        await Assert.ThrowsAsync<ArgumentException>(() => service.ListOperationsAsync("HttpApi", null, "Maybe", null, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => service.ListOperationsAsync("HttpApi", null, "7", null, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => service.ListOperationsAsync("HttpApi", null, null, new string('x', ConnectorOperationCatalogService.MaxSearchLength + 1), CancellationToken.None));
        Assert.Single((await service.ListOperationsAsync("HttpApi", null, "Available", "  request  ", CancellationToken.None))!);
    }
}
