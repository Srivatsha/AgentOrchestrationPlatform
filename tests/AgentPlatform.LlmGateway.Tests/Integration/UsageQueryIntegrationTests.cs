// File: UsageQueryIntegrationTests.cs
// Real-database tests of SqlUsageQueryService over observability.CostLedger: grouping by project, user,
// model and day; the half-open date range; tenant scoping (another tenant's rows never appear, even with an
// identical shape); and the allowed-project filter a Project Owner is limited to (an empty list returns
// nothing). Rows are inserted directly, with fixed timestamps, so the sums are exact.

using AgentPlatform.LlmGateway.Application.Models;
using AgentPlatform.LlmGateway.Domain.Enums;
using AgentPlatform.LlmGateway.Infrastructure.Persistence;

using Microsoft.EntityFrameworkCore;

using Xunit;

namespace AgentPlatform.LlmGateway.Tests.Integration;

public sealed class UsageQueryIntegrationTests : IClassFixture<LlmKeysFixture>
{
    private static readonly DateOnly Day1 = new(2030, 3, 10);
    private static readonly DateOnly Day2 = new(2030, 3, 11);

    private readonly LlmKeysFixture _fx;

    public UsageQueryIntegrationTests(LlmKeysFixture fixture) => _fx = fixture;

    private static SqlUsageQueryService Service()
    {
        var options = new DbContextOptionsBuilder<CostLedgerDbContext>().UseSqlServer(LlmKeysFixture.ConnectionString).Options;
        return new SqlUsageQueryService(new CostLedgerDbContext(options));
    }

    private static Task InsertAsync(Guid tenant, Guid? project, Guid? user, string model, DateOnly day, int prompt, int completion, decimal cost) =>
        LlmKeysFixture.ExecuteAsync(
            @"INSERT INTO observability.CostLedger (CostLedgerId, RunId, TenantId, Provider, Model, PromptTokens, CompletionTokens, CostUsd, RecordedAt, ProjectId, UserId)
              VALUES (NEWID(), NULL, @p0, 'anthropic', @p1, @p2, @p3, @p4, @p5, @p6, @p7)",
            tenant, model, prompt, completion, cost, day.ToDateTime(new TimeOnly(12, 0)),
            project.HasValue ? project.Value : DBNull.Value, user.HasValue ? user.Value : DBNull.Value);

    private async Task<(Guid Tenant, Guid P1, Guid P2, Guid Other)> SeedAsync()
    {
        var tenant = Guid.NewGuid();
        var other = Guid.NewGuid();
        foreach (var t in new[] { tenant, other })
        {
            await LlmKeysFixture.ExecuteAsync(
                @"INSERT INTO tenancy.Tenants (TenantId, Name, DataResidencyRegion, CreatedAt) VALUES (@p0, @p1, 'us-dev', SYSUTCDATETIME());
                  INSERT INTO tenancy.TenantQuotas (TenantId, MaxActiveRuns, MaxTokensPerDay, MaxCredentialLeasesPerHour) VALUES (@p0, 50, 50000000, 500);",
                t, $"LlmKeys U {t:N}");
        }

        var p1 = Guid.NewGuid();
        var p2 = Guid.NewGuid();
        var po = Guid.NewGuid();
        foreach (var (p, t, n) in new[] { (p1, tenant, "Alpha"), (p2, tenant, "Beta"), (po, other, "Foreign") })
        {
            await LlmKeysFixture.ExecuteAsync(
                "INSERT INTO projects.Projects (ProjectId, TenantId, Name, Description, StatusId, CreatedBy, CreatedAt) VALUES (@p0, @p1, @p2, 'u', 1, @p3, SYSUTCDATETIME())",
                p, t, $"{n} {p:N}", LlmKeysFixture.DevUserId);
        }

        var dev = LlmKeysFixture.DevUserId;
        await InsertAsync(tenant, p1, dev, "model-a", Day1, 100, 10, 1.0m);
        await InsertAsync(tenant, p1, dev, "model-a", Day2, 200, 20, 2.0m);
        await InsertAsync(tenant, p1, dev, "model-b", Day2, 50, 5, 0.5m);
        await InsertAsync(tenant, p2, dev, "model-a", Day1, 1000, 100, 10.0m);
        await InsertAsync(tenant, null, null, "model-a", Day1, 7, 7, 0.07m);
        await InsertAsync(tenant, p1, dev, "model-a", new DateOnly(2030, 4, 1), 9999, 9999, 99m); // outside the range
        await InsertAsync(other, po, dev, "model-a", Day1, 5000, 500, 50.0m); // another tenant
        return (tenant, p1, p2, other);
    }

    private static UsageQuery Query(Guid tenant, UsageGroupBy groupBy, Guid? project = null, IReadOnlyCollection<Guid>? allowed = null) =>
        new(tenant, Day1, Day2, project, allowed, groupBy);

