// File: TenantQuotaServiceRealSchemaTests.cs
// The real cross-chunk integration check: does this library's TenantQuotaService actually read
// the tenancy.TenantQuotas table as build-data-model-migrations (a separate, concurrently
// running Tier 1 chunk) defines it in the shared AgentPlatformDev database? At the time this
// chunk was built, that chunk had not yet created the tenancy schema there (confirmed by
// querying sys.tables/sys.schemas directly). Per this chunk's own instructions, this test is
// written to run for real against the shared database and schema, but skips itself with an
// explicit, honest message when the table does not exist yet, rather than silently passing or
// blocking this chunk's own completion on another chunk's timing. Re-run this test (it requires
// no code change to do so) once build-data-model-migrations reaches Post-Completion: Approved.

using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

using AgentPlatform.MultiTenancy.Infrastructure.Persistence;

using Xunit;

namespace AgentPlatform.MultiTenancy.Tests;

/// <summary>
/// Targets the real, shared <c>AgentPlatformDev</c> database's <c>tenancy.TenantQuotas</c>
/// table - skips with an explicit message if that schema has not been migrated in yet.
/// </summary>
public sealed class TenantQuotaServiceRealSchemaTests
{
    private const string SharedConnectionString =
        @"Server=.\SRI;Database=AgentPlatformDev;Trusted_Connection=True;TrustServerCertificate=True;";

    /// <summary>
    /// If <c>tenancy.TenantQuotas</c> exists in the shared database, reading through
    /// <see cref="TenantQuotaService"/> does not throw for at least querying the shape (no rows
    /// need exist yet for this assertion - it only proves the table/column shape this library
    /// expects actually matches what was migrated).
    /// </summary>
    [SkippableFact]
    public async Task TenantQuotasTable_WhenMigrated_IsReadableWithExpectedShape()
    {
        Skip.IfNot(await TenancyTenantQuotasTableExistsAsync(),
            "tenancy.TenantQuotas does not exist yet in AgentPlatformDev - build-data-model-migrations " +
            "had not landed it at the time this chunk was built. Re-run this test once that chunk " +
            "reaches Post-Completion: Approved.");

        var options = new DbContextOptionsBuilder<TenantQuotaDbContext>().UseSqlServer(SharedConnectionString).Options;
        await using var context = new TenantQuotaDbContext(options);

        // Merely proves the mapped shape (schema/table/column names) matches what was actually
        // migrated - a mismatch here would throw a SqlException naming the missing column/table.
        _ = await context.TenantQuotas.AsNoTracking().Take(1).ToListAsync();
    }

    /// <summary>
    /// Checks, via a direct ADO.NET query against <c>sys.tables</c>/<c>sys.schemas</c>, whether
    /// the real <c>tenancy.TenantQuotas</c> table exists yet in the shared database.
    /// </summary>
    /// <returns><c>true</c> if the table exists; <c>false</c> otherwise.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Open a real connection to the shared AgentPlatformDev database.
    /// 2. Query sys.tables joined to sys.schemas for tenancy.TenantQuotas by name.
    /// 3. Return whether a matching row was found.
    /// </remarks>
    private static async Task<bool> TenancyTenantQuotasTableExistsAsync()
    {
        await using var connection = new SqlConnection(SharedConnectionString);
        await connection.OpenAsync();

        await using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT COUNT(1) FROM sys.tables t JOIN sys.schemas s ON t.schema_id = s.schema_id " +
            "WHERE s.name = 'tenancy' AND t.name = 'TenantQuotas';";

        var count = (int)(await command.ExecuteScalarAsync())!;
        return count > 0;
    }
}
