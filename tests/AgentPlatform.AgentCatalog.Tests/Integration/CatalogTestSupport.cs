// File: CatalogTestSupport.cs
// Shared setup for the Agent Catalog integration tests. Everything is real: the real SQL Server
// database, the real SQL stores, the real services. Only the ambient seams a host normally supplies are
// small test implementations: the caller accessor, the tenant accessor, a permission checker holding a
// fixed code set per test user (the HTTP-level tests in the Gateway suite use the real database
// personas), and a project validator that asks the real projects.Projects table.
// The connection string comes from TestDatabase (the AGENTPLATFORM_TEST_DATABASE variable, see CLAUDE.md,
// "Isolation recipe"), like every integration test in this repository.
// No test of this project inserts a tenant, user, role or service account (queue step 16, owner 2026-11-29): the tests work in the fixed Test Main tenant (parallel, uniquely named "tst-" rows),
// use Acme Corp as the foreign tenant, take their user identities from the fixed users (FixedUser, UserFor, HeldUser), and the tests whose subject is a limit or a whole-tenant count hold
// Test Settings (and Test Isolation) under the cross-process lock (SettingsTenantTests). Agents, tools and projects the tests create are removed by id when the test process ends
// (CatalogTracking.cs, ProcessRows); published rows that SQL protects keep their "tst-" names for scripts/dev-cleanup-test-data.ps1.

using AgentPlatform.AgentCatalog.Application.Interfaces;
using AgentPlatform.AgentCatalog.Application.Models;
using AgentPlatform.AgentCatalog.Application.Services;
using AgentPlatform.AgentCatalog.Domain.Enums;
using AgentPlatform.AgentCatalog.Infrastructure.Persistence;
using AgentPlatform.MultiTenancy.Application.Interfaces;
using AgentPlatform.MultiTenancy.Domain.ValueObjects;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging.Abstractions;

namespace AgentPlatform.AgentCatalog.Tests.Integration;

/// <summary>Database access, seeding and service wiring for the catalog integration tests.</summary>
internal static class CatalogTestSupport
{
    /// <summary>The local SQL Server database every integration test in this repository uses (see TestDatabase).</summary>
    public static readonly string ConnectionString = TestDatabase.ConnectionString();

    /// <summary>A connector type seeded by the dev seed script.</summary>
    public const string Connector = "HttpApi";

    /// <summary>The permission codes of the Author persona.</summary>
    public static readonly string[] AuthorCodes = { "agents.view", "agents.manage", "tools.manage" };

    /// <summary>The permission codes of the Approver persona.</summary>
    public static readonly string[] ApproverCodes = { "agents.view", "agents.publish", "tools.publish" };

    /// <summary>The permission codes of the Admin persona.</summary>
    public static readonly string[] AdminCodes = { "agents.view", "agents.manage", "agents.publish", "tools.manage", "tools.publish", "tools.archive" };

    /// <summary>The row version a publish sends when the caller cannot see the version (a foreign or missing id): well formed, never current.</summary>
    public const string UnknownRowVersion = "0000000000000000";

