// File: PersonaSeedDataIntegrationTests.cs
// Real-database proof of this chunk's own Definition of Done items that are about the MIGRATION's
// shape, not about any one service method:
//   - "A test confirms the four existing RoleIds are unchanged (same ids as before this migration)
//     and that exactly one new row (Project Owner) was inserted - not four renames plus one insert."
//   - "Every persona's exact permission set is asserted explicitly in a test."
//   - "A test confirms build-approvals-hitl's existing 'Admin'-keyed OverrideRoleName/
//     EscalationRoleName defaults still resolve correctly against tenancy.Roles after this chunk's
//     migration runs."
// The four RoleId literals below were confirmed live against the real .\SRI/AgentPlatformDev
// database during this chunk's pre-start review (Architect Silver Surfer, 2026-10-02) - this test
// asserts against those exact values, not merely "four rows exist."

namespace AgentPlatform.IdentityAccess.Tests.Integration;

using Microsoft.Data.SqlClient;

using AgentPlatform.ApprovalsHitl.Application.Options;
using AgentPlatform.IdentityAccess.Infrastructure.Persistence;

using Xunit;

public sealed class PersonaSeedDataIntegrationTests
{
    private static readonly Guid AdminRoleId = Guid.Parse("C497DC2A-1164-4A58-8861-96B7AC91C274");
    private static readonly Guid ApproverRoleId = Guid.Parse("04CE6ADC-97B7-40C9-AE22-83BC0796E356");
    private static readonly Guid AuthorRoleId = Guid.Parse("C87CA8E6-F4EC-43ED-A83A-400DE1414E87");
    private static readonly Guid ViewerRoleId = Guid.Parse("0C5CB5D0-78F5-4C46-8F9E-829956416605");

    /// <summary>The four seeded tenancy role ids are unchanged and exactly one new project-owner role row exists.</summary>
    /// <remarks>
    /// Steps:
    /// 1. Resolve each of the four known role names against the real database.
    /// 2. Assert each still has its original id.
    /// 3. Assert the role count grew by exactly one, the project-owner row.
    /// </remarks>
    [Fact]
    public async Task TenancyRoles_FourExistingRoleIds_AreUnchanged_AndExactlyOneNewProjectOwnerRowExists()
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();

        Assert.Equal(AdminRoleId, await TestSupport.GetRoleIdAsync(connection, "Admin"));
        Assert.Equal(ApproverRoleId, await TestSupport.GetRoleIdAsync(connection, "Approver"));
        Assert.Equal(AuthorRoleId, await TestSupport.GetRoleIdAsync(connection, "Author"));
        Assert.Equal(ViewerRoleId, await TestSupport.GetRoleIdAsync(connection, "Viewer"));

        // Exactly one new row ("Project Owner") - never a rename of, or an additional competing row
        // alongside, any of the four above.
        await using var countCommand = connection.CreateCommand();
        countCommand.CommandText = "SELECT COUNT(*) FROM tenancy.Roles;";
        var totalRoleCount = (int)(await countCommand.ExecuteScalarAsync())!;
        Assert.Equal(5, totalRoleCount);

        // Resolvable by name, and distinct from all four pre-existing ids.
        var projectOwnerRoleId = await TestSupport.GetRoleIdAsync(connection, "Project Owner");
        Assert.NotEqual(Guid.Empty, projectOwnerRoleId);
        Assert.DoesNotContain(projectOwnerRoleId, new[] { AdminRoleId, ApproverRoleId, AuthorRoleId, ViewerRoleId });
    }

    /// <summary>Each seeded persona holds exactly the listed permission codes, including the agents and tools codes.</summary>
    /// <remarks>
    /// Steps:
    /// 1. Load every persona with its permission codes.
    /// 2. Assert each persona code set equals the explicit expected list, no more and no fewer.
    /// </remarks>
    [Fact]
    public async Task EveryPersona_ExactPermissionSet_IsAssertedExplicitly()
    {
        await using var db = TestSupport.BuildContext();
        var reader = new EfPersonaDefinitionReader(db);

        var personas = await reader.ListAllPersonasAsync();
        var byName = personas.ToDictionary(p => p.Name);

        Assert.Equal(5, personas.Count);

        AssertPermissionSet(byName["Admin"].PermissionCodes,
            "runs.view", "runs.start", "runs.cancel", "approvals.resolve", "projects.manage", "queues.manage", "assets.manage", "personas.manage",
            "workflows.view", "workflows.author", "workflows.promote",
            "agents.view", "agents.manage", "agents.publish", "tools.manage");

        AssertPermissionSet(byName["Project Owner"].PermissionCodes,
            "runs.view", "runs.start", "runs.cancel", "approvals.resolve", "projects.manage", "queues.manage", "assets.manage",
            "workflows.view", "workflows.author", "workflows.promote",
            "agents.view", "agents.manage", "agents.publish", "tools.manage");

        AssertPermissionSet(byName["Author"].PermissionCodes,
            "runs.view", "runs.start", "runs.cancel", "queues.manage", "assets.manage",
            "workflows.view", "workflows.author",
            "agents.view", "agents.manage", "tools.manage");

        AssertPermissionSet(byName["Approver"].PermissionCodes,
            "runs.view", "approvals.resolve", "workflows.view", "workflows.promote",
            "agents.view", "agents.publish");

        AssertPermissionSet(byName["Viewer"].PermissionCodes,
            "runs.view", "workflows.view", "agents.view");
    }

    /// <summary>The Approvals service's default role names still resolve to the unchanged Admin role id.</summary>
    [Fact]
    public async Task ApprovalsHitlOptions_DefaultRoleNames_StillResolve_AgainstTheUnchangedAdminRoleId()
    {
        // Genuine cross-check against the real ApprovalsHitlOptions type (not a hardcoded "Admin"
        // string asserted against itself) - proves this chunk's migration never orphans
        // build-approvals-hitl's own literal-"Admin"-keyed defaults.
        var defaults = new ApprovalsHitlOptions();
        Assert.Equal("Admin", defaults.OverrideRoleName);
        Assert.Equal("Admin", defaults.EscalationRoleName);

        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();

        var resolvedRoleId = await TestSupport.GetRoleIdAsync(connection, defaults.OverrideRoleName);
        Assert.Equal(AdminRoleId, resolvedRoleId);
    }

    /// <summary>Asserts a persona's permission codes equal the expected codes, ignoring order.</summary>
    /// <param name="actual">The codes the persona holds.</param>
    /// <param name="expected">The codes it must hold.</param>
    private static void AssertPermissionSet(IReadOnlyList<string> actual, params string[] expected)
    {
        Assert.Equal(expected.OrderBy(c => c, StringComparer.Ordinal), actual.OrderBy(c => c, StringComparer.Ordinal));
    }
}
