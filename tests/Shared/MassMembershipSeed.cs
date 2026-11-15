// File: MassMembershipSeed.cs
// Shared test seeding for the "no parameter ceiling" proofs (build-membership-hardening). SQL Server fails a
// command that binds more than about 2,100 parameters, so a membership-filtered list that bound one parameter
// per accessible project returned a 500 for a user in about 2,000 or more projects. Every test project that proves
// a list site is safe links this file (see its csproj) and seeds a throwaway tenant whose user is a member of
// MemberProjectCount projects (above the ceiling) plus one project the user is NOT a member of. Rows are written
// with set-based INSERT ... SELECT statements (a few round trips, not thousands), and removed set-based afterwards.
// Callers add their own dependent rows (workflows, runs, tasks) and must delete those before calling CleanupAsync.

using Microsoft.Data.SqlClient;

/// <summary>A throwaway tenant whose users are members of more projects than one SQL command can bind parameters for.</summary>
internal sealed class MassMembershipSeed
{
    /// <summary>Member project count: above the roughly 2,100-parameter ceiling of one SQL Server command.</summary>
    public const int MemberProjectCount = 2300;

    private readonly string _connectionString;

    private bool _ownsTenant;

    private MassMembershipSeed(string connectionString, Guid tenantId, Guid createdBy, IReadOnlyList<Guid> memberProjectIds, Guid nonMemberProjectId)
    {
        _connectionString = connectionString;
        TenantId = tenantId;
        CreatedBy = createdBy;
        MemberProjectIds = memberProjectIds;
        NonMemberProjectId = nonMemberProjectId;
    }

    /// <summary>The throwaway tenant.</summary>
    public Guid TenantId { get; }

    /// <summary>A user of the tenant who created every project and is not a member of any (use as the Admin or author).</summary>
    public Guid CreatedBy { get; }

    /// <summary>The MemberProjectCount projects the seeded members belong to.</summary>
    public IReadOnlyList<Guid> MemberProjectIds { get; }

    /// <summary>One project of the same tenant that none of the seeded users belongs to.</summary>
    public Guid NonMemberProjectId { get; }

    /// <summary>Creates the tenant, a creator user, the projects, and one member row per project for each listed user.</summary>
    /// <param name="connectionString">The test database connection string.</param>
    /// <param name="memberPersonas">The persona names (tenancy.Roles.Name) to create one member user for each; each user is a member of every member project.</param>
    /// <returns>The seed and the member users by persona name.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Insert the tenant and a creator user (with its TenantUsers row).
    /// 2. Insert one user per requested persona (with TenantUsers rows).
    /// 3. Insert MemberProjectCount member projects plus one non-member project in a single set-based statement (numbers from a cross join).
    /// 4. Insert a member row for every (user, member project) pair in one set-based statement, carrying the user's persona.
    /// 5. Read the project ids back by name prefix.
    /// </remarks>
    public static async Task<(MassMembershipSeed Seed, IReadOnlyDictionary<string, Guid> Users)> CreateAsync(string connectionString, params string[] memberPersonas)
    {
        var tenantId = Guid.NewGuid();
        var creator = Guid.NewGuid();
        var users = memberPersonas.ToDictionary(p => p, _ => Guid.NewGuid());

        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();

        await ExecAsync(connection, "INSERT INTO tenancy.Tenants (TenantId, Name, DataResidencyRegion, CreatedAt) VALUES (@T, @N, 'us-dev', SYSUTCDATETIME());",
            ("@T", tenantId), ("@N", "MassMembership " + tenantId.ToString("N")));

        foreach (var userId in users.Values.Append(creator))
        {
            await ExecAsync(connection, @"
                INSERT INTO tenancy.Users (UserId, Email, IdentityProviderSubject, DisplayName, CreatedAt)
                VALUES (@U, @E, @S, 'Mass membership user', SYSUTCDATETIME());
                INSERT INTO tenancy.TenantUsers (TenantId, UserId, JoinedAt) VALUES (@T, @U, SYSUTCDATETIME());",
                ("@U", userId), ("@E", $"mass-{userId:N}@example.com"), ("@S", $"mass-subject-{userId:N}"), ("@T", tenantId));
        }

        var seed = await SeedProjectsAsync(connectionString, tenantId, creator, users).ConfigureAwait(false);
        seed._ownsTenant = true;
        return (seed, users);
    }

