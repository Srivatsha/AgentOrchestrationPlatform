// File: TestSupport.cs
// Shared helpers for the Integration/ test suite - every test in this folder runs against the
// real local SQL Server instance at .\SRI, database the test database (the same database every
// other Tier 1/2 chunk's own real-infrastructure tests use), a real Durable Task Framework task
// hub, and the REAL, unmodified production DI wiring (AddMultiTenancy/AddWorkflowRegistry/
// AddWebApiGatewayCore) - never a hand-rolled substitute for the composition root.
//
// The one test-only piece is FixedTenantResolutionStrategy: AgentPlatform.MultiTenancy's own
// design already anticipates exactly this need (ClaimBasedTenantResolutionStrategy is tried
// first and returns null with no HttpContext.User claims; AddTenantResolutionStrategy<T>()
// appends a fallback strategy tried only after it - this chunk's own OCP extension point, not a
// bypass of it). Running the real TenantResolutionMiddleware.InvokeAsync end to end (rather than
// hand-constructing a fixed ITenantContextAccessor, as build-workflow-registry's own tests do at
// the single-DbContext level) additionally proves this component's and the Registry's DbContexts
// share the correctly-populated ambient tenant within one request-shaped scope.
//
// Tenants and users (queue step 16): this file inserts none. CreateTestTenantAsync, CreateTenantWithPersonaAsync and CreateUserWithPersonaAsync keep their
// old signatures but return the fixed Test Main tenant and fixed users from tests/Shared/FixedTestData.cs; CreateOtherTenantAsync returns Acme Corp for
// cross-tenant checks; GrantPersonaAsync only changes the Test Settings users, under FixedTestData.LockAsync(TestSettings).

using System.Data;
using AgentPlatform.MultiTenancy.Application.Interfaces;
using AgentPlatform.MultiTenancy.Domain.ValueObjects;
using AgentPlatform.MultiTenancy.Infrastructure.DependencyInjection;
using AgentPlatform.MultiTenancy.Infrastructure.Middleware;
using AgentPlatform.WebApiGateway.Infrastructure.DependencyInjection;
using AgentPlatform.WorkflowRegistry.Infrastructure.DependencyInjection;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace AgentPlatform.WebApiGateway.Tests.Integration;

/// <summary>Shared connection string, DI wiring, and tenant/workflow fixture helpers for real-infrastructure integration tests.</summary>
public static class TestSupport
{
    /// <summary>The real local SQL Server instance/database every Tier 1/2 chunk's own tests already run against.</summary>
    public static readonly string ConnectionString = TestDatabase.ConnectionString();

    /// <summary>
    /// Runs left Queued or Running in the shared Test Main and Acme Corp tenants count against their active-run quota (50), and no worker serves the private test
    /// task hub, so they would never finish. This timer marks such runs Cancelled once their workflow is older than 90 seconds, so a long suite never fills the
    /// quota of a shared tenant (a throwaway tenant used to hold them all). It touches only runs of those two tenants and never deletes a row, and only runs of workflows
    /// this process registered through <see cref="RegisterWorkflow"/>, so it can never cancel a run that a concurrent AgentRunner or other project test holds.
    /// </summary>
    private static readonly Timer StaleRunJanitor;

    /// <summary>Workflow ids this process created and registered for the janitor; no other process's workflow is ever in this set.</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, byte> OwnWorkflows = new();

    /// <summary>Registers a workflow this test process created, so the stale-run janitor may cancel its runs once they are older than the cutoff.</summary>
    /// <param name="workflowId">The workflow id the test inserted or created.</param>
    /// <returns>The same id, so a call can wrap the creation expression.</returns>
    /// <remarks>Steps: 1. Remember the id in the process-local set. 2. Return it unchanged.</remarks>
    public static Guid RegisterWorkflow(Guid workflowId)
    {
        OwnWorkflows[workflowId] = 0;
        return workflowId;
    }

