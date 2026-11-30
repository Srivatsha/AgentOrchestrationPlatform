// File: FixedTestData.cs
// The one place the integration tests learn which tenants, users and service accounts exist in the test database (queue step 16, owner 2026-11-28 and 2026-11-29).
// Every test project that touches the real SQL Server links this file and FixedTestData.sql (see the csproj of tests/AgentPlatform.WebApiGateway.Tests) instead of
// inserting its own tenants, users and service accounts. It depends only on the BCL and Microsoft.Data.SqlClient, like TestDatabase.cs (which it uses for the
// connection string, so it can only ever reach the database named by AGENTPLATFORM_TEST_DATABASE, never AgentPlatformDev).
//
// What it gives a test:
//   * Constants: 3 fixed test tenants (plus the two seed tenants), 25 fixed users, 5 fixed service accounts, and the persona names.
//   * EnsureAsync: idempotent seed (MERGE) from FixedTestData.sql, once per process; also runs the start-of-run sweep once.
//   * LockAsync: a cross-process sp_getapplock scope on Test Settings or Test Isolation that resets the tenant's mutable state at acquire and at release.
//   * UniqueName: a "tst-" prefixed unique name for projects and other named rows (the sweep finds them by the prefix).
//   * CreateScope: a per-test scope that creates projects and memberships and removes every row it tracked, by id, when disposed.
//   * SweepAsync: removes test-prefixed projects older than one hour in the three test tenants, cancels runs left active for over an hour in them and in Acme Corp, and removes
//     any LLM provider key and route, agent tool-call settings row and artifact retention row of Test Main (which must hold none: tests that set provider keys, routes or tenant settings use a locked serialized tenant).
// Seeding writes nothing to the audit chain: it is plain SQL into tenancy.*, which carries no audit trigger (audit rows come from IAuditWriter in application code).
// Tests must not log through this file (it has no logger); failures are thrown or recorded in Scope.CleanupFailures.

using System.Reflection;
using System.Text.RegularExpressions;

using Microsoft.Data.SqlClient;

/// <summary>Fixed tenants, users and service accounts of the test database, and the helpers that keep them correct.</summary>
internal static class FixedTestData
{
    /// <summary>The prefix of every name made by <see cref="UniqueName"/>; the start-of-run sweep deletes projects that carry it.</summary>
    public const string NamePrefix = "tst-";

    /// <summary>The seed tenant "Dev Tenant": read-only lookups, runs in parallel.</summary>
    public static readonly Guid DevTenant = new("11111111-1111-1111-1111-111111111111");

    /// <summary>The seed tenant "Acme Corp": the "other tenant" of cross-tenant checks, runs in parallel.</summary>
    public static readonly Guid AcmeCorp = new("11111111-1111-1111-1111-111111111112");

    /// <summary>"Test Main": everyday tests, parallel; each test makes its own uniquely named projects and rows.</summary>
    public static readonly Guid TestMain = new("33333333-3333-3333-3333-000000000001");

    /// <summary>"Test Settings": quotas, tenant settings, persona and membership changes; serialized with <see cref="LockAsync"/>.</summary>
    public static readonly Guid TestSettings = new("33333333-3333-3333-3333-000000000002");

    /// <summary>"Test Isolation": kept empty, for counts, paging and mass membership; serialized with <see cref="LockAsync"/>.</summary>
    public static readonly Guid TestIsolation = new("33333333-3333-3333-3333-000000000003");

    /// <summary>Persona names (tenancy.Roles.Name). Ids are always looked up by name.</summary>
    public static class Personas
    {
        /// <summary>Tenant administrator.</summary>
        public const string Admin = "Admin";

        /// <summary>Project Owner.</summary>
        public const string ProjectOwner = "Project Owner";

        /// <summary>Author (the "maker").</summary>
        public const string Author = "Author";

        /// <summary>Approver (the "checker").</summary>
        public const string Approver = "Approver";

        /// <summary>Viewer.</summary>
        public const string Viewer = "Viewer";

        /// <summary>Operator (migration 0080): runs and watches workflows.</summary>
        public const string Operator = "Operator";
    }

    /// <summary>The fixed users. Ids are 44444444-4444-4444-4444-0000000000NN; 25 is the cap on fixed users (owner, 2026-11-29).</summary>
    public static class Users
    {
        /// <summary>Test Main: Admin.</summary>
        public static readonly Guid MainAdmin = Id(1);

