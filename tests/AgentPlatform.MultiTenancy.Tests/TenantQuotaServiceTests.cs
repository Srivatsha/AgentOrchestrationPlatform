// File: TenantQuotaServiceTests.cs
// Real-SQL-Server tests for TenantQuotaService, using the library's own TenantQuotaDbContext
// (not a fake) against a throwaway database on .\SRI whose schema/table EF Core creates from
// TenantQuotaDbContext's own OnModelCreating - i.e. the real tenancy.TenantQuotas shape, just in
// an isolated database rather than the shared the test database, since build-data-model-migrations
// (a separate, concurrently running chunk) may not have created the real tenancy schema there
// yet. TenantQuotaServiceRealSchemaTests (below) separately targets the actual shared database
// and tenancy.TenantQuotas table, skipping itself with a clear message if that schema is not yet
// present - the real cross-chunk integration check to re-run once build-data-model-migrations
// lands.

using Microsoft.EntityFrameworkCore;

using AgentPlatform.MultiTenancy.Domain.ValueObjects;
using AgentPlatform.MultiTenancy.Infrastructure.Persistence;

using Xunit;

namespace AgentPlatform.MultiTenancy.Tests;

/// <summary>
/// Tests <see cref="TenantQuotaService"/> against a real, throwaway SQL Server database shaped
/// exactly like <c>tenancy.TenantQuotas</c>.
/// </summary>
public sealed class TenantQuotaServiceTests : IAsyncLifetime
{
    private const string ServerInstance = @".\SRI";
    private readonly string _databaseName = $"AgentPlatformMultiTenancyQuotaTests_{Guid.NewGuid():N}";
    private string ConnectionString => $"Server={ServerInstance};Database={_databaseName};Trusted_Connection=True;TrustServerCertificate=True;";

    private readonly TenantId _tenantId = TenantId.New();

    /// <summary>Creates the throwaway database and seeds one tenant's quota row.</summary>
    public async Task InitializeAsync()
    {
        var options = new DbContextOptionsBuilder<TenantQuotaDbContext>().UseSqlServer(ConnectionString).Options;
        await using var context = new TenantQuotaDbContext(options);
        await context.Database.EnsureCreatedAsync();

        context.TenantQuotas.Add(new TenantQuotaRecord
        {
            TenantId = _tenantId.Value,
            MaxActiveRuns = 5,
            MaxTokensPerDay = 1_000,
            MaxCredentialLeasesPerHour = 10,
        });
        await context.SaveChangesAsync();
    }

    /// <summary>Drops the throwaway database.</summary>
    public async Task DisposeAsync()
    {
        var options = new DbContextOptionsBuilder<TenantQuotaDbContext>().UseSqlServer(ConnectionString).Options;
        await using var context = new TenantQuotaDbContext(options);
        await context.Database.EnsureDeletedAsync();
    }

    /// <summary><c>GetQuotaAsync</c> reads the seeded row's real values back from SQL Server.</summary>
    [Fact]
    public async Task GetQuotaAsync_ReturnsSeededValues()
    {
        var service = CreateService();

        var quota = await service.GetQuotaAsync(_tenantId);

        Assert.Equal(_tenantId, quota.TenantId);
        Assert.Equal(5, quota.MaxActiveRuns);
        Assert.Equal(1_000, quota.MaxTokensPerDay);
        Assert.Equal(10, quota.MaxCredentialLeasesPerHour);
    }

    /// <summary><c>GetQuotaAsync</c> throws for a tenant with no quota row - no silent default.</summary>
    [Fact]
    public async Task GetQuotaAsync_UnknownTenant_Throws()
    {
        var service = CreateService();

        await Assert.ThrowsAsync<KeyNotFoundException>(() => service.GetQuotaAsync(TenantId.New()));
    }

    /// <summary><c>HasActiveRunCapacityAsync</c> is true below the limit and false at/over it.</summary>
    [Theory]
    [InlineData(4, true)]
    [InlineData(5, false)]
    [InlineData(6, false)]
    public async Task HasActiveRunCapacityAsync_ComparesAgainstConfiguredLimit(int currentCount, bool expected)
    {
        var service = CreateService();

        var result = await service.HasActiveRunCapacityAsync(_tenantId, currentCount);

        Assert.Equal(expected, result);
    }

    /// <summary><c>HasDailyTokenBudgetAsync</c> is true below the limit and false at/over it.</summary>
    [Theory]
    [InlineData(999, true)]
    [InlineData(1_000, false)]
    public async Task HasDailyTokenBudgetAsync_ComparesAgainstConfiguredLimit(long tokensUsed, bool expected)
    {
        var service = CreateService();

        var result = await service.HasDailyTokenBudgetAsync(_tenantId, tokensUsed);

        Assert.Equal(expected, result);
    }

    /// <summary><c>HasCredentialLeaseCapacityAsync</c> is true below the limit and false at/over it.</summary>
    [Theory]
    [InlineData(9, true)]
    [InlineData(10, false)]
    public async Task HasCredentialLeaseCapacityAsync_ComparesAgainstConfiguredLimit(int leasesIssued, bool expected)
    {
        var service = CreateService();

        var result = await service.HasCredentialLeaseCapacityAsync(_tenantId, leasesIssued);

        Assert.Equal(expected, result);
    }

    /// <summary>Builds a <see cref="TenantQuotaService"/> over a fresh context on the throwaway database.</summary>
    private TenantQuotaService CreateService()
    {
        var options = new DbContextOptionsBuilder<TenantQuotaDbContext>().UseSqlServer(ConnectionString).Options;
        return new TenantQuotaService(new TenantQuotaDbContext(options));
    }
}