    /// <summary>
    /// A per-test-class cleanup for runs a test starts through the Gateway (HTTP or service) in a shared tenant: the test host has no worker, so such runs never complete, and
    /// they would otherwise stay Running (counting against Test Main's quota and cluttering run lists) after the class ends. A class creates one, calls <see cref="Track"/>
    /// for each workflow it makes, and calls <see cref="CancelAsync"/> from its DisposeAsync.
    /// </summary>
    public sealed class RunCleanup
    {
        /// <summary>The workflow ids this class created.</summary>
        private readonly System.Collections.Concurrent.ConcurrentBag<Guid> _workflows = new();

        /// <summary>Remembers a workflow this class created (and registers it with the stale-run janitor too).</summary>
        /// <param name="workflowId">The workflow id.</param>
        /// <returns>The same id, so a call can wrap the creation expression.</returns>
        /// <remarks>Steps: 1. Add the id to this class's bag. 2. Register it with <see cref="RegisterWorkflow"/>. 3. Return it.</remarks>
        public Guid Track(Guid workflowId)
        {
            _workflows.Add(workflowId);
            return RegisterWorkflow(workflowId);
        }

        /// <summary>Marks every non-terminal run of the tracked workflows as Cancelled, the same update the janitor makes but with no age cutoff.</summary>
        /// <returns>A task that completes when the update ran; a SqlException is ignored (the janitor or the next sweep ends the runs later).</returns>
        /// <remarks>Steps: 1. Return when nothing was tracked. 2. Update the open runs whose workflow version belongs to a tracked workflow (ids are Guid "D" text, safe to inline). 3. Swallow SqlException.</remarks>
        public async Task CancelAsync()
        {
            var ids = _workflows.Distinct().ToArray();
            if (ids.Length == 0)
            {
                return;
            }

            try
            {
                await using var connection = new SqlConnection(ConnectionString);
                await connection.OpenAsync();
                await using var command = connection.CreateCommand();
                var list = string.Join(", ", ids.Select(g => "'" + g.ToString("D") + "'"));
                command.CommandText = $@"
                    UPDATE r SET Status = 'Cancelled', CompletedAt = SYSUTCDATETIME()
                    FROM execution.RunHistory r
                    JOIN registry.WorkflowVersions v ON v.WorkflowVersionId = r.WorkflowVersionId
                    WHERE v.WorkflowId IN ({list}) AND r.Status NOT IN ('Completed', 'Failed', 'Cancelled');";
                command.CommandTimeout = 30;
                await command.ExecuteNonQueryAsync();
            }
            catch (SqlException)
            {
                // Left to the janitor / the next sweep.
            }
        }
    }

    /// <summary>Starts <see cref="StaleRunJanitor"/> the first time any member of this class is used.</summary>
    /// <remarks>Steps: 1. Start a timer that runs the cleanup every 15 seconds on a thread-pool thread. 2. The timer lives for the test process.</remarks>
    static TestSupport()
    {
        StaleRunJanitor = new Timer(_ => CancelStaleRunsOnce(), null, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(15));
    }

    /// <summary>Marks Queued/Running runs of Test Main and Acme Corp whose workflow this process registered and that was created more than 90 seconds ago as Cancelled; errors are ignored (the next tick retries).</summary>
    /// <remarks>
    /// Steps: 1. Return when this process registered no workflow. 2. Update the non-terminal runs of the two shared tenants whose workflow is one of this process's registered ids and whose workflow definition is older than the cutoff and that were not deliberately aged (a run with a
    /// StartedAt over 30 minutes old is one a test seeded as "stuck", and is left alone). 2. Swallow every exception: a busy database must not fail a test, and an exception
    /// escaping a timer callback would end the test host.
    /// </remarks>
    private static void CancelStaleRunsOnce()
    {
        try
        {
            var own = OwnWorkflows.Keys.ToArray();
            if (own.Length == 0)
            {
                return; // nothing this process created: touch nothing
            }

            using var connection = new SqlConnection(ConnectionString);
            connection.Open();
            using var command = connection.CreateCommand();
            // Guid.ToString("D") output only (hex and dashes): safe to inline, and bounded by the tests' own workflow count.
            var ownList = string.Join(", ", own.Select(g => "'" + g.ToString("D") + "'"));
            command.CommandText = $@"
                UPDATE r SET Status = 'Cancelled', CompletedAt = SYSUTCDATETIME()
                FROM execution.RunHistory r
                JOIN registry.WorkflowVersions v ON v.WorkflowVersionId = r.WorkflowVersionId
                JOIN registry.WorkflowDefinitions w ON w.WorkflowId = v.WorkflowId
                WHERE r.TenantId IN (@Main, @Acme)
                  AND w.WorkflowId IN ({ownList})
                  AND r.Status NOT IN ('Completed', 'Failed', 'Cancelled')
                  AND w.CreatedAt < DATEADD(SECOND, -90, SYSUTCDATETIME())
                  AND (r.StartedAt IS NULL OR r.StartedAt > DATEADD(MINUTE, -30, SYSUTCDATETIME()));";
            command.Parameters.AddWithValue("@Main", FixedTestData.TestMain);
            command.Parameters.AddWithValue("@Acme", FixedTestData.AcmeCorp);
            command.CommandTimeout = 20;
            command.ExecuteNonQuery();
        }
        catch (Exception)
        {
            // Busy, timed out or momentarily unavailable: the next tick tries again. Nothing thrown from a timer callback may reach the test host.
        }
    }