        /// <summary>Test Main: Project Owner.</summary>
        public static readonly Guid MainProjectOwner = Id(2);

        /// <summary>Test Main: Author (maker).</summary>
        public static readonly Guid MainMaker = Id(3);

        /// <summary>Test Main: a second Author (maker).</summary>
        public static readonly Guid MainMakerTwo = Id(4);

        /// <summary>Test Main: Approver (checker).</summary>
        public static readonly Guid MainChecker = Id(5);

        /// <summary>Test Main: a second Approver (checker).</summary>
        public static readonly Guid MainCheckerTwo = Id(6);

        /// <summary>Test Main: Author and Approver.</summary>
        public static readonly Guid MainMakerChecker = Id(7);

        /// <summary>Test Main: Admin and Approver.</summary>
        public static readonly Guid MainAdminApprover = Id(8);

        /// <summary>Test Main: Viewer.</summary>
        public static readonly Guid MainViewer = Id(9);

        /// <summary>Test Main: a tenant member with no persona.</summary>
        public static readonly Guid MainNoAccess = Id(10);

        /// <summary>Test Main: Operator.</summary>
        public static readonly Guid MainOperator = Id(11);

        /// <summary>A user in no tenant.</summary>
        public static readonly Guid Outsider = Id(12);

        /// <summary>Test Settings: Admin (the only users tests may change; reset by <see cref="LockAsync"/>).</summary>
        public static readonly Guid SettingsAdmin = Id(13);

        /// <summary>Test Settings: Author.</summary>
        public static readonly Guid SettingsAuthor = Id(14);

        /// <summary>Test Settings: Approver.</summary>
        public static readonly Guid SettingsApprover = Id(15);

        /// <summary>Test Settings: Viewer.</summary>
        public static readonly Guid SettingsViewer = Id(16);

        /// <summary>Test Isolation: Admin.</summary>
        public static readonly Guid IsolationAdmin = Id(17);

        /// <summary>Test Isolation: Author.</summary>
        public static readonly Guid IsolationAuthor = Id(18);

        /// <summary>Acme Corp: Admin.</summary>
        public static readonly Guid AcmeAdmin = Id(19);

        /// <summary>Test Main: a second Project Owner (for tests that need two users of that persona).</summary>
        public static readonly Guid MainProjectOwnerTwo = Id(20);

        /// <summary>Test Settings: Project Owner (for membership and persona tests that need an owner beside the Admin; reset by <see cref="LockAsync"/>).</summary>
        public static readonly Guid SettingsProjectOwner = Id(21);

        /// <summary>Test Settings: Operator.</summary>
        public static readonly Guid SettingsOperator = Id(22);

        /// <summary>Test Settings: a tenant member with no persona (counts and membership tests beside the whole-tenant users).</summary>
        public static readonly Guid SettingsNoAccess = Id(23);

        /// <summary>Test Isolation: Project Owner.</summary>
        public static readonly Guid IsolationProjectOwner = Id(24);

        /// <summary>Test Settings: Author and Approver.</summary>
        public static readonly Guid SettingsMakerChecker = Id(25);

        /// <summary>Builds the fixed user id for a sequence number.</summary>
        /// <param name="n">1 to 25.</param>
        /// <returns>44444444-4444-4444-4444-0000000000NN.</returns>
        private static Guid Id(int n) => new($"44444444-4444-4444-4444-{n:D12}");
    }

    /// <summary>The fixed service accounts (ids 55555555-5555-5555-5555-00000000000N; client ids "fixed-sa-...").</summary>
    public static class ServiceAccounts
    {
        /// <summary>Active, holds no permission.</summary>
        public static readonly Guid NoPermission = Id(1);

        /// <summary>Inactive, holds svc.credentials.lease and svc.credentials.revoke (so inactivity is the only reason to refuse it).</summary>
        public static readonly Guid Inactive = Id(2);

        /// <summary>Active, holds svc.credentials.lease only.</summary>
        public static readonly Guid LeaseOnly = Id(3);

        /// <summary>Active, holds svc.credentials.revoke only.</summary>
        public static readonly Guid RevokeOnly = Id(4);

        /// <summary>Active, holds svc.credentials.lease and svc.credentials.revoke.</summary>
        public static readonly Guid LeaseAndRevoke = Id(5);

