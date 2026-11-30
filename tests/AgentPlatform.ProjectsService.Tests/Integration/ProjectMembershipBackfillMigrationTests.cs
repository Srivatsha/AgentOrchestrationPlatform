// File: ProjectMembershipBackfillMigrationTests.cs
// Real-database tests for the data migration *_Projects_MembershipBackfill.sql (build-admin-users,
// phase A) on the migrated database named by AGENTPLATFORM_TEST_DATABASE. The migration only runs once
// in DbUp (and dev-seed projects are created AFTER the schema scripts, so a freshly seeded database has
// none of them backfilled), so each test re-executes the script's own text from the repository inside a
// transaction that is ALWAYS rolled back: the shared database is left exactly as it was, and the test
// proves the script's behaviour against both synthetic fixtures and the real existing rows.
// LEFT (queue step 16): this is a test of the migration itself. It must build its own synthetic tenants, users and
// projects (a migration backfill is proven against rows that have no membership yet, which the fixed tenants must
// never hold), and it does so inside a transaction that is always rolled back, so nothing persists in OwnerTest.

namespace AgentPlatform.ProjectsService.Tests.Integration;

using Microsoft.Data.SqlClient;
using Xunit;

/// <summary>Tests of the project membership backfill migration.</summary>
public sealed class ProjectMembershipBackfillMigrationTests
{
    /// <summary>
    /// Locates the backfill script by walking up from the test binary to the repository root and
    /// globbing for the number-agnostic file name (the Architect may renumber it at merge).
    /// </summary>
    /// <remarks>
    /// Steps:
    /// 1. Walk parent directories until one contains src/DataModel/AgentPlatform.DataModel.Migrations/Scripts/Schema.
    /// 2. Glob *_Projects_MembershipBackfill.sql there and return its text.
    /// </remarks>
    private static string LoadScript()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            var schema = Path.Combine(dir.FullName, "src", "DataModel", "AgentPlatform.DataModel.Migrations", "Scripts", "Schema");
            if (!Directory.Exists(schema)) continue;
            return File.ReadAllText(Directory.GetFiles(schema, "*_Projects_MembershipBackfill.sql").Single());
        }
        throw new InvalidOperationException("Migration scripts folder not found above the test binary.");
    }

    /// <summary>Runs a non-query statement inside the transaction, with optional parameters.</summary>
    /// <param name="c">Open connection.</param>
    /// <param name="t">Active transaction.</param>
    /// <param name="sql">Statement text.</param>
    /// <param name="args">Name/value parameter pairs.</param>
    private static int Exec(SqlConnection c, SqlTransaction t, string sql, params (string, object)[] args)
    {
        using var cmd = new SqlCommand(sql, c, t);
        foreach (var (n, v) in args) cmd.Parameters.AddWithValue(n, v);
        return cmd.ExecuteNonQuery();
    }

    /// <summary>Runs a scalar query inside the transaction.</summary>
    /// <param name="c">Open connection.</param>
    /// <param name="t">Active transaction.</param>
    /// <param name="sql">Query text.</param>
    private static int Scalar(SqlConnection c, SqlTransaction t, string sql)
    {
        using var cmd = new SqlCommand(sql, c, t);
        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    /// <summary>Returns the persona name a (project, user) membership row carries, or null when absent.</summary>
    /// <param name="c">Open connection.</param>
    /// <param name="t">Active transaction.</param>
    /// <param name="project">Project id.</param>
    /// <param name="user">User id.</param>
    private static string? RoleOf(SqlConnection c, SqlTransaction t, Guid project, Guid user)
    {
        using var cmd = new SqlCommand(
            "SELECT r.Name FROM projects.ProjectMembers pm JOIN tenancy.Roles r ON r.RoleId = pm.RoleId WHERE pm.ProjectId = @p AND pm.UserId = @u", c, t);
        cmd.Parameters.AddWithValue("@p", project);
        cmd.Parameters.AddWithValue("@u", user);
        return cmd.ExecuteScalar() as string;
    }

    /// <summary>
    /// Synthetic scenario: two tenants, users with every persona mix, an active and an archived project,
    /// pre-existing member rows. Asserts the persona mapping, that Project Owner is never granted, that
    /// existing rows are untouched, that tenants stay separate, and that a second run inserts nothing.
    /// </summary>
    /// <remarks>
    /// Steps:
    /// 1. Begin a transaction; seed tenants A and B, users (admin+author+owner, approver+viewer, owner-only, no persona, other-tenant),
    ///    an active and an archived project in A, and one project in B.
    /// 2. Pre-insert the owner-only user as Project Owner and the approver as Viewer on the active project.
    /// 3. Run the script; assert each (user, project) persona and that no cross-tenant row exists.
    /// 4. Run it again; assert zero rows inserted. Roll back.
    /// </remarks>
    [Fact]
    public void Backfill_AssignsHighestNonOwnerPersona_KeepsExistingRows_IsIdempotent_AndStaysInTenant()
    {
        using var c = new SqlConnection(TestSupport.ConnectionString);
        c.Open();
        using var t = c.BeginTransaction();
        try
        {
            Guid tenA = Guid.NewGuid(), tenB = Guid.NewGuid();
            Guid admin = Guid.NewGuid(), approver = Guid.NewGuid(), owner = Guid.NewGuid(), none = Guid.NewGuid(), bUser = Guid.NewGuid();
            Guid active = Guid.NewGuid(), archived = Guid.NewGuid(), bProject = Guid.NewGuid();

            foreach (var (ten, name) in new[] { (tenA, "bf-a-"), (tenB, "bf-b-") })
                Exec(c, t, "INSERT INTO tenancy.Tenants (TenantId, Name, DataResidencyRegion) VALUES (@t, @n, 'us-dev')", ("@t", ten), ("@n", name + ten.ToString("N")));
            foreach (var (u, ten) in new[] { (admin, tenA), (approver, tenA), (owner, tenA), (none, tenA), (bUser, tenB) })
            {
                Exec(c, t, "INSERT INTO tenancy.Users (UserId, Email, IdentityProviderSubject, DisplayName) VALUES (@u, @e, @s, 'bf')",
                    ("@u", u), ("@e", $"bf-{u:N}@example.com"), ("@s", $"bf-{u:N}"));
                Exec(c, t, "INSERT INTO tenancy.TenantUsers (TenantId, UserId) VALUES (@t, @u)", ("@t", ten), ("@u", u));
            }

            void Grant(Guid ten, Guid u, string role) => Exec(c, t,
                "INSERT INTO tenancy.TenantUserRoles (TenantId, UserId, RoleId) SELECT @t, @u, RoleId FROM tenancy.Roles WHERE Name = @r",
                ("@t", ten), ("@u", u), ("@r", role));
            Grant(tenA, admin, "Author"); Grant(tenA, admin, "Admin"); Grant(tenA, admin, "Project Owner");
            Grant(tenA, approver, "Approver"); Grant(tenA, approver, "Viewer");
            Grant(tenA, owner, "Project Owner");
            Grant(tenB, bUser, "Admin");

            void Project(Guid id, Guid ten, string name, int status, Guid by) => Exec(c, t,
                "INSERT INTO projects.Projects (ProjectId, TenantId, Name, StatusId, CreatedBy) VALUES (@i, @t, @n, @s, @b)",
                ("@i", id), ("@t", ten), ("@n", name + id.ToString("N")), ("@s", status), ("@b", by));
            Project(active, tenA, "bf-active", 1, admin);
            Project(archived, tenA, "bf-archived", 2, admin);
            Project(bProject, tenB, "bf-b", 1, bUser);

            void Member(Guid p, Guid ten, Guid u, string role) => Exec(c, t,
                "INSERT INTO projects.ProjectMembers (ProjectId, UserId, RoleId, TenantId) SELECT @p, @u, RoleId, @t FROM tenancy.Roles WHERE Name = @r",
                ("@p", p), ("@t", ten), ("@u", u), ("@r", role));
            Member(active, tenA, owner, "Project Owner");
            Member(active, tenA, approver, "Viewer");

            var script = LoadScript();
            Exec(c, t, script);

            Assert.Equal("Project Owner", RoleOf(c, t, active, owner));   // pre-existing owner row untouched
            Assert.Equal("Viewer", RoleOf(c, t, active, approver));        // pre-existing row not upgraded
            Assert.Equal("Viewer", RoleOf(c, t, archived, owner));         // owner-only gets Viewer, never Project Owner
            Assert.Equal("Approver", RoleOf(c, t, archived, approver));
            Assert.Equal("Admin", RoleOf(c, t, active, admin));            // Admin beats Author and Project Owner
            Assert.Equal("Admin", RoleOf(c, t, archived, admin));
            Assert.Equal("Viewer", RoleOf(c, t, active, none));            // no persona gets Viewer
            Assert.Equal("Viewer", RoleOf(c, t, archived, none));
            Assert.Null(RoleOf(c, t, active, bUser));                      // no cross-tenant rows
            Assert.Null(RoleOf(c, t, bProject, admin));
            Assert.Equal("Admin", RoleOf(c, t, bProject, bUser));

            Assert.Equal(0, Scalar(c, t,
                "SELECT COUNT(*) FROM projects.ProjectMembers pm JOIN projects.Projects p ON p.ProjectId = pm.ProjectId WHERE p.TenantId <> pm.TenantId"));

            Assert.Equal(0, Exec(c, t, script));                           // idempotent
        }
        finally
        {
            t.Rollback();
        }
    }

    /// <summary>
    /// Against the real existing data: after the script runs, every (TenantUsers x Projects of the same
    /// tenant) pair has a membership row, no cross-tenant row exists, and every Project Owner row that
    /// exists after the run also existed before it (the backfill never mints an owner).
    /// </summary>
    /// <remarks>
    /// Steps:
    /// 1. Begin a transaction; snapshot the Project Owner rows present before.
    /// 2. Run the script; count missing pairs, cross-tenant rows, and owner rows not in the snapshot.
    /// 3. Assert all three are zero. Roll back, leaving the database unchanged.
    /// </remarks>
    [Fact]
    public void Backfill_OnRealData_CoversEveryTenantUserProjectPair_AndNeverMintsOwners()
    {
        using var c = new SqlConnection(TestSupport.ConnectionString);
        c.Open();
        using var t = c.BeginTransaction();
        try
        {
            Exec(c, t, @"SELECT pm.ProjectId, pm.UserId INTO #OwnersBefore
                         FROM projects.ProjectMembers pm JOIN tenancy.Roles r ON r.RoleId = pm.RoleId WHERE r.Name = 'Project Owner'");
            Exec(c, t, LoadScript());

            Assert.Equal(0, Scalar(c, t,
                @"SELECT COUNT(*) FROM projects.Projects p JOIN tenancy.TenantUsers tu ON tu.TenantId = p.TenantId
                  WHERE NOT EXISTS (SELECT 1 FROM projects.ProjectMembers pm WHERE pm.ProjectId = p.ProjectId AND pm.UserId = tu.UserId)"));
            Assert.Equal(0, Scalar(c, t,
                "SELECT COUNT(*) FROM projects.ProjectMembers pm JOIN projects.Projects p ON p.ProjectId = pm.ProjectId WHERE p.TenantId <> pm.TenantId"));
            Assert.Equal(0, Scalar(c, t,
                @"SELECT COUNT(*) FROM projects.ProjectMembers pm JOIN tenancy.Roles r ON r.RoleId = pm.RoleId
                  WHERE r.Name = 'Project Owner'
                    AND NOT EXISTS (SELECT 1 FROM #OwnersBefore o WHERE o.ProjectId = pm.ProjectId AND o.UserId = pm.UserId)"));
        }
        finally
        {
            t.Rollback();
        }
    }
}
