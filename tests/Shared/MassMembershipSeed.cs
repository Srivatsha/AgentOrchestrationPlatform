// File: MassMembershipSeed.cs
// Shared test seeding for the "no parameter ceiling" proofs (build-membership-hardening). SQL Server fails a
// command that binds more than about 2,100 parameters, so a membership-filtered list that bound one parameter
// per accessible project returned a 500 for a user in about 2,000 or more projects. Every test project that proves
// a list site is safe links this file and FixedTestData.cs (see its csproj) and seeds, inside a FIXED test tenant, projects that a fixed user is a member of:
// MemberProjectCount projects (above the ceiling) plus one project the user is NOT a member of. Since queue step 16 (owner 2026-11-29) nothing inserts a tenant
// or a user: CreateAsync holds the cross-process lock of Test Isolation (or of Test Settings when the persona is Approver, the only fixed Approver being there) from
// FixedTestData.LockAsync until CleanupAsync, and uses that tenant's fixed users. Rows are written with set-based INSERT ... SELECT statements (a few round trips,
// not thousands), and removed set-based afterwards. Callers add their own dependent rows (workflows, runs, tasks) and must delete those before calling CleanupAsync.

using Microsoft.Data.SqlClient;

/// <summary>A throwaway tenant whose users are members of more projects than one SQL command can bind parameters for.</summary>
internal sealed class MassMembershipSeed
{
    /// <summary>Member project count: above the roughly 2,100-parameter ceiling of one SQL Server command.</summary>
    public const int MemberProjectCount = 2300;

    private readonly string _connectionString;

    private FixedTestData.LockScope? _lock;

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

    /// <summary>Takes the lock of a fixed tenant and seeds the projects and one member row per project for the fixed user of each listed persona.</summary>
    /// <param name="connectionString">The test database connection string.</param>
    /// <param name="memberPersonas">The persona names (tenancy.Roles.Name) of the member users: "Project Owner", "Author" or "Admin" map to the Test Isolation users, "Approver" to the Test Settings Approver; each user is a member of every member project.</param>
    /// <returns>The seed and the member users by persona name.</returns>
    /// <exception cref="ArgumentException">A persona has no fixed user, or the personas span the two tenants.</exception>
    /// <remarks>
    /// Steps:
    /// 1. Choose the tenant: Test Settings when "Approver" is requested, otherwise Test Isolation; map each persona to that tenant's fixed user (the creator is the tenant's fixed Admin).
    /// 2. Take the tenant's cross-process lock (FixedTestData.LockAsync resets the tenant, so no projects are left from an earlier run); it is held until <see cref="CleanupAsync"/>.
    /// 3. Insert MemberProjectCount member projects plus one non-member project in a single set-based statement (numbers from a cross join).
    /// 4. Insert a member row for every (user, member project) pair in one set-based statement, carrying the user's persona.
    /// 5. Read the project ids back by name prefix; release the lock if seeding failed.
    /// </remarks>
    public static async Task<(MassMembershipSeed Seed, IReadOnlyDictionary<string, Guid> Users)> CreateAsync(string connectionString, params string[] memberPersonas)
    {
        var useSettings = memberPersonas.Contains(FixedTestData.Personas.Approver);
        var tenantId = useSettings ? FixedTestData.TestSettings : FixedTestData.TestIsolation;
        var creator = useSettings ? FixedTestData.Users.SettingsAdmin : FixedTestData.Users.IsolationAdmin;
        var users = new Dictionary<string, Guid>();
        foreach (var persona in memberPersonas)
        {
            users[persona] = persona switch
            {
                FixedTestData.Personas.Approver => FixedTestData.Users.SettingsApprover,
                FixedTestData.Personas.ProjectOwner when !useSettings => FixedTestData.Users.IsolationProjectOwner,
                FixedTestData.Personas.Author when !useSettings => FixedTestData.Users.IsolationAuthor,
                FixedTestData.Personas.Admin when !useSettings => FixedTestData.Users.IsolationAdmin,
                _ => throw new ArgumentException($"No fixed user holds persona '{persona}' in the tenant chosen for this seed.", nameof(memberPersonas)),
            };
        }

        var tenantLock = await FixedTestData.LockAsync(tenantId).ConfigureAwait(false);
        try
        {
            var seed = await SeedProjectsAsync(connectionString, tenantId, creator, users).ConfigureAwait(false);
            seed._lock = tenantLock;
            return (seed, users);
        }
        catch
        {
            await tenantLock.DisposeAsync().ConfigureAwait(false);
            throw;
        }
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

    /// <summary>Removes the member rows and projects this seed created (set-based) and releases the tenant lock taken by <see cref="CreateAsync"/>. Dependent rows added by the test must already be gone.</summary>
    /// <param name="userIds">Unused since no user is created any more; kept so call sites keep their shape.</param>
    /// <remarks>
    /// Steps:
    /// 1. Delete the tenant's member rows, then its projects (children before parent). A SqlException does not fail the test (its own leftovers must not hide its result) but is recorded in CleanupFailure and written as a trace warning.
    /// 2. Release the tenant lock (when this seed holds one); the lock's reset also removes any project the delete left.
    /// </remarks>
    public async Task CleanupAsync(IEnumerable<Guid> userIds)
    {
        try
        {
            await using var connection = new SqlConnection(_connectionString);
            await connection.OpenAsync();
            try
            {
                await ExecAsync(connection, "DELETE FROM projects.ProjectMembers WHERE TenantId = @T AND ProjectId IN (SELECT ProjectId FROM projects.Projects WHERE TenantId = @T AND Name LIKE 'mass-%');", ("@T", TenantId));
                await ExecAsync(connection, "DELETE FROM projects.Projects WHERE TenantId = @T AND Name LIKE 'mass-%';", ("@T", TenantId));
            }
            catch (SqlException ex)
            {
                // Leftover dependent rows from the test keep the projects; say what was left behind.
                CleanupFailure = $"MassMembershipSeed cleanup of tenant {TenantId} could not finish (SQL error {ex.Number}): {ex.Message}";
                System.Diagnostics.Trace.TraceWarning(CleanupFailure);
            }
        }
        finally
        {
            if (_lock is not null)
            {
                await _lock.DisposeAsync().ConfigureAwait(false);
                _lock = null;
            }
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