        /// <summary>Client id of <see cref="NoPermission"/>.</summary>
        public const string NoPermissionClientId = "fixed-sa-no-permission";

        /// <summary>Client id of <see cref="Inactive"/>.</summary>
        public const string InactiveClientId = "fixed-sa-inactive";

        /// <summary>Client id of <see cref="LeaseOnly"/>.</summary>
        public const string LeaseOnlyClientId = "fixed-sa-lease-only";

        /// <summary>Client id of <see cref="RevokeOnly"/>.</summary>
        public const string RevokeOnlyClientId = "fixed-sa-revoke-only";

        /// <summary>Client id of <see cref="LeaseAndRevoke"/>.</summary>
        public const string LeaseAndRevokeClientId = "fixed-sa-lease-revoke";

        /// <summary>Builds the fixed service account id for a sequence number.</summary>
        /// <param name="n">1 to 5.</param>
        /// <returns>55555555-5555-5555-5555-00000000000N.</returns>
        private static Guid Id(int n) => new($"55555555-5555-5555-5555-{n:D12}");
    }

    private static readonly SemaphoreSlim EnsureGate = new(1, 1);

    private static bool _ensured;

    private static readonly Lazy<Dictionary<string, string>> Sections = new(LoadSections);

    /// <summary>Makes a name no other test run uses, carrying the sweep prefix.</summary>
    /// <param name="label">A short readable label, letters, digits and dashes.</param>
    /// <returns>"tst-label-xxxxxxxxxxxx" (12 hex characters of a new GUID).</returns>
    /// <remarks>Steps: 1. Keep the label's letters, digits and dashes (anything else becomes a dash). 2. Append 12 hex characters of a new GUID.</remarks>
    public static string UniqueName(string label) =>
        $"{NamePrefix}{Regex.Replace(label ?? string.Empty, "[^A-Za-z0-9-]", "-")}-{Guid.NewGuid().ToString("N")[..12]}";

    /// <summary>Seeds the fixed data (idempotent) and, once per process, sweeps old test-prefixed projects.</summary>
    /// <param name="cancellationToken">Cancels the wait.</param>
    /// <returns>A task that completes when the fixed data exists.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Return at once when this process already ensured (a gate serializes concurrent first callers in the process).
    /// 2. Run the "seed" section of FixedTestData.sql (it takes its own SQL application lock, so concurrent processes are safe, and it only inserts what is missing).
    /// 3. Sweep test-prefixed projects older than one hour (errors from individual projects are ignored).
    /// 4. Remember that this process is done.
    /// </remarks>
    public static async Task EnsureAsync(CancellationToken cancellationToken = default)
    {
        if (_ensured)
        {
            return;
        }

        await EnsureGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_ensured)
            {
                return;
            }

            await using (var connection = await OpenAsync(cancellationToken).ConfigureAwait(false))
            {
                await RunSectionAsync(connection, "seed", null, cancellationToken).ConfigureAwait(false);
            }