    /// <summary>
    /// The Durable Task schema every Gateway test dispatches into. Deliberately NOT the shared
    /// <c>dt</c> schema: the SQL provider does not partition by task hub name, so runs these tests
    /// leave Pending on <c>dt</c> are claimed (and failed) by any Agent Runner worker on the same
    /// database - e.g. the one the dev stack now runs. A private schema nobody serves keeps test
    /// instances inert, and keeps a dev worker's real runs safe from test noise.
    /// </summary>
    public const string DtfSchemaName = "dtgwtests";

    /// <summary>
    /// Creates <see cref="DtfSchemaName"/> if needed. Host-based tests get this from the Gateway's
    /// own DurableTaskSchemaEnsureHostedService; the plain DI container below never starts hosted
    /// services, so it must do it explicitly before the first dispatch.
    /// </summary>
    /// <remarks>
    /// Steps (build-test-stability): (1) run once per test process, not once per test: every call took the provider's database-wide schema lock,
    /// where it queued behind other suites' schema creates and timed out after 30 s ("Execution Timeout Expired"); (2) take the cross-process
    /// DtfSchemaGate so it waits in managed code instead of on a SQL timeout.
    /// </remarks>
    private static void EnsureDtfSchema() => _ = DtfSchemaEnsured.Value;

    private static readonly Lazy<bool> DtfSchemaEnsured = new(() =>
    {
        var service = new DurableTask.SqlServer.SqlOrchestrationService(
            new DurableTask.SqlServer.SqlOrchestrationServiceSettings(ConnectionString, "AgentPlatformGatewayTests", DtfSchemaName));
        DtfSchemaGate.RunAsync(() => service.CreateIfNotExistsAsync()).GetAwaiter().GetResult();
        return true;
    }, LazyThreadSafetyMode.PublicationOnly); // PublicationOnly: a failed attempt is not cached, the next test tries again (the call is idempotent).

    /// <summary>
    /// Builds the real production DI container (AddMultiTenancy + AddWorkflowRegistry +
    /// AddWebApiGatewayCore, exactly as Api/Program.cs wires them), plus a test-only fallback
    /// tenant resolution strategy.
    /// </summary>
    public static ServiceProvider BuildServiceProvider(IDictionary<string, string?>? extraConfiguration = null, Action<IServiceCollection>? configureServices = null)
    {
        var settings = new Dictionary<string, string?>
        {
            ["ConnectionStrings:Gateway"] = ConnectionString,
            ["ConnectionStrings:WorkflowRegistry"] = ConnectionString,
            ["DurableTask:TaskHubName"] = "AgentPlatformGatewayTests",
            ["DurableTask:SchemaName"] = DtfSchemaName,
            ["Gateway:Environment"] = "Dev"
        };
        foreach (var (key, value) in extraConfiguration ?? new Dictionary<string, string?>())
        {
            settings[key] = value;
        }

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();

        EnsureDtfSchema();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddWebApiGatewayCore(configuration);
        services.AddTenantResolutionStrategy<FixedTenantResolutionStrategy>();
        configureServices?.Invoke(services);

        return services.BuildServiceProvider();
    }