    /// <summary>Grouping by project sums each project; unattributed rows form their own null-project row; the range and tenant bound the data.</summary>
    [Fact]
    public async Task GroupByProject_SumsPerProject_WithinRangeAndTenant()
    {
        var (tenant, p1, p2, _) = await SeedAsync();

        var result = await Service().QueryAsync(Query(tenant, UsageGroupBy.Project), CancellationToken.None);

        var one = result.Rows.Single(r => r.ProjectId == p1);
        Assert.Equal(350, one.PromptTokens);
        Assert.Equal(35, one.CompletionTokens);
        Assert.Equal(3.5m, one.CostUsd);
        Assert.Equal(3, one.CallCount);
        Assert.StartsWith("Alpha", one.ProjectName);
        Assert.Equal(1000, result.Rows.Single(r => r.ProjectId == p2).PromptTokens);
        Assert.Equal(7, result.Rows.Single(r => r.ProjectId is null).PromptTokens);
        Assert.Equal(3, result.Rows.Count);
        Assert.Equal(350 + 1000 + 7, result.TotalPromptTokens);
        Assert.Equal(5, result.TotalCallCount);
    }

    /// <summary>Grouping by model and day separates rows and carries the dimension values.</summary>
    [Fact]
    public async Task GroupByModelAndDay_SeparatesRows()
    {
        var (tenant, p1, _, _) = await SeedAsync();

        var result = await Service().QueryAsync(Query(tenant, UsageGroupBy.Model | UsageGroupBy.Day, project: p1), CancellationToken.None);

        Assert.Equal(3, result.Rows.Count);
        var modelADay2 = result.Rows.Single(r => r.Model == "model-a" && r.Day == Day2);
        Assert.Equal("anthropic", modelADay2.Provider);
        Assert.Equal(200, modelADay2.PromptTokens);
        Assert.All(result.Rows, r => Assert.Null(r.ProjectId));
    }

    /// <summary>Grouping by user returns the display name; the unattributed row has no user.</summary>
    [Fact]
    public async Task GroupByUser_ReturnsDisplayName()
    {
        var (tenant, _, _, _) = await SeedAsync();

        var result = await Service().QueryAsync(Query(tenant, UsageGroupBy.User), CancellationToken.None);

        var dev = result.Rows.Single(r => r.UserId == LlmKeysFixture.DevUserId);
        Assert.False(string.IsNullOrWhiteSpace(dev.UserDisplayName));
        Assert.Equal(1350, dev.PromptTokens);
        Assert.Single(result.Rows, r => r.UserId is null);
    }

    /// <summary>A Project Owner's allowed list restricts the report to those projects; an empty list returns nothing; another tenant's project returns nothing.</summary>
    [Fact]
    public async Task AllowedProjects_RestrictTheReport()
    {
        var (tenant, p1, p2, other) = await SeedAsync();
        var service = Service();

        var onlyP1 = await service.QueryAsync(Query(tenant, UsageGroupBy.Project, allowed: new[] { p1 }), CancellationToken.None);
        Assert.Equal(p1, Assert.Single(onlyP1.Rows).ProjectId);

        var none = await service.QueryAsync(Query(tenant, UsageGroupBy.Project, allowed: Array.Empty<Guid>()), CancellationToken.None);
        Assert.Empty(none.Rows);
        Assert.Equal(0, none.TotalCallCount);

        // A project that is in the tenant but not in the allowed list returns nothing (filters combine with AND).
        var notAllowed = await service.QueryAsync(Query(tenant, UsageGroupBy.Project, project: p2, allowed: new[] { p1 }), CancellationToken.None);
        Assert.Empty(notAllowed.Rows);

        // Another tenant's project id, even when listed as allowed, returns nothing for this tenant: the tenant predicate always applies.
        var foreignProject = await LlmKeysFixture.ScalarAsync<Guid>("SELECT TOP 1 ProjectId FROM observability.CostLedger WHERE TenantId = @p0 AND ProjectId IS NOT NULL", other);
        var foreign = await service.QueryAsync(Query(tenant, UsageGroupBy.Project, allowed: new[] { foreignProject }), CancellationToken.None);
        Assert.Empty(foreign.Rows);
    }

    /// <summary>The other tenant's usage is never counted, and a query as that tenant sees only its own rows.</summary>
    [Fact]
    public async Task Tenant_SeesOnlyItsOwnRows()
    {
        var (tenant, _, _, other) = await SeedAsync();

        var asOther = await Service().QueryAsync(Query(other, UsageGroupBy.None), CancellationToken.None);
        var asTenant = await Service().QueryAsync(Query(tenant, UsageGroupBy.None), CancellationToken.None);

        Assert.Equal(5000, Assert.Single(asOther.Rows).PromptTokens);
        Assert.Equal(1357, Assert.Single(asTenant.Rows).PromptTokens);
    }
}