            await SweepAsync(cancellationToken).ConfigureAwait(false);
            _ensured = true;
        }
        finally
        {
            EnsureGate.Release();
        }
    }

    /// <summary>Runs the seed section again even when this process already ensured (used to prove the seed is idempotent).</summary>
    /// <param name="cancellationToken">Cancels the command.</param>
    /// <returns>A task that completes when the seed has run.</returns>
    /// <remarks>Steps: 1. Open a connection. 2. Run the "seed" section (MERGE, inserts only what is missing).</remarks>
    public static async Task ReseedAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await RunSectionAsync(connection, "seed", null, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Removes test-prefixed projects older than one hour in the three test tenants, one project per transaction.</summary>
    /// <param name="cancellationToken">Cancels the sweep.</param>
    /// <returns>The number of projects removed.</returns>
    /// <remarks>
    /// Steps:
    /// 1. List the project ids (the "sweep-list" section).
    /// 2. For each, in its own transaction, delete its memberships and then the project.
    /// 3. A project that still has child rows or a guard trigger refuses the delete (SqlException): roll back and leave it. Those rows are for
    ///    scripts/dev-cleanup-test-data.ps1, which can pause the guard triggers; this sweep never does.
    /// </remarks>
    public static async Task<int> SweepAsync(CancellationToken cancellationToken = default)
    {
        var ids = new List<Guid>();
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using (var list = connection.CreateCommand())
        {
            list.CommandText = Preamble() + Section("sweep-list");
            await using var reader = await list.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                ids.Add(reader.GetGuid(0));
            }
        }

        var removed = 0;
        foreach (var id in ids)
        {
            if (await TryDeleteProjectAsync(connection, id, cancellationToken).ConfigureAwait(false))
            {
                removed++;
            }
        }

        await CancelStaleRunsAsync(connection, cancellationToken).ConfigureAwait(false);
        await RemoveMainProviderKeysAsync(connection, cancellationToken).ConfigureAwait(false);
        return removed;
    }

    /// <summary>
    /// Removes any LLM provider key and any LLM route (with its chain entries) of Test Main. Test Main must hold none: a tenant with its own routes is a tenant with a "declared
    /// override table", for which the Gateway refuses every hint it has no entry for, and a tenant key changes which providers are eligible, so the fake-provider tests of the shared
    /// tenant would find "no available LLM provider". Tests that set provider keys or routes run in Test Settings or Test Isolation under their lock.
    /// </summary>
    /// <param name="connection">An open connection.</param>
    /// <param name="cancellationToken">Cancels the command.</param>
    /// <returns>A task that completes when the delete has run (a SqlException is ignored: the next process sweeps again).</returns>
    /// <remarks>Steps: 1. Delete Test Main's tenant agent settings row (a tenant maximum of tool calls lowers every agent draft of the tenant), its artifact retention row (one per tenant), project keys, tenant keys, route chain entries and routes. 2. Ignore a refusal.</remarks>
    private static async Task RemoveMainProviderKeysAsync(SqlConnection connection, CancellationToken cancellationToken)
    {
        try
        {
            await using var command = connection.CreateCommand();
            command.CommandText = "DELETE FROM agents.TenantAgentSettings WHERE TenantId = @Main; DELETE FROM artifacts.TenantArtifactSettings WHERE TenantId = @Main; DELETE FROM llm.ProjectProviderKeys WHERE TenantId = @Main; DELETE FROM llm.TenantProviderKeys WHERE TenantId = @Main; "
                + "DELETE e FROM llm.RouteChainEntries e JOIN llm.Routes r ON r.RouteId = e.RouteId WHERE r.TenantId = @Main; DELETE FROM llm.Routes WHERE TenantId = @Main;";
            command.Parameters.AddWithValue("@Main", TestMain);
            command.CommandTimeout = 60;
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (SqlException)
        {
            // Left for the next process.
        }
    }

    /// <summary>
    /// Marks runs that a test left Queued, Running or Paused in the fixed tenants (and Acme Corp) Cancelled once their workflow is over an hour old, so runs
    /// that never finish (no worker serves the test task hubs) cannot fill the 50-run active quota of a shared tenant for the next test process.
    /// </summary>
    /// <param name="connection">An open connection.</param>
    /// <param name="cancellationToken">Cancels the command.</param>
    /// <returns>A task that completes when the update has run (a SqlException is ignored: the next process sweeps again).</returns>
    /// <remarks>Steps: 1. Update the non-terminal runs of Test Main, Settings, Isolation and Acme whose workflow definition is more than an hour old. 2. Never delete a row.</remarks>
    private static async Task CancelStaleRunsAsync(SqlConnection connection, CancellationToken cancellationToken)
    {
        try
        {
            await using var command = connection.CreateCommand();
            command.CommandText = @"
                UPDATE r SET Status = 'Cancelled', CompletedAt = SYSUTCDATETIME()
                FROM execution.RunHistory r
                JOIN registry.WorkflowVersions v ON v.WorkflowVersionId = r.WorkflowVersionId
                JOIN registry.WorkflowDefinitions w ON w.WorkflowId = v.WorkflowId
                WHERE r.TenantId IN (@Main, @Settings, @Isolation, @Acme)
                  AND r.Status NOT IN ('Completed', 'Failed', 'Cancelled')
                  AND w.CreatedAt < DATEADD(HOUR, -1, SYSUTCDATETIME());";
            command.Parameters.AddWithValue("@Main", TestMain);
            command.Parameters.AddWithValue("@Settings", TestSettings);
            command.Parameters.AddWithValue("@Isolation", TestIsolation);
            command.Parameters.AddWithValue("@Acme", AcmeCorp);
            command.CommandTimeout = 60;
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (SqlException)
        {
            // Left for the next process.
        }
    }

    /// <summary>Takes the cross-process lock of one mutable fixed tenant and resets it to its fixed state.</summary>
    /// <param name="tenantId"><see cref="TestSettings"/> or <see cref="TestIsolation"/>.</param>
    /// <param name="cancellationToken">Cancels the wait.</param>
    /// <param name="timeout">How long to wait for another holder (default 30 minutes: a whole test project queues behind the others that hold the same fixed tenant).</param>
    /// <returns>The held lock; dispose it (await using) to reset the tenant again and release.</returns>
    /// <exception cref="ArgumentException">The tenant is not one of the two lockable tenants.</exception>
    /// <exception cref="TimeoutException">Another holder kept the lock past the timeout.</exception>
    /// <remarks>
    /// Steps:
    /// 1. Make sure the fixed data exists (<see cref="EnsureAsync"/>).
    /// 2. Open a dedicated connection and take a session-owned sp_getapplock (Exclusive) named for the tenant. The lock lives on that connection, so it works across
    ///    xUnit collections, test projects and processes, and SQL Server frees it if the process dies.
    /// 3. Run the "reset" section for the tenant, so the test starts from the fixed state whatever the previous holder left.
    /// </remarks>
    public static async Task<LockScope> LockAsync(Guid tenantId, CancellationToken cancellationToken = default, TimeSpan? timeout = null)
    {
        if (tenantId != TestSettings && tenantId != TestIsolation)
        {
            throw new ArgumentException("Only the Test Settings and Test Isolation tenants can be locked.", nameof(tenantId));
        }

        await EnsureAsync(cancellationToken).ConfigureAwait(false);
        // Pooling=false: the lock is session-owned, so a failed release must end the physical session, never return it to a pool still holding the lock.
        var connection = await OpenAsync(cancellationToken, "Pooling=false;").ConfigureAwait(false);
        var lockGranted = false;
        try
        {
            await using (var command = connection.CreateCommand())
            {
                command.CommandText = "DECLARE @r INT; EXEC @r = sp_getapplock @Resource = @Resource, @LockMode = N'Exclusive', @LockOwner = N'Session', @LockTimeout = @Timeout; SELECT @r;";
                command.CommandTimeout = 0;
                command.Parameters.AddWithValue("@Resource", LockName(tenantId));
                command.Parameters.AddWithValue("@Timeout", (int)(timeout ?? TimeSpan.FromMinutes(30)).TotalMilliseconds);
                var result = (int)(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!;
                if (result < 0)
                {
                    throw new TimeoutException($"Could not take the fixed test data lock for tenant {tenantId} (sp_getapplock returned {result}).");
                }

                lockGranted = true;
            }

            await RunSectionAsync(connection, "reset", tenantId, cancellationToken).ConfigureAwait(false);
            return new LockScope(connection, tenantId);
        }
        catch
        {
            if (lockGranted)
            {
                await TryReleaseLockAsync(connection, tenantId).ConfigureAwait(false);
            }

            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Creates a per-test scope that removes the rows it tracked, by id, when disposed.</summary>
    /// <returns>The scope; use <c>await using</c> or dispose it in a finally block.</returns>
    public static Scope CreateScope() => new();

    /// <summary>Builds the application lock resource name of a tenant.</summary>
    /// <param name="tenantId">The locked tenant.</param>
    /// <returns>The resource name.</returns>
    private static string LockName(Guid tenantId) => $"AgentPlatform.FixedTestData.{tenantId:D}";

    /// <summary>Best-effort release of a tenant's session application lock when the reset failed after the lock was granted.</summary>
    /// <param name="connection">The connection that owns the lock.</param>
    /// <param name="tenantId">The locked tenant.</param>
    /// <returns>A task that completes when the release was attempted (any failure is ignored: the connection is disposed next and ends the session).</returns>
    /// <remarks>Steps: 1. Run sp_releaseapplock for the tenant's resource with Session ownership. 2. Swallow any SqlException or InvalidOperationException.</remarks>
    private static async Task TryReleaseLockAsync(SqlConnection connection, Guid tenantId)
    {
        try
        {
            await using var release = connection.CreateCommand();
            release.CommandText = "EXEC sp_releaseapplock @Resource = @Resource, @LockOwner = N'Session';";
            release.Parameters.AddWithValue("@Resource", LockName(tenantId));
            release.CommandTimeout = 30;
            await release.ExecuteNonQueryAsync().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is SqlException or InvalidOperationException)
        {
            // The session ends with the (non-pooled) connection, which frees the lock anyway.
        }
    }

    /// <summary>Opens a connection to the test database (TestDatabase.cs decides which; AgentPlatformDev is refused there).</summary>
    /// <param name="cancellationToken">Cancels the open.</param>
    /// <param name="extraSettings">Optional extra connection-string settings, each ending with a semicolon (the lock connection passes Pooling=false).</param>
    /// <returns>An open connection the caller disposes.</returns>
    private static async Task<SqlConnection> OpenAsync(CancellationToken cancellationToken, string extraSettings = "")
    {
        var connection = new SqlConnection(TestDatabase.ConnectionString(extraSettings));
        try
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Runs one named section of FixedTestData.sql (with the preamble) on a connection.</summary>
    /// <param name="connection">An open connection.</param>
    /// <param name="section">"seed" or "reset".</param>
    /// <param name="tenantId">The @TenantId parameter, for sections that take one.</param>
    /// <param name="cancellationToken">Cancels the command.</param>
    /// <returns>A task that completes when the section has run.</returns>
    private static async Task RunSectionAsync(SqlConnection connection, string section, Guid? tenantId, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = Preamble() + Section(section);
        command.CommandTimeout = 120;
        if (tenantId.HasValue)
        {
            command.Parameters.AddWithValue("@TenantId", tenantId.Value);
        }
        else
        {
            // The preamble does not reference @TenantId in sections that take none; nothing to bind.
        }

        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Deletes one project and its memberships in a transaction; refusals are swallowed.</summary>
    /// <param name="connection">An open connection.</param>
    /// <param name="projectId">The project.</param>
    /// <param name="cancellationToken">Cancels the commands.</param>
    /// <returns>True when the project is gone.</returns>
    /// <remarks>Steps: 1. Begin a transaction. 2. Delete the memberships, then the project. 3. Commit; on SqlException roll back and return false.</remarks>
    internal static async Task<bool> TryDeleteProjectAsync(SqlConnection connection, Guid projectId, CancellationToken cancellationToken)
    {
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "DELETE FROM projects.ProjectMembers WHERE ProjectId = @P; DELETE FROM projects.Projects WHERE ProjectId = @P;";
            command.Parameters.AddWithValue("@P", projectId);
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (SqlException)
        {
            try
            {
                await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (InvalidOperationException)
            {
                // The server already ended the transaction.
            }

            return false;
        }
    }

    /// <summary>Returns the preamble of FixedTestData.sql (the text before the first section marker).</summary>
    /// <returns>The preamble SQL.</returns>
    private static string Preamble() => Sections.Value[string.Empty];

    /// <summary>Returns one section of FixedTestData.sql.</summary>
    /// <param name="name">The section name.</param>
    /// <returns>The section SQL.</returns>
    private static string Section(string name) => Sections.Value[name];

    /// <summary>Reads FixedTestData.sql from the assembly and splits it on "-- @@SECTION name" lines.</summary>
    /// <returns>Preamble under the empty key, then each section by name.</returns>
    /// <remarks>Steps: 1. Read the embedded resource FixedTestData.sql (the csproj links it with that LogicalName). 2. Split on marker lines. 3. Key each part by its name.</remarks>
    private static Dictionary<string, string> LoadSections()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("FixedTestData.sql")
            ?? throw new InvalidOperationException("FixedTestData.sql is not embedded: add <EmbeddedResource Include=\"..\\Shared\\FixedTestData.sql\" LogicalName=\"FixedTestData.sql\" /> to the test project.");
        using var reader = new StreamReader(stream);
        var text = reader.ReadToEnd();
        var result = new Dictionary<string, string>();
        var markers = Regex.Matches(text, @"^-- @@SECTION (\S+)\r?$", RegexOptions.Multiline);
        result[string.Empty] = text[..(markers.Count > 0 ? markers[0].Index : text.Length)];
        for (var i = 0; i < markers.Count; i++)
        {
            var start = markers[i].Index + markers[i].Length;
            var end = i + 1 < markers.Count ? markers[i + 1].Index : text.Length;
            result[markers[i].Groups[1].Value] = text[start..end];
        }

        return result;
    }

    /// <summary>A held cross-process lock on one mutable fixed tenant. Dispose resets the tenant again and releases the lock.</summary>
    internal sealed class LockScope : IAsyncDisposable
    {
        private readonly SqlConnection _connection;

        private bool _disposed;

        /// <summary>Creates the scope around the connection that owns the application lock.</summary>
        /// <param name="connection">The open connection holding the session lock.</param>
        /// <param name="tenantId">The locked tenant.</param>
        internal LockScope(SqlConnection connection, Guid tenantId)
        {
            _connection = connection;
            TenantId = tenantId;
        }

        /// <summary>The locked tenant.</summary>
        public Guid TenantId { get; }

        /// <summary>Removes every persona grant of the locked tenant's users (so a test can hold whole-tenant counts or a no-persona member); the grants come back at release.</summary>
        /// <returns>A task that completes when the grants are deleted.</returns>
        /// <remarks>Steps: 1. Delete the tenant's tenancy.TenantUserRoles rows on the lock's own connection. 2. Nothing else changes; <see cref="DisposeAsync"/> runs the reset section, which restores the fixed grants.</remarks>
        public async Task RevokeAllPersonasAsync()
        {
            await using var command = _connection.CreateCommand();
            command.CommandText = "DELETE FROM tenancy.TenantUserRoles WHERE TenantId = @TenantId;";
            command.Parameters.AddWithValue("@TenantId", TenantId);
            await command.ExecuteNonQueryAsync().ConfigureAwait(false);
        }

        /// <summary>Resets the tenant, releases the lock and closes the connection.</summary>
        /// <returns>A task that completes when the lock is released.</returns>
        /// <remarks>
        /// Steps: 1. Run the reset section again so the next holder starts clean. 2. Release the session lock explicitly (a pooled connection would keep it
        /// otherwise). 3. Dispose the connection, also when the reset failed (the failure still propagates after the lock is freed).
        /// </remarks>
        public async ValueTask DisposeAsync()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            try
            {
                await RunSectionAsync(_connection, "reset", TenantId, CancellationToken.None).ConfigureAwait(false);
            }
            finally
            {
                try
                {
                    await using var release = _connection.CreateCommand();
                    release.CommandText = "EXEC sp_releaseapplock @Resource = @Resource, @LockOwner = N'Session';";
                    release.Parameters.AddWithValue("@Resource", LockName(TenantId));
                    await release.ExecuteNonQueryAsync().ConfigureAwait(false);
                }
                finally
                {
                    await _connection.DisposeAsync().ConfigureAwait(false);
                }
            }
        }
    }

    /// <summary>A per-test scope: creates projects and memberships, tracks other rows, and removes them all by id when disposed.</summary>
    internal sealed class Scope : IAsyncDisposable
    {
        private static readonly Regex TableName = new("^[A-Za-z][A-Za-z0-9_]*\\.[A-Za-z][A-Za-z0-9_]*$", RegexOptions.Compiled);

        private static readonly Regex ColumnName = new("^[A-Za-z][A-Za-z0-9_]*$", RegexOptions.Compiled);

        private readonly List<(string Table, string Column, Guid Id)> _rows = new();

        private readonly List<Guid> _projects = new();

        private readonly object _gate = new();

        /// <summary>Failures met while removing rows (a failed removal never fails the test, the sweep retries it an hour later).</summary>
        public List<string> CleanupFailures { get; } = new();

        /// <summary>Creates a uniquely named project with Active status and membership rows, and tracks it for removal.</summary>
        /// <param name="tenantId">The tenant the project belongs to (a fixed test tenant).</param>
        /// <param name="createdBy">The creating user id (a fixed user).</param>
        /// <param name="label">A short label for <see cref="UniqueName"/>.</param>
        /// <param name="members">Members to add: (user id, persona name); personas are looked up by name.</param>
        /// <returns>The project id.</returns>
        /// <remarks>Steps: 1. Insert the project (StatusId 1, Active). 2. Insert each member with the persona's role id looked up by name. 3. Track the project.</remarks>
        public async Task<Guid> CreateProjectAsync(Guid tenantId, Guid createdBy, string label, params (Guid UserId, string Persona)[] members)
        {
            await EnsureAsync().ConfigureAwait(false);
            var projectId = Guid.NewGuid();
            await using var connection = await OpenAsync(CancellationToken.None).ConfigureAwait(false);
            await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync().ConfigureAwait(false);
            await using (var insert = connection.CreateCommand())
            {
                insert.Transaction = transaction;
                insert.CommandText = "INSERT INTO projects.Projects (ProjectId, TenantId, Name, StatusId, CreatedBy) VALUES (@P, @T, @N, 1, @U);";
                insert.Parameters.AddWithValue("@P", projectId);
                insert.Parameters.AddWithValue("@T", tenantId);
                insert.Parameters.AddWithValue("@N", UniqueName(label));
                insert.Parameters.AddWithValue("@U", createdBy);
                await insert.ExecuteNonQueryAsync().ConfigureAwait(false);
            }

            foreach (var (userId, persona) in members)
            {
                await using var member = connection.CreateCommand();
                member.Transaction = transaction;
                member.CommandText = "INSERT INTO projects.ProjectMembers (ProjectId, UserId, RoleId, TenantId) SELECT @P, @U, RoleId, @T FROM tenancy.Roles WHERE Name = @Persona;";
                member.Parameters.AddWithValue("@P", projectId);
                member.Parameters.AddWithValue("@U", userId);
                member.Parameters.AddWithValue("@T", tenantId);
                member.Parameters.AddWithValue("@Persona", persona);
                if (await member.ExecuteNonQueryAsync().ConfigureAwait(false) != 1)
                {
                    throw new InvalidOperationException($"No persona named '{persona}' exists.");
                }
            }

            await transaction.CommitAsync().ConfigureAwait(false);
            lock (_gate)
            {
                _projects.Add(projectId);
            }

            return projectId;
        }

        /// <summary>Tracks a row the test inserted, so it is deleted by id when the scope is disposed.</summary>
        /// <param name="table">"schema.Table" (letters, digits, underscore).</param>
        /// <param name="idColumn">The id column.</param>
        /// <param name="id">The row id.</param>
        /// <remarks>Steps: 1. Validate the names (they go into SQL text). 2. Remember the row; rows are removed newest first.</remarks>
        public void Track(string table, string idColumn, Guid id)
        {
            if (!TableName.IsMatch(table) || !ColumnName.IsMatch(idColumn))
            {
                throw new ArgumentException("Table must be schema.Table and the column a plain identifier.");
            }

            lock (_gate)
            {
                _rows.Add((table, idColumn, id));
            }
        }

        /// <summary>Tracks a project the test inserted itself, so it is removed (memberships first) when the scope is disposed; safe to call from tests running in parallel.</summary>
        /// <param name="projectId">The project id.</param>
        /// <remarks>Steps: 1. Remember the id under the scope's lock. 2. <see cref="DisposeAsync"/> deletes it with its memberships in one transaction.</remarks>
        public void TrackProject(Guid projectId)
        {
            lock (_gate)
            {
                _projects.Add(projectId);
            }
        }

        /// <summary>Removes tracked rows (newest first), then created projects with their memberships, each in its own statement or transaction.</summary>
        /// <returns>A task that completes when removal was attempted.</returns>
        /// <remarks>Steps: 1. Delete tracked rows in reverse order. 2. Delete each created project (memberships first). 3. Record, never throw, any failure.</remarks>
        public async ValueTask DisposeAsync()
        {
            await using var connection = await OpenAsync(CancellationToken.None).ConfigureAwait(false);
            List<(string Table, string Column, Guid Id)> rows;
            List<Guid> projects;
            lock (_gate)
            {
                rows = _rows.ToList();
                projects = _projects.ToList();
            }

            for (var i = rows.Count - 1; i >= 0; i--)
            {
                var (table, column, id) = rows[i];
                try
                {
                    await using var command = connection.CreateCommand();
                    command.CommandText = $"DELETE FROM {table} WHERE {column} = @Id;";
                    command.Parameters.AddWithValue("@Id", id);
                    await command.ExecuteNonQueryAsync().ConfigureAwait(false);
                }
                catch (SqlException ex)
                {
                    CleanupFailures.Add($"{table} {id}: {ex.Message}");
                }
            }

            foreach (var projectId in projects)
            {
                if (!await TryDeleteProjectAsync(connection, projectId, CancellationToken.None).ConfigureAwait(false))
                {
                    CleanupFailures.Add($"projects.Projects {projectId}: still referenced or guarded");
                }
            }
        }
    }
}