    /// <summary>Seeds the projects and member rows for users that already exist (for a test that already has a tenant with persona grants).</summary>
    /// <param name="connectionString">The test database connection string.</param>
    /// <param name="tenantId">The existing tenant.</param>
    /// <param name="creator">An existing user of the tenant recorded as every project's creator.</param>
    /// <param name="users">Persona name to existing tenant user; each becomes a member of every member project with that persona.</param>
    /// <returns>The seed (cleanup then removes only projects and member rows).</returns>
    public static async Task<MassMembershipSeed> SeedProjectsAsync(string connectionString, Guid tenantId, Guid creator, IReadOnlyDictionary<string, Guid> users)
    {
        var prefix = "mass-" + tenantId.ToString("N")[..12] + "-" + Guid.NewGuid().ToString("N")[..6] + "-";
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();

        await ExecAsync(connection, @"
            INSERT INTO projects.Projects (ProjectId, TenantId, Name, StatusId, CreatedBy, CreatedAt)
            SELECT NEWID(), @T, CONCAT(@Prefix, n.N), 1, @Creator, SYSUTCDATETIME()
            FROM (SELECT TOP (@Count) ROW_NUMBER() OVER (ORDER BY (SELECT NULL)) AS N FROM sys.all_objects a CROSS JOIN sys.all_objects b) n;
            INSERT INTO projects.Projects (ProjectId, TenantId, Name, StatusId, CreatedBy, CreatedAt)
            VALUES (NEWID(), @T, CONCAT(@Prefix, 'nonmember'), 1, @Creator, SYSUTCDATETIME());",
            ("@T", tenantId), ("@Prefix", prefix), ("@Creator", creator), ("@Count", MemberProjectCount));

        foreach (var (persona, userId) in users)
        {
            await ExecAsync(connection, @"
                INSERT INTO projects.ProjectMembers (ProjectId, UserId, RoleId, AddedAt, TenantId)
                SELECT p.ProjectId, @U, r.RoleId, SYSUTCDATETIME(), @T
                FROM projects.Projects p CROSS JOIN tenancy.Roles r
                WHERE p.TenantId = @T AND p.Name LIKE @Prefix + '%' AND p.Name <> @Prefix + 'nonmember' AND r.Name = @Persona;",
                ("@U", userId), ("@T", tenantId), ("@Prefix", prefix), ("@Persona", persona));
        }

        var memberIds = new List<Guid>();
        Guid nonMember = Guid.Empty;
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT ProjectId, Name FROM projects.Projects WHERE TenantId = @T AND Name LIKE @Prefix + '%';";
            command.Parameters.AddWithValue("@T", tenantId);
            command.Parameters.AddWithValue("@Prefix", prefix);
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                if (reader.GetString(1) == prefix + "nonmember")
                {
                    nonMember = reader.GetGuid(0);
                }
                else
                {
                    memberIds.Add(reader.GetGuid(0));
                }
            }
        }

        if (memberIds.Count != MemberProjectCount || nonMember == Guid.Empty)
        {
            throw new InvalidOperationException($"Seeding produced {memberIds.Count} member projects (expected {MemberProjectCount}).");
        }

        return new MassMembershipSeed(connectionString, tenantId, creator, memberIds, nonMember);
    }

    /// <summary>Removes the members, projects, users and tenant this seed created (set-based). Dependent rows added by the test must already be gone.</summary>
    /// <param name="userIds">The member users returned by <see cref="CreateAsync"/>.</param>
    /// <remarks>
    /// Steps:
    /// 1. Delete the tenant's member rows, then its projects (children before parent).
    /// 2. Delete the tenant-user links, the users and the tenant. A SqlException does not fail the test (its own leftovers must not hide its result) but is recorded in CleanupFailure and written as a trace warning.
    /// </remarks>
    public async Task CleanupAsync(IEnumerable<Guid> userIds)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();
        try
        {
            await ExecAsync(connection, "DELETE FROM projects.ProjectMembers WHERE TenantId = @T AND ProjectId IN (SELECT ProjectId FROM projects.Projects WHERE TenantId = @T AND Name LIKE 'mass-%');", ("@T", TenantId));
            await ExecAsync(connection, "DELETE FROM projects.Projects WHERE TenantId = @T AND Name LIKE 'mass-%';", ("@T", TenantId));
            if (!_ownsTenant)
            {
                return;
            }

            foreach (var userId in userIds.Append(CreatedBy))
            {
                await ExecAsync(connection, "DELETE FROM tenancy.TenantUsers WHERE UserId = @U; DELETE FROM tenancy.Users WHERE UserId = @U;", ("@U", userId));
            }

            await ExecAsync(connection, "DELETE FROM tenancy.Tenants WHERE TenantId = @T;", ("@T", TenantId));
        }
        catch (SqlException ex)
        {
            // Leftover dependent rows from the test keep the tenant; the throwaway rows are harmless, but say what was left behind.
            CleanupFailure = $"MassMembershipSeed cleanup of tenant {TenantId} could not finish (SQL error {ex.Number}): {ex.Message}";
            System.Diagnostics.Trace.TraceWarning(CleanupFailure);
        }
    }

    /// <summary>What the last <see cref="CleanupAsync"/> could not remove (null when it completed); also written as a trace warning.</summary>
    public string? CleanupFailure { get; private set; }

    /// <summary>Runs one parameterized statement.</summary>
    /// <param name="connection">An open connection.</param>
    /// <param name="sql">The statement.</param>
    /// <param name="parameters">Named parameters.</param>
    private static async Task ExecAsync(SqlConnection connection, string sql, params (string Name, object Value)[] parameters)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.CommandTimeout = 120;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        await command.ExecuteNonQueryAsync();
    }
}