    /// <summary>
    /// Runs <paramref name="body"/> with the ambient tenant resolved to <paramref name="tenantId"/>,
    /// via the real TenantResolutionMiddleware and a fresh DI scope - every service
    /// <paramref name="body"/> resolves from the given <see cref="IServiceProvider"/> sees the
    /// same, correctly populated ambient tenant.
    /// </summary>
    public static async Task RunAsTenantAsync(IServiceProvider root, Guid tenantId, Func<IServiceProvider, Task> body)
    {
        using var scope = root.CreateScope();
        var scopedProvider = scope.ServiceProvider;

        FixedTenantResolutionStrategy.CurrentTestTenantId.Value = tenantId;
        try
        {
            var middleware = new TenantResolutionMiddleware(_ => body(scopedProvider), NullLogger<TenantResolutionMiddleware>.Instance);
            var strategies = scopedProvider.GetServices<ITenantResolutionStrategy>();
            var accessor = scopedProvider.GetRequiredService<TenantContextAccessor>();
            var httpContext = new DefaultHttpContext();

            await middleware.InvokeAsync(httpContext, strategies, accessor).ConfigureAwait(false);
        }
        finally
        {
            FixedTenantResolutionStrategy.CurrentTestTenantId.Value = null;
        }
    }

    /// <summary>
    /// Returns the fixed "Test Main" tenant and its fixed Admin user (queue step 16: no test inserts tenants or users of its own).
    /// The signature is the one tests have always called; the tenant is now shared and parallel-safe, so a test makes its own uniquely
    /// named projects and rows inside it (see <see cref="FixedTestData.UniqueName"/>) and never counts the whole tenant.
    /// </summary>
    /// <returns>The Test Main tenant id and the Test Main Admin user id.</returns>
    /// <remarks>Steps: 1. Make sure the fixed data exists. 2. Return the fixed ids.</remarks>
    public static async Task<(Guid TenantId, Guid AuthorUserId)> CreateTestTenantAsync()
    {
        await FixedTestData.EnsureAsync().ConfigureAwait(false);
        return (FixedTestData.TestMain, FixedTestData.Users.MainAdmin);
    }

    /// <summary>
    /// Returns the fixed "other tenant" for cross-tenant checks: Acme Corp and its fixed Admin user. Nothing in Acme may be changed by a test.
    /// </summary>
    /// <returns>The Acme Corp tenant id and the Acme Admin user id.</returns>
    /// <remarks>Steps: 1. Make sure the fixed data exists. 2. Return the fixed ids.</remarks>
    public static async Task<(Guid TenantId, Guid UserId)> CreateOtherTenantAsync()
    {
        await FixedTestData.EnsureAsync().ConfigureAwait(false);
        return (FixedTestData.AcmeCorp, FixedTestData.Users.AcmeAdmin);
    }

    /// <summary>Returns the fixed Test Main user that holds <paramref name="personaName"/> (the primary user of that persona).</summary>
    /// <param name="personaName">Admin, Project Owner, Author, Approver, Viewer or Operator.</param>
    /// <returns>The fixed user id.</returns>
    /// <exception cref="ArgumentException">No fixed Test Main user holds that persona.</exception>
    /// <remarks>Steps: 1. Map the persona to its fixed user. 2. Refuse an unknown persona.</remarks>
    public static Guid MainUserFor(string personaName) => personaName switch
    {
        FixedTestData.Personas.Admin => FixedTestData.Users.MainAdmin,
        FixedTestData.Personas.ProjectOwner => FixedTestData.Users.MainProjectOwner,
        FixedTestData.Personas.Author => FixedTestData.Users.MainMaker,
        FixedTestData.Personas.Approver => FixedTestData.Users.MainChecker,
        FixedTestData.Personas.Viewer => FixedTestData.Users.MainViewer,
        FixedTestData.Personas.Operator => FixedTestData.Users.MainOperator,
        _ => throw new ArgumentException($"No fixed Test Main user holds the persona '{personaName}'.", nameof(personaName)),
    };