    /// <summary>
    /// Runs a database step again when SQL Server chose it as a deadlock victim (1205) or it hit its command timeout (-2), up to four attempts.
    /// Steps: (1) run the step; (2) on 1205 or a timeout, wait a growing delay and run it again; (3) any other error, and the fourth failure, go through.
    /// Safe for the single autocommit statements the helpers run: a victim or timed-out statement was rolled back whole, so nothing is applied twice.
    /// (build-test-stability: the catalog classes that arrange rows on the shared test database were deadlock victims, or timed out, when other suites
    /// and branches wrote to the same tables at the same time; nothing in their subject is about those arrange statements.)
    /// </summary>
    /// <typeparam name="T">The step's result.</typeparam>
    /// <param name="step">The statement to run.</param>
    /// <returns>The step's result.</returns>
    public static async Task<T> RetryOnContentionAsync<T>(Func<Task<T>> step)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await step();
            }
            catch (SqlException ex) when (attempt < 4 && (ex.Number == 1205 || ex.Number == -2))
            {
                await Task.Delay(TimeSpan.FromMilliseconds(250 * attempt));
            }
        }
    }

    /// <summary>Runs a non-query statement (retried on deadlock or timeout, see <see cref="RetryOnContentionAsync{T}"/>).</summary>
    public static Task ExecAsync(string sql, params (string Name, object? Value)[] parameters) =>
        RetryOnContentionAsync(async () =>
        {
            await using var connection = new SqlConnection(ConnectionString);
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            command.CommandTimeout = 120;
            foreach (var (name, value) in parameters)
            {
                command.Parameters.AddWithValue(name, value ?? DBNull.Value);
            }

            await command.ExecuteNonQueryAsync();
            return 0;
        });

    /// <summary>Runs a single-value query and returns the value converted to a long (retried on deadlock or timeout, see <see cref="RetryOnContentionAsync{T}"/>).</summary>
    public static Task<long> ScalarAsync(string sql, params (string Name, object? Value)[] parameters) =>
        RetryOnContentionAsync(async () =>
        {
            await using var connection = new SqlConnection(ConnectionString);
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            command.CommandTimeout = 120;
            foreach (var (name, value) in parameters)
            {
                command.Parameters.AddWithValue(name, value ?? DBNull.Value);
            }

            return Convert.ToInt64(await command.ExecuteScalarAsync());
        });

    /// <summary>
    /// The fixed Test Main users, in the order <see cref="FixedUser"/> hands them out. The catalog actors take their permission codes directly, so a user only has to exist
    /// (foreign keys such as AuthoredBy, OwnerUserId and PublishedBy) and, within one test, be a different person from another actor of that test (maker-checker).
    /// </summary>
    private static readonly Guid[] MainUsers =
    {
        FixedTestData.Users.MainMaker, FixedTestData.Users.MainMakerTwo, FixedTestData.Users.MainChecker, FixedTestData.Users.MainCheckerTwo,
        FixedTestData.Users.MainMakerChecker, FixedTestData.Users.MainAdmin, FixedTestData.Users.MainAdminApprover, FixedTestData.Users.MainViewer,
        FixedTestData.Users.MainProjectOwner, FixedTestData.Users.MainProjectOwnerTwo, FixedTestData.Users.MainOperator, FixedTestData.Users.MainNoAccess,
    };

    /// <summary>Test rows that cannot be removed by the test that made them (they are removed by id when the test process ends; see <see cref="TrackRow"/>).</summary>
    private static readonly FixedTestData.Scope ProcessRows = StartProcessRows();

    /// <summary>Returns one of the twelve fixed Test Main users. Calls with different <paramref name="index"/> values (below twelve) give different users.</summary>
    /// <param name="index">The position in the pool; a test numbers its actors 0, 1, 2 and so on (test bodies start at 6 so they do not meet the users a world helper picked from 0).</param>
    /// <returns>The user id; the same index always gives the same user, so tests in parallel share these identities and must not depend on rows other tests wrote for them.</returns>
    public static Guid FixedUser(int index) => MainUsers[index % MainUsers.Length];

    /// <summary>The fixed Test Settings tenant: the tenant a class that derives from <see cref="SettingsTenantTests"/> holds for each test.</summary>
    public static Guid HeldTenant => FixedTestData.TestSettings;

    /// <summary>The fixed Test Isolation tenant: the second held tenant of a class that holds both (<see cref="SettingsTenantTests"/> with WithOther).</summary>
    public static Guid HeldOtherTenant => FixedTestData.TestIsolation;

    private static readonly Guid[] HeldUsers =
    {
        FixedTestData.Users.SettingsAuthor, FixedTestData.Users.SettingsMakerChecker, FixedTestData.Users.SettingsApprover, FixedTestData.Users.SettingsAdmin,
        FixedTestData.Users.SettingsProjectOwner, FixedTestData.Users.SettingsViewer, FixedTestData.Users.SettingsOperator, FixedTestData.Users.SettingsNoAccess,
    };

    /// <summary>Returns one of the eight fixed Test Settings users, for actors of a held tenant (their per-user limit counts only hold rows made under the lock). Different indexes below eight give different users.</summary>
    /// <param name="index">The position in the pool.</param>
    /// <returns>The user id.</returns>
    public static Guid HeldUser(int index) => HeldUsers[index % HeldUsers.Length];

    /// <summary>Makes sure the fixed data exists and returns the held Test Settings tenant (arranging the HttpApi rows); the caller derives from <see cref="SettingsTenantTests"/>.</summary>
    /// <returns>The Test Settings tenant id.</returns>
    public static Task<Guid> HeldTenantAsync() => TenantAsync(FixedTestData.TestSettings);

    /// <summary>All 25 fixed users (Main first), for tests that need many different people (a burst of callers); identities only.</summary>
    public static IReadOnlyList<Guid> AllFixedUsers { get; } = MainUsers.Concat(Enumerable.Range(1, 25).Select(n => new Guid($"44444444-4444-4444-4444-{n:D12}")).Where(u => !MainUsers.Contains(u))).ToArray();

    /// <summary>Returns a fixed user that fits the tenant: a Test Settings user in the held Settings tenant, a Test Isolation user in Isolation, the Acme admin in Acme Corp, else a Test Main user.</summary>
    /// <param name="tenant">The tenant the actor works in.</param>
    /// <param name="index">The position in that tenant's pool; different indexes (below the pool size) give different users.</param>
    /// <returns>The user id.</returns>
    public static Guid UserFor(Guid tenant, int index) =>
        tenant == FixedTestData.TestSettings ? HeldUser(index)
        : tenant == FixedTestData.TestIsolation ? new[] { FixedTestData.Users.IsolationAdmin, FixedTestData.Users.IsolationAuthor, FixedTestData.Users.IsolationProjectOwner }[index % 3]
        : tenant == FixedTestData.AcmeCorp ? ForeignUser
        : FixedUser(index);

    /// <summary>Returns the fixed users an actor of the tenant can be, in the order <see cref="UserFor"/> prefers them, then every other fixed user (for a burst of different callers).</summary>
    /// <param name="tenant">The tenant the actors work in.</param>
    /// <returns>All 25 fixed users, the tenant's own first.</returns>
    public static IReadOnlyList<Guid> UserPool(Guid tenant) =>
        (tenant == FixedTestData.TestSettings ? HeldUsers.Concat(AllFixedUsers) : AllFixedUsers).Distinct().ToArray();

    /// <summary>Returns the fixed Acme Corp admin, the only fixed user of the foreign tenant (foreign-tenant actors only need an identity).</summary>
    public static Guid ForeignUser => FixedTestData.Users.AcmeAdmin;

    /// <summary>Makes sure the fixed test data exists and returns the fixed Test Main tenant, the tenant the everyday tests share; also arranges the HttpApi connector rows.</summary>
    /// <returns>The Test Main tenant id.</returns>
    /// <remarks>Steps: 1. Ensure the fixed tenants, users and service accounts (idempotent). 2. Arrange the HttpApi registry row and its 'request' operation (a registry row, not tenant data). 3. Return Test Main.</remarks>
    public static Task<Guid> MainTenantAsync() => TenantAsync(null);

    /// <summary>Makes sure the fixed test data exists and returns a fixed tenant (Test Main when <paramref name="tenant"/> is null), arranging the HttpApi connector rows.</summary>
    /// <param name="tenant">A fixed tenant id: <see cref="FixedTestData.TestMain"/> (default), <see cref="FixedTestData.AcmeCorp"/> for a foreign tenant that only probes, or <see cref="FixedTestData.TestSettings"/>
    /// when the caller holds its lock and the second tenant must keep durable rows (the cleanup script removes "tst-" rows from the three test tenants, never from Acme Corp).</param>
    /// <returns>The tenant id.</returns>
    /// <remarks>Steps: 1. Ensure the fixed tenants, users and service accounts (idempotent). 2. Arrange the HttpApi registry row and its 'request' operation (a registry row, not tenant data). 3. Return the tenant.</remarks>
    public static async Task<Guid> TenantAsync(Guid? tenant)
    {
        await FixedTestData.EnsureAsync();
        // The HttpApi connector registers itself at Runner start in real life; arrange its row and 'request' operation here.
        await ConnectorCatalogTestSeed.EnsureHttpApiRequestOperationAsync(ConnectionString);
        return tenant ?? FixedTestData.TestMain;
    }

    /// <summary>Takes the cross-process lock of Test Settings for a test whose second tenant keeps durable rows (published definitions, connections); dispose it (await using) to reset and release.</summary>
    /// <returns>The held lock; the tenant is <see cref="FixedTestData.TestSettings"/>.</returns>
    /// <remarks>Steps: 1. Take the Test Settings lock with a 30-minute wait (many classes of this and other projects take the same lock, one test at a time, and the 5-minute default would expire in the queue). 2. The lock resets the tenant when taken and again at release.</remarks>
    public static Task<FixedTestData.LockScope> HoldSecondTenantAsync() => FixedTestData.LockAsync(FixedTestData.TestSettings, timeout: TimeSpan.FromMinutes(30));

    /// <summary>Returns Acme Corp, the fixed second tenant for foreign-tenant checks (same arrangement as <see cref="MainTenantAsync"/>).</summary>
    /// <returns>The Acme Corp tenant id.</returns>
    public static Task<Guid> OtherTenantAsync() => TenantAsync(FixedTestData.AcmeCorp);

    /// <summary>Creates a uniquely named project in the tenant, created by <paramref name="createdBy"/>, and removes it by id when the test process ends.</summary>
    /// <param name="tenantId">A fixed tenant (Test Main or Acme Corp).</param>
    /// <param name="createdBy">A fixed user.</param>
    /// <returns>The project id.</returns>
    /// <remarks>Steps: 1. Insert the project with a "tst-proj" name (so the sweep also finds it). 2. Track it for removal (with any memberships).</remarks>
    public static async Task<Guid> CreateProjectAsync(Guid tenantId, Guid createdBy)
    {
        var projectId = Guid.NewGuid();
        await ExecAsync(
            "INSERT INTO projects.Projects (ProjectId, TenantId, Name, StatusId, CreatedBy) VALUES (@P, @T, @N, 1, @U);",
            ("@P", projectId), ("@T", tenantId), ("@N", FixedTestData.UniqueName("proj")), ("@U", createdBy));
        ProcessRows.TrackProject(projectId);
        return projectId;
    }

    /// <summary>Reads the first value of a query as a Guid (null when no row matches).</summary>
    /// <param name="sql">The query.</param>
    /// <param name="parameters">Its parameters.</param>
    /// <returns>The Guid, or null.</returns>
    public static async Task<Guid?> FirstGuidAsync(string sql, params (string Name, object? Value)[] parameters)
    {
        var text = await TextValueAsync(sql, parameters);
        return Guid.TryParse(text, out var id) ? id : null;
    }

    /// <summary>Reads a project's name (the tests no longer know it by construction: it is a unique "tst-" name).</summary>
    /// <param name="projectId">The project id.</param>
    /// <returns>The project name.</returns>
    public static async Task<string> ProjectNameAsync(Guid projectId) =>
        await TextValueAsync("SELECT Name FROM projects.Projects WHERE ProjectId = @P;", ("@P", projectId));

    /// <summary>Reads a user's display name (a fixed user's name is owned by the fixed test data, not by this project).</summary>
    /// <param name="userId">The user id.</param>
    /// <returns>The display name.</returns>
    public static async Task<string> DisplayNameAsync(Guid userId) =>
        await TextValueAsync("SELECT DisplayName FROM tenancy.Users WHERE UserId = @U;", ("@U", userId));

    /// <summary>Runs a single-value query and returns the value as text (null becomes an empty string).</summary>
    /// <param name="sql">The query.</param>
    /// <param name="parameters">Its parameters.</param>
    /// <returns>The text.</returns>
    public static Task<string> TextValueAsync(string sql, params (string Name, object? Value)[] parameters) =>
        RetryOnContentionAsync(async () =>
        {
            await using var connection = new SqlConnection(ConnectionString);
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            foreach (var (name, value) in parameters)
            {
                command.Parameters.AddWithValue(name, value ?? DBNull.Value);
            }

            return Convert.ToString(await command.ExecuteScalarAsync()) ?? string.Empty;
        });

    /// <summary>Remembers a row the test inserted so it is deleted by id when the test process ends (newest first; a row that is still referenced is left to the hourly sweep).</summary>
    /// <param name="table">"schema.Table".</param>
    /// <param name="idColumn">The id column.</param>
    /// <param name="id">The row id.</param>
    public static void TrackRow(string table, string idColumn, Guid id) => ProcessRows.Track(table, idColumn, id);

    /// <summary>Remembers an agent a test inserted by SQL, so it is removed by id when the test process ends (a published version keeps it; its "tst-" name lets the cleanup script remove it).</summary>
    /// <param name="agentId">The agent id.</param>
    public static void TrackAgent(Guid agentId) => CatalogRecorder.Process.AgentCreated(agentId);

    /// <summary>Remembers a tool a test inserted by SQL, so it is removed by id when the test process ends (a published version keeps it; its "tst-" name lets the cleanup script remove it).</summary>
    /// <param name="toolId">The tool id.</param>
    public static void TrackTool(Guid toolId) => CatalogRecorder.Process.ToolCreated(toolId);

    /// <summary>Creates the process-wide scope and removes what it tracked when the test process exits (xunit never disposes a static).</summary>
    /// <returns>The scope.</returns>
    /// <remarks>Steps: 1. Create the scope. 2. On ProcessExit dispose it synchronously (failures are recorded in the scope, never thrown). 3. Projects are removed with their memberships.</remarks>
    private static FixedTestData.Scope StartProcessRows()
    {
        var scope = FixedTestData.CreateScope();
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            scope.DisposeAsync().AsTask().GetAwaiter().GetResult();
            RunCleanupStatements();
        };
        return scope;
    }

    private static readonly System.Collections.Concurrent.ConcurrentQueue<(string Sql, (string Name, object? Value)[] Parameters)> CleanupStatements = new();

    /// <summary>Remembers a parameterized delete for rows a test inserted by SQL that have no single id (a composite key), to run when the test process ends.</summary>
    /// <param name="sql">A DELETE statement with @parameters.</param>
    /// <param name="parameters">Its parameters.</param>
    public static void TrackCleanup(string sql, params (string Name, object? Value)[] parameters) => CleanupStatements.Enqueue((sql, parameters));

    /// <summary>Runs the remembered delete statements newest first, each on its own; a refusal is ignored (the rows carry unique "tst-" names).</summary>
    /// <remarks>Steps: 1. Open one connection. 2. Run each statement, newest first. 3. Swallow SqlException per statement.</remarks>
    private static void RunCleanupStatements()
    {
        try
        {
            using var connection = new SqlConnection(ConnectionString);
            connection.Open();
            foreach (var (sql, parameters) in CleanupStatements.Reverse())
            {
                try
                {
                    using var command = connection.CreateCommand();
                    command.CommandText = sql;
                    foreach (var (name, value) in parameters)
                    {
                        command.Parameters.AddWithValue(name, value ?? DBNull.Value);
                    }

                    command.ExecuteNonQuery();
                }
                catch (SqlException)
                {
                    // Left in place; the unique name identifies it.
                }
            }
        }
        catch (SqlException)
        {
            // The database is unreachable at exit.
        }
    }

    /// <summary>A valid tool draft; a Write tool or a credential scope makes agent publishing subject to maker-checker.</summary>
    public static ToolDraft ToolDraft(bool write = false, string? scope = null, string connector = Connector, string config = "{\"url\":\"https://example.test/api\"}") =>
        new(connector, config, "{\"type\":\"object\",\"properties\":{\"q\":{\"type\":\"string\"}}}",
            write ? ToolSideEffect.Write : ToolSideEffect.ReadOnly,
            scope is null ? null : "HttpApi",
            scope);

    /// <summary>A valid agent draft pinning the given tool versions.</summary>
    public static AgentDraft AgentDraft(params Guid[] toolVersionIds) =>
        new("You are a careful assistant.", "standard", 10, 8000, toolVersionIds);

    /// <summary>Test caller accessor.</summary>
    private sealed class FixedCaller : ICallerContextAccessor
    {
        /// <summary>Creates a caller accessor fixed to one user.</summary>
        /// <param name="userId">The user id every call reports.</param>
        public FixedCaller(Guid userId) => CurrentUserId = userId;

        public Guid CurrentUserId { get; }
    }

    /// <summary>Test tenant accessor.</summary>
    private sealed class FixedTenant : ITenantContextAccessor
    {
        /// <summary>Creates a tenant accessor fixed to one tenant.</summary>
        /// <param name="tenantId">The tenant id every call reports.</param>
        public FixedTenant(Guid tenantId) => Current = new TenantId(tenantId);

        public TenantId Current { get; }
    }

    /// <summary>Permission checker holding a fixed code set.</summary>
    private sealed class FixedPermissions : IPermissionChecker
    {
        private readonly HashSet<string> _codes;

        /// <summary>Creates a checker that grants exactly the given codes.</summary>
        /// <param name="codes">The permission codes held.</param>
        public FixedPermissions(IEnumerable<string> codes) => _codes = new HashSet<string>(codes);

        /// <summary>True when the code is in the fixed set; tenant and user are ignored.</summary>
        /// <param name="tenantId">Ignored.</param>
        /// <param name="userId">Ignored.</param>
        /// <param name="permissionCode">The code asked about.</param>
        public Task<bool> HasPermissionAsync(Guid tenantId, Guid userId, string permissionCode) => Task.FromResult(_codes.Contains(permissionCode));
    }

    /// <summary>Project validator over the real projects.Projects table, scoped to a tenant.</summary>
    private sealed class SqlProjectValidator : IProjectValidator
    {
        private readonly Guid _tenantId;

        /// <summary>Creates a validator scoped to one tenant.</summary>
        /// <param name="tenantId">The tenant a project must belong to.</param>
        public SqlProjectValidator(Guid tenantId) => _tenantId = tenantId;

        /// <summary>True when the project exists in the real projects.Projects table under the validator's tenant.</summary>
        /// <param name="projectId">The project id to look up.</param>
        public async Task<bool> ProjectExistsAsync(Guid projectId) =>
            await ScalarAsync("SELECT COUNT(*) FROM projects.Projects WHERE ProjectId = @P AND TenantId = @T;", ("@P", projectId), ("@T", _tenantId)) > 0;
    }

    /// <summary>Everything a test needs to act as one user in one tenant.</summary>
    public sealed record Actor(Guid TenantId, Guid UserId, IAgentCatalogWriter Agents, IToolCatalogWriter Tools, IAgentCatalogReader AgentReader, IToolCatalogReader ToolReader);

    /// <summary>Builds the real services for a caller holding <paramref name="codes"/>.</summary>
    /// <param name="tenantId">The caller's tenant.</param>
    /// <param name="userId">The caller's user id.</param>
    /// <param name="codes">The permission codes the caller holds.</param>
    /// <param name="limits">Optional limits; defaults apply when null.</param>
    /// <param name="engines">A stand-in engine source for the tool store's pin validation (so a test does not depend on which engines a Runner registered in a shared database); null uses the real catalog source.</param>
    /// <param name="recorder">A test world's recorder of the agents and tools this actor creates (they are also reported to the process-wide recorder that removes them by id); null records to the process-wide one only.</param>
    /// <param name="scope">A test world's private view of the tool catalog (the template tests): its tools are stored under a unique prefix and only they are visible to this actor; null is the plain shared catalog.</param>
    /// <param name="capabilityCatalog">A test double at the capability-list reader seam (disabled operation, row with no adapter, a different Write class); null reads the real tables through the real cached reader.</param>
    public static Actor ActAs(Guid tenantId, Guid userId, IEnumerable<string> codes, AgentCatalogLimits? limits = null, AgentPlatform.AgentCatalog.Application.Connectors.IRegisteredEngineSource? engines = null, CatalogRecorder? recorder = null, ToolScope? scope = null, ICapabilityCatalogReader? capabilityCatalog = null)
    {
        recorder ??= CatalogRecorder.Process;
        limits ??= new AgentCatalogLimits();
        var agentStore = new SqlAgentCatalogStore(ConnectionString);
        var toolStore = new SqlToolCatalogStore(ConnectionString, engines);
        var validation = new CatalogValidation(limits);
        var projects = new SqlProjectValidator(tenantId);
        var guard = new CatalogCallerGuard(new FixedTenant(tenantId), new FixedCaller(userId), new FixedPermissions(codes), NullLogger<CatalogCallerGuard>.Instance);
        // build-simple-approvals: the real approval policy over the test database's tenancy.TenantApprovalSettings (seeded ON; a test that turns it off holds LockAsync on Test Settings and restores it in finally).
        var approvals = ApprovalPolicyFor();
        IToolCatalogWriter toolWriter = new RecordingToolWriter(new ToolCatalogWriter(toolStore, projects, guard, validation, NullLogger<ToolCatalogWriter>.Instance, approvals), recorder);
        IToolCatalogReader toolReader = new ToolCatalogReader(toolStore);
        if (scope is not null)
        {
            toolWriter = new ScopedToolWriter(toolWriter, scope);
            toolReader = new ScopedToolReader(toolReader, scope);
        }

        return new Actor(
            tenantId,
            userId,
            new RecordingAgentWriter(
                new AgentCatalogWriter(
                    agentStore, projects, guard, validation, limits, SettingsService(limits), NullLogger<AgentCatalogWriter>.Instance, CapabilitiesService(capabilityCatalog), approvals,
                    DelegationValidatorFor(limits, capabilityCatalog), new SqlAgentKindReader(ConnectionString)),
                recorder),
            toolWriter,
            new AgentCatalogReader(agentStore),
            toolReader);
    }

    /// <summary>Builds the real delegate pin validator (build-agents-as-tools) over the real SQL graph reader and settings of the test database.</summary>
    /// <param name="limits">The catalog limits (platform defaults for the settings service).</param>
    /// <param name="capabilityCatalog">A test double at the capability-list seam, or null for the real reader.</param>
    /// <returns>The validator.</returns>
    public static DelegationValidator DelegationValidatorFor(AgentCatalogLimits? limits = null, ICapabilityCatalogReader? capabilityCatalog = null) =>
        new(new SqlDelegationGraphReader(ConnectionString), capabilityCatalog ?? RealCapabilityCatalog, SettingsService(limits), NullLogger<DelegationValidator>.Instance);

    /// <summary>The real approval policy over the test database (a fresh self-approval note per call), for the services the tests build by hand.</summary>
    /// <returns>The policy.</returns>
    public static AgentPlatform.AgentCatalog.Application.Services.IApprovalPolicy ApprovalPolicyFor() =>
        new AgentPlatform.AgentCatalog.Application.Services.ApprovalPolicy(
            new AgentPlatform.AgentCatalog.Infrastructure.Persistence.SqlApprovalSettingsStore(ConnectionString),
            new AgentPlatform.AgentCatalog.Domain.Rules.SelfApprovalNote(),
            NullLogger<AgentPlatform.AgentCatalog.Application.Services.ApprovalPolicy>.Instance);

    /// <summary>Sets a tenant's "Require a second person" through the real settings store (the caller holds LockAsync on Test Settings and restores it in a finally).</summary>
    /// <param name="tenantId">The held tenant.</param>
    /// <param name="requireSecondPerson">The value.</param>
    /// <param name="actorUserId">A fixed user of the tenant (the change is recorded against them).</param>
    /// <returns>A task.</returns>
    public static Task SetRequireSecondPersonAsync(Guid tenantId, bool requireSecondPerson, Guid actorUserId) =>
        new AgentPlatform.AgentCatalog.Infrastructure.Persistence.SqlApprovalSettingsStore(ConnectionString).UpsertAsync(tenantId, requireSecondPerson, actorUserId, CancellationToken.None);

    private static readonly Lazy<SqlCapabilityCatalogReader> RealCatalog = new(() => new SqlCapabilityCatalogReader(ConnectionString));

    /// <summary>The real cached capability-list reader over the test database (shared by the tests of this process).</summary>
    public static ICapabilityCatalogReader RealCapabilityCatalog => RealCatalog.Value;

    /// <summary>Builds the real capability declaration service (build-capabilities-17a) over the real SQL readers of the test database.</summary>
    /// <param name="catalog">A test double at the list-reader seam, or null for the real reader of ref.CapabilityCodes and ref.CapabilityOperations.</param>
    /// <returns>The service.</returns>
    public static CapabilityDeclarationService CapabilitiesService(ICapabilityCatalogReader? catalog = null) =>
        new(catalog ?? RealCapabilityCatalog, new SqlCapabilityConnectionReader(ConnectionString), new SqlConnectorAvailabilityReader(ConnectionString), new SqlSecureTextAssetCheck(ConnectionString));

    /// <summary>Builds the real agent template service (real stores, real writers, real engine source unless one is given) for a caller holding <paramref name="codes"/>.</summary>
    /// <param name="tenantId">The caller's tenant.</param>
    /// <param name="userId">The caller's user id.</param>
    /// <param name="codes">The permission codes the caller holds.</param>
    /// <param name="engines">A stand-in engine source (tests of availability); null uses the real SqlRegisteredEngineSource.</param>
    /// <param name="recorder">The test world's recorder of the agents and tools the service creates, or null for the process-wide one.</param>
    /// <param name="scope">The test world's private tool view, or null for the shared catalog.</param>
    /// <returns>The service.</returns>
    public static AgentPlatform.AgentCatalog.Application.Templates.AgentTemplateService TemplatesFor(
        Guid tenantId, Guid userId, IEnumerable<string> codes, AgentPlatform.AgentCatalog.Application.Connectors.IRegisteredEngineSource? engines = null, CatalogRecorder? recorder = null, ToolScope? scope = null)
    {
        var codeList = codes.ToArray();
        var limits = new AgentCatalogLimits();
        // The same stand-in source (when given) also drives the tool store's pin validation, so a connection template test does not depend on which engines a Runner registered in the shared database.
        var actor = ActAs(tenantId, userId, codeList, limits, engines, recorder, scope);
        return new AgentPlatform.AgentCatalog.Application.Templates.AgentTemplateService(
            GuardFor(tenantId, userId, codeList),
            engines ?? new SqlRegisteredEngineSource(ConnectionString),
            actor.Agents, actor.Tools, actor.ToolReader, SettingsService(limits), new CatalogValidation(limits), limits,
            NullLogger<AgentPlatform.AgentCatalog.Application.Templates.AgentTemplateService>.Instance,
            ConnectionToolsFor(tenantId, userId, codeList, limits, actor));
    }

    /// <summary>Builds the real connection-tools half of the template service over the real stores, with the tool writer of <paramref name="actor"/>.</summary>
    /// <param name="tenantId">The caller's tenant.</param>
    /// <param name="userId">The caller's user id.</param>
    /// <param name="codes">The permission codes the caller holds.</param>
    /// <param name="limits">The catalog limits.</param>
    /// <param name="actor">The actor whose tool writer and reader are used.</param>
    /// <returns>The service.</returns>
    public static AgentPlatform.AgentCatalog.Application.Templates.TemplateConnectionToolService ConnectionToolsFor(
        Guid tenantId, Guid userId, IEnumerable<string> codes, AgentCatalogLimits limits, Actor actor)
    {
        var connections = new SqlConnectionStore(ConnectionString);
        var definitions = new SqlConnectorDefinitionStore(ConnectionString);
        var draftTools = new AgentPlatform.AgentCatalog.Application.Connectors.Wizard.ConnectionDraftToolService(
            connections, definitions, actor.Tools, GuardFor(tenantId, userId, codes),
            NullLogger<AgentPlatform.AgentCatalog.Application.Connectors.Wizard.ConnectionDraftToolService>.Instance);
        return new AgentPlatform.AgentCatalog.Application.Templates.TemplateConnectionToolService(
            connections, definitions, draftTools, actor.Tools, actor.ToolReader, new SqlSecureTextAssetCheck(ConnectionString), limits,
            NullLogger<AgentPlatform.AgentCatalog.Application.Templates.TemplateConnectionToolService>.Instance);
    }

    /// <summary>Arranges the runtime-registered Documents connector and its Available read_document operation, as the Runner's registrar writes them.</summary>
    /// <remarks>Steps: insert the registry row (Source Builtin, EngineType Documents) and the operation (Available, Read) when absent; ignore a duplicate-key race.</remarks>
    public static async Task EnsureDocumentsReadOperationAsync()
    {
        try
        {
            await ExecAsync(@"
IF NOT EXISTS (SELECT 1 FROM connectors.ConnectorRegistry WHERE ConnectorType = N'Documents')
    INSERT INTO connectors.ConnectorRegistry (ConnectorId, ConnectorType, DisplayName, Version, EngineType, Source)
    VALUES (NEWID(), N'Documents', N'Documents', N'1.0.0', N'Documents', N'Builtin');
IF NOT EXISTS (SELECT 1 FROM connectors.ConnectorOperations WHERE ConnectorType = N'Documents' AND OperationKey = N'read_document')
    INSERT INTO connectors.ConnectorOperations (ConnectorType, OperationKey, DisplayName, Category, Description, InputSchema, OutputSchema, SideEffect, Risk, Status, MinConnectorVersion, SortOrder, SchemaVersion, Source)
    VALUES (N'Documents', N'read_document', N'Read document', N'Documents', N'Test arrange row mirroring the Documents manifest.', N'{""type"":""object""}', N'{""type"":""object""}', N'Read', N'Normal', N'Available', N'1.0.0', 10, 1, N'Builtin');");
        }
        catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 2627 or 2601)
        {
            // A parallel test inserted the same row; the wanted state exists.
        }
    }

    /// <summary>Builds a real caller guard for a caller holding <paramref name="codes"/> (used by the connector service tests).</summary>
    /// <param name="tenantId">The caller's tenant.</param>
    /// <param name="userId">The caller's user id.</param>
    /// <param name="codes">The permission codes the caller holds.</param>
    /// <returns>The guard.</returns>
    public static CatalogCallerGuard GuardFor(Guid tenantId, Guid userId, IEnumerable<string> codes) =>
        new(new FixedTenant(tenantId), new FixedCaller(userId), new FixedPermissions(codes), NullLogger<CatalogCallerGuard>.Instance);

    /// <summary>Builds the real tenant tool-call settings service over the test database.</summary>
    /// <param name="limits">The catalog limits that carry the platform defaults.</param>
    /// <returns>The service.</returns>
    public static TenantAgentSettingsService SettingsService(AgentCatalogLimits? limits = null) =>
        new(new SqlTenantAgentSettingsStore(ConnectionString), limits ?? new AgentCatalogLimits(), NullLogger<TenantAgentSettingsService>.Instance);

    /// <summary>Publishes an agent version the way the Console does: with the row version the reviewer just read.</summary>
    /// <param name="actor">The publisher.</param>
    /// <param name="agentVersionId">The agent version to publish.</param>
    /// <param name="expectedRowVersion">An explicit token to send; null reads the current one (or sends <see cref="UnknownRowVersion"/> when the actor cannot see the version).</param>
    public static async Task PublishAgentAsync(Actor actor, Guid agentVersionId, string? expectedRowVersion = null)
    {
        expectedRowVersion ??= (await actor.AgentReader.GetVersionAsync(actor.TenantId, agentVersionId, default))?.RowVersion ?? UnknownRowVersion;
        await actor.Agents.PublishVersionAsync(agentVersionId, expectedRowVersion, default);
    }

    /// <summary>Publishes a tool version with the row version the reviewer just read.</summary>
    /// <param name="actor">The publisher.</param>
    /// <param name="toolVersionId">The tool version to publish.</param>
    /// <param name="expectedRowVersion">An explicit token to send; null reads the current one (or sends <see cref="UnknownRowVersion"/> when the actor cannot see the version).</param>
    public static async Task PublishToolAsync(Actor actor, Guid toolVersionId, string? expectedRowVersion = null)
    {
        expectedRowVersion ??= (await actor.ToolReader.GetVersionsAsync(actor.TenantId, new[] { toolVersionId }, default)).FirstOrDefault()?.RowVersion ?? UnknownRowVersion;
        await actor.Tools.PublishVersionAsync(toolVersionId, expectedRowVersion, default);
    }

    /// <summary>Creates a tool, saves a draft as <paramref name="actor"/> and publishes it, returning the published tool version id.</summary>
    /// <param name="actor">The tool's author.</param>
    /// <param name="name">The tool name.</param>
    /// <param name="draft">The draft content, or a read-only tool when null.</param>
    /// <param name="publisher">Who publishes; when null a fresh Approver (a different person from the author) does.</param>
    public static async Task<Guid> PublishedToolVersionAsync(Actor actor, string name, ToolDraft? draft = null, Actor? publisher = null)
    {
        draft ??= ToolDraft();
        var toolId = await actor.Tools.CreateToolAsync(new CreateToolRequest(null, name, "A test tool."), default);
        var versionId = await actor.Tools.SaveDraftVersionAsync(toolId, draft, default);
        // A different person from the author: the fixed Checker, or the second Checker when the author is the Checker.
        publisher ??= ActAs(actor.TenantId, actor.UserId == FixedUser(2) ? FixedUser(3) : FixedUser(2), ApproverCodes);
        await PublishToolAsync(publisher, versionId);
        return versionId;
    }

    /// <summary>A tool name unique to the test run, with the "tst-" prefix so the cleanup script finds the published versions tests cannot delete.</summary>
    public static string UniqueToolName() => FixedTestData.UniqueName("tool");
}
