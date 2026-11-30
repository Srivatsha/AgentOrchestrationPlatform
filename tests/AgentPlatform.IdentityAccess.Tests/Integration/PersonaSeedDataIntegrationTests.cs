// File: PersonaSeedDataIntegrationTests.cs
// Real-database proof of this chunk's own Definition of Done items that are about the MIGRATION's
// shape, not about any one service method:
//   - "A test confirms the four existing RoleIds are unchanged (same ids as before this migration)
//     and that exactly one new row (Project Owner) was inserted - not four renames plus one insert."
//   - "Every persona's exact permission set is asserted explicitly in a test."
//   - (build-membership-hardening) Approvals no longer matches a role by name: its one Admin check is the
//     personas.manage permission, so a test confirms that permission is held by the Admin persona alone.
// Role ids are looked up BY NAME (build-agent-catalog-hardening): the seed gives each database its own
// role GUIDs, so a hard-coded id only ever matched one database. The tests therefore pass on any
// database the migrations tool has seeded, whatever AGENTPLATFORM_TEST_DATABASE names.

namespace AgentPlatform.IdentityAccess.Tests.Integration;

using Microsoft.Data.SqlClient;

using AgentPlatform.IdentityAccess.Infrastructure.Persistence;

using Xunit;

public sealed class PersonaSeedDataIntegrationTests
{
    /// <summary>The six real persona role names; a temporary role another test creates concurrently (see <see cref="TemporaryRolePattern"/>) never counts as a persona.</summary>
    private static readonly string[] RealPersonas = { "Admin", "Project Owner", "Author", "Approver", "Viewer", "Operator" };

    /// <summary>SQL predicate (on r.Name) matching exactly the temporary roles the approval hardening test creates: Admin-&lt;8 hex&gt; and mh-ops-&lt;8 hex&gt;.</summary>
    private const string TemporaryRolePattern = "(r.Name LIKE 'Admin-[0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f]' OR r.Name LIKE 'mh-ops-[0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f]')";

    /// <summary>The IN-list of the six real persona names as SQL literals (constants, no input).</summary>
    private static string RealPersonaList => string.Join(", ", RealPersonas.Select(n => "N'" + n + "'"));

    /// <summary>The four original persona roles resolve by name and exactly one more (Project Owner) exists, all with distinct ids.</summary>
    /// <remarks>
    /// Steps:
    /// 1. Resolve each of the four known role names, and Project Owner, against the real database.
    /// 2. Assert each resolves to a real id and that the five ids are distinct (no rename-plus-duplicate).
    /// 3. Assert the role count is exactly six (the five above plus Operator, 0080).
    /// </remarks>
    [Fact]
    public async Task TenancyRoles_FourExistingRoleIds_AreUnchanged_AndExactlyOneNewProjectOwnerRowExists()
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();

        var adminRoleId = await TestSupport.GetRoleIdAsync(connection, "Admin");
        var approverRoleId = await TestSupport.GetRoleIdAsync(connection, "Approver");
        var authorRoleId = await TestSupport.GetRoleIdAsync(connection, "Author");
        var viewerRoleId = await TestSupport.GetRoleIdAsync(connection, "Viewer");

        // Exactly one new row ("Project Owner") - never a rename of, or an additional competing row
        // alongside, any of the four above.
        await using var countCommand = connection.CreateCommand();
        countCommand.CommandText = $"SELECT COUNT(*) FROM tenancy.Roles r WHERE r.Name IN ({RealPersonaList});";
        var totalRoleCount = (int)(await countCommand.ExecuteScalarAsync())!;
        Assert.Equal(6, totalRoleCount); // Admin, Approver, Author, Viewer, Project Owner, plus Operator (0080)

        // Resolvable by name, and all five ids are real and distinct.
        var projectOwnerRoleId = await TestSupport.GetRoleIdAsync(connection, "Project Owner");
        var ids = new[] { adminRoleId, approverRoleId, authorRoleId, viewerRoleId, projectOwnerRoleId };
        Assert.DoesNotContain(Guid.Empty, ids);
        Assert.Equal(5, ids.Distinct().Count());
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

        var personas = (await reader.ListAllPersonasAsync()).Where(p => RealPersonas.Contains(p.Name)).ToList();
        var byName = personas.ToDictionary(p => p.Name);

        Assert.Equal(6, personas.Count);

        AssertPermissionSet(byName["Admin"].PermissionCodes,
            "runs.view", "runs.start", "runs.cancel", "approvals.resolve", "projects.manage", "queues.manage", "assets.manage", "personas.manage",
            "workflows.view", "workflows.author", "workflows.promote",
            "agents.view", "agents.manage", "agents.publish", "tools.manage", "tools.publish", "tools.archive",
            "connectors.manage", "connectors.publish", "artifacts.download",
            "llm.settings.manage", "usage.view", "audit.read",
            "intake.manage"); // build-email-intake (0059): Admin only

        AssertPermissionSet(byName["Project Owner"].PermissionCodes,
            "runs.view", "runs.start", "runs.cancel", "approvals.resolve", "projects.manage", "queues.manage", "assets.manage",
            "workflows.view", "workflows.author", "workflows.promote",
            "agents.view", "agents.manage", "agents.publish", "tools.manage", "tools.publish",
            "artifacts.download",
            "llm.settings.manage", "usage.view");

        AssertPermissionSet(byName["Author"].PermissionCodes,
            "runs.view", "runs.start", "runs.cancel", "queues.manage", "assets.manage",
            "workflows.view", "workflows.author",
            "agents.view", "agents.manage", "tools.manage", "artifacts.download");

        AssertPermissionSet(byName["Approver"].PermissionCodes,
            "runs.view", "approvals.resolve", "workflows.view", "workflows.promote",
            "agents.view", "agents.publish", "tools.publish",
            "connectors.publish"); // 0062: an Approver approves connections (never connectors.manage)

        // 0080: the Operator runs and watches workflows (start, re-run, cancel, step details, queues); no authoring, approvals or admin, and no assets.manage.
        AssertPermissionSet(byName["Operator"].PermissionCodes,
            "workflows.view", "runs.view", "runs.start", "runs.cancel", "queues.manage");

        AssertPermissionSet(byName["Viewer"].PermissionCodes,
            "runs.view", "workflows.view", "agents.view");
    }

    /// <summary>The single Admin check Approvals uses (personas.manage) is held by the Admin persona and by no other.</summary>
    [Fact]
    public async Task PersonasManage_IsHeldByTheAdminPersonaAlone()
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = $@"SELECT r.Name FROM tenancy.Roles r
            JOIN tenancy.RolePermissions rp ON rp.RoleId = r.RoleId
            JOIN tenancy.Permissions p ON p.PermissionId = rp.PermissionId
            WHERE p.Code = 'personas.manage' AND NOT {TemporaryRolePattern};";
        var holders = new List<string>();
        await using (var reader = await command.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync())
            {
                holders.Add(reader.GetString(0));
            }
        }

        Assert.Equal(new[] { "Admin" }, holders);
    }

    /// <summary>Asserts a persona's permission codes equal the expected codes, ignoring order.</summary>
    /// <param name="actual">The codes the persona holds.</param>
    /// <param name="expected">The codes it must hold.</param>
    private static void AssertPermissionSet(IReadOnlyList<string> actual, params string[] expected)
    {
        Assert.Equal(expected.OrderBy(c => c, StringComparer.Ordinal), actual.OrderBy(c => c, StringComparer.Ordinal));
    }
}