    /// <summary>
    /// Replaces the persona a fixed Test Settings user holds. Only the Test Settings users may be changed (a fixed Test Main, Acme or
    /// Isolation user is never mutated); take <c>FixedTestData.LockAsync(FixedTestData.TestSettings)</c> around the test, which resets
    /// the user at acquire and release.
    /// </summary>
    /// <param name="tenantId">Must be the Test Settings tenant.</param>
    /// <param name="userId">One of the four fixed Test Settings users.</param>
    /// <param name="personaName">The seeded persona name.</param>
    /// <exception cref="InvalidOperationException">The tenant or user is not a Test Settings one.</exception>
    /// <remarks>Steps: 1. Refuse anything but Test Settings and its users. 2. Replace the persona grant with the named persona (an unknown persona throws).</remarks>
    public static async Task GrantPersonaAsync(Guid tenantId, Guid userId, string personaName)
    {
        var settingsUsers = new[] { FixedTestData.Users.SettingsAdmin, FixedTestData.Users.SettingsAuthor, FixedTestData.Users.SettingsApprover, FixedTestData.Users.SettingsViewer };
        if (tenantId != FixedTestData.TestSettings || !settingsUsers.Contains(userId))
        {
            throw new InvalidOperationException("Only the fixed Test Settings users can be given another persona, under FixedTestData.LockAsync(TestSettings).");
        }

        await using var connection = new SqlConnection(ConnectionString);
        await connection.OpenAsync().ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = @"
            DELETE FROM tenancy.TenantUserRoles WHERE TenantId = @TenantId AND UserId = @UserId;
            INSERT INTO tenancy.TenantUserRoles (TenantId, UserId, RoleId)
            SELECT @TenantId, @UserId, RoleId FROM tenancy.Roles WHERE Name = @Persona;
            IF @@ROWCOUNT <> 1 THROW 50000, 'Unknown persona.', 1;";
        command.Parameters.AddWithValue("@TenantId", tenantId);
        command.Parameters.AddWithValue("@UserId", userId);
        command.Parameters.AddWithValue("@Persona", personaName);
        await command.ExecuteNonQueryAsync().ConfigureAwait(false);
    }

    /// <summary>Returns the fixed Test Main tenant and the fixed user holding <paramref name="personaName"/> in it.</summary>
    /// <param name="personaName">The seeded persona name.</param>
    /// <returns>The Test Main tenant id and the fixed user id.</returns>
    /// <remarks>Steps: 1. Make sure the fixed data exists. 2. Return Test Main and <see cref="MainUserFor"/>.</remarks>
    public static async Task<(Guid TenantId, Guid UserId)> CreateTenantWithPersonaAsync(string personaName)
    {
        await FixedTestData.EnsureAsync().ConfigureAwait(false);
        return (FixedTestData.TestMain, MainUserFor(personaName));
    }

    /// <summary>
    /// Returns a SECOND fixed Test Main user holding <paramref name="personaName"/> (different from the primary user of <see cref="MainUserFor"/>),
    /// for tests that need two users of one persona: Admin gives Admin+Approver, Project Owner gives Project Owner Two, Author gives Maker Two, Approver gives Checker Two,
    /// Viewer gives the only Viewer, and <c>null</c> gives the No Access member. No user is created.
    /// </summary>
    /// <param name="tenantId">Must be the Test Main tenant.</param>
    /// <param name="personaName">The persona, or <c>null</c> for a tenant member who holds no persona at all.</param>
    /// <returns>The fixed user id.</returns>
    /// <exception cref="InvalidOperationException">The tenant is not Test Main, or no second fixed user holds that persona.</exception>
    /// <remarks>Steps: 1. Refuse a tenant other than Test Main. 2. Map the persona to its second fixed user.</remarks>
    public static async Task<Guid> CreateUserWithPersonaAsync(Guid tenantId, string? personaName)
    {
        if (tenantId != FixedTestData.TestMain)
        {
            throw new InvalidOperationException("Second users exist in the Test Main tenant only.");
        }

        await FixedTestData.EnsureAsync().ConfigureAwait(false);
        return personaName switch
        {
            null => FixedTestData.Users.MainNoAccess,
            FixedTestData.Personas.Admin => FixedTestData.Users.MainAdminApprover,
            FixedTestData.Personas.ProjectOwner => FixedTestData.Users.MainProjectOwnerTwo,
            FixedTestData.Personas.Author => FixedTestData.Users.MainMakerTwo,
            FixedTestData.Personas.Approver => FixedTestData.Users.MainCheckerTwo,
            FixedTestData.Personas.Viewer => FixedTestData.Users.MainViewer,
            _ => throw new InvalidOperationException($"There is no second fixed Test Main user for the persona '{personaName}'."),
        };
    }

