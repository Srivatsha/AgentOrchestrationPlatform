// File: UsageQueryMembershipScaleTests.cs
// build-membership-hardening, "no parameter ceiling": real-database proof that the usage report's allowed-project filter
// (the list of projects a Project Owner may see) has no project-count limit. SqlUsageQueryService used to bind one SQL
// parameter per allowed project and refused more than 1,000 with an ArgumentException; SQL Server itself fails a command
// at about 2,100 parameters. The filter is now ONE JSON array parameter read by OPENJSON. One throwaway tenant: an owner
// in 2,300 projects (set-based seed), a ledger row in a member project and one in the non-member project; the report
// restricted to the 2,300 allowed projects must succeed and return the member project's row only.

using AgentPlatform.LlmGateway.Application.Models;
using AgentPlatform.LlmGateway.Domain.Enums;
using AgentPlatform.LlmGateway.Infrastructure.Persistence;

using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

using Xunit;

namespace AgentPlatform.LlmGateway.Tests.Integration;

/// <summary>SqlUsageQueryService with more than 2,100 allowed projects; see this file's header.</summary>
public sealed class UsageQueryMembershipScaleTests : IClassFixture<LlmKeysFixture>
{
    private static readonly DateOnly Day = new(2030, 3, 10);

    /// <summary>Creates the class; the fixture supplies the shared database settings.</summary>
    /// <param name="fixture">The shared LLM fixture (unused beyond its static connection settings).</param>
    public UsageQueryMembershipScaleTests(LlmKeysFixture fixture)
    {
        _ = fixture;
    }

    /// <summary>The report limited to 2,300 allowed projects succeeds and contains only the member project's spend.</summary>
    [Fact]
    public async Task Usage_With2300AllowedProjects_Succeeds_AndExcludesTheNonMemberProject()
    {
        var (seed, users) = await MassMembershipSeed.CreateAsync(LlmKeysFixture.ConnectionString, "Project Owner");
        var owner = users["Project Owner"];
        try
        {
            await InsertLedgerRowAsync(seed.TenantId, seed.MemberProjectIds[0], owner, 100, 1.0m);
            await InsertLedgerRowAsync(seed.TenantId, seed.NonMemberProjectId, owner, 7000, 70.0m);

            var options = new DbContextOptionsBuilder<CostLedgerDbContext>().UseSqlServer(LlmKeysFixture.ConnectionString).Options;
            var service = new SqlUsageQueryService(new CostLedgerDbContext(options));

            var result = await service.QueryAsync(new UsageQuery(seed.TenantId, Day, Day, null, seed.MemberProjectIds, UsageGroupBy.Project), CancellationToken.None);

            Assert.Single(result.Rows);
            Assert.Equal(seed.MemberProjectIds[0], result.Rows[0].ProjectId);
            Assert.Equal(100, result.TotalPromptTokens);
        }
        finally
        {
            try
            {
                await LlmKeysFixture.ExecuteAsync("DELETE FROM observability.CostLedger WHERE TenantId = @p0", seed.TenantId);
            }
            catch (SqlException)
            {
                // A ledger that refuses deletes keeps the throwaway tenant; harmless.
            }

            await seed.CleanupAsync(new[] { owner });
        }
    }

    /// <summary>Inserts one cost ledger row for a project of the tenant.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="project">The project.</param>
    /// <param name="user">The user the spend is attributed to.</param>
    /// <param name="prompt">Prompt tokens.</param>
    /// <param name="cost">Cost in USD.</param>
    private static Task InsertLedgerRowAsync(Guid tenant, Guid project, Guid user, int prompt, decimal cost) =>
        LlmKeysFixture.ExecuteAsync(
            @"INSERT INTO observability.CostLedger (CostLedgerId, RunId, TenantId, Provider, Model, PromptTokens, CompletionTokens, CostUsd, RecordedAt, ProjectId, UserId)
              VALUES (NEWID(), NULL, @p0, 'anthropic', 'model-a', @p1, 1, @p2, @p3, @p4, @p5)",
            tenant, prompt, cost, Day.ToDateTime(new TimeOnly(12, 0)), project, user);
}