    /// <summary>
    /// Holds the Test Isolation (or Test Settings) lock for a test that counts whole-tenant rows, and removes the workflow, run, approval, queue and asset rows the test left in the
    /// tenant when it is disposed (the tenant must stay empty for the next holder; the lock's own reset removes projects, memberships, quotas and settings).
    /// When a test holds both locks it takes Settings first, then Isolation, and releases them in the opposite order.
    /// </summary>
    public sealed class IsolationLock : IAsyncDisposable
    {
        private readonly FixedTestData.LockScope _lock;

        private IsolationLock(FixedTestData.LockScope scope) => _lock = scope;

        /// <summary>The locked tenant: Test Isolation (or Test Settings when asked for).</summary>
        public Guid TenantId => _lock.TenantId;

        /// <summary>Takes the lock of Test Isolation (default) or Test Settings (the tenant is reset to its fixed state on acquire) and purges workflow, run and asset rows a crashed holder left.</summary>
        /// <param name="tenantId">Test Isolation (the default) or Test Settings.</param>
        /// <returns>The held lock; dispose it (await using) at the end of the test.</returns>
        /// <remarks>Steps: 1. Take the lock. 2. Purge the tenant's workflow, run and asset rows.</remarks>
        public static async Task<IsolationLock> AcquireAsync(Guid? tenantId = null)
        {
            var held = new IsolationLock(await FixedTestData.LockAsync(tenantId ?? FixedTestData.TestIsolation).ConfigureAwait(false));
            await PurgeAsync(held.TenantId).ConfigureAwait(false);
            return held;
        }

        /// <summary>Removes the rows the test created in the Isolation tenant, then releases the lock (which resets the tenant again).</summary>
        /// <returns>A task that completes when the lock is released.</returns>
        /// <remarks>Steps: 1. Purge the rows. 2. Release the lock, whose reset removes projects, memberships and settings.</remarks>
        public async ValueTask DisposeAsync()
        {
            try
            {
                await PurgeAsync(TenantId).ConfigureAwait(false);
            }
            finally
            {
                await _lock.DisposeAsync().ConfigureAwait(false);
            }
        }

        /// <summary>Removes the rows a test left in the locked tenant (workflows, runs, approvals, queues, artifacts, cost ledger, assets and the rest of <see cref="LockedTenantPurge"/>).</summary>
        /// <param name="tenantId">The locked tenant.</param>
        /// <returns>A task that completes when every purge statement ran or was refused.</returns>
        /// <remarks>Steps: 1. Delegate to the shared LockedTenantPurge, which runs each statement on its own and traces a refusal as a warning, never throwing.</remarks>
        private static Task PurgeAsync(Guid tenantId) => LockedTenantPurge.PurgeAsync(tenantId);
    }

    /// <summary>Test-only fallback <see cref="ITenantResolutionStrategy"/> - see this file's own header.</summary>
    public sealed class FixedTenantResolutionStrategy : ITenantResolutionStrategy
    {
        /// <summary>The tenant the next <see cref="TryResolveAsync"/> call resolves to - set by <see cref="RunAsTenantAsync"/>.</summary>
        public static readonly AsyncLocal<Guid?> CurrentTestTenantId = new();

        /// <inheritdoc />
        public Task<TenantId?> TryResolveAsync(HttpContext context) =>
            Task.FromResult(CurrentTestTenantId.Value is { } id ? new TenantId(id) : (TenantId?)null);
    }
}
