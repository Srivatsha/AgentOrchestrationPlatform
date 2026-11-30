// File: SqlTestSupport.cs
// Shared connection string, real-schema seeding helpers, and a graph-document JSON builder for
// every Infrastructure/ReplayTests test in this project - the same "seed the real
// tenancy/registry/execution rows a real component's own tests already establish" pattern
// AgentPlatform.ApprovalsHitl.Tests/Integration/TestSupport.cs and
// AgentPlatform.AgentRuntime.Tests/Fixtures/RealRunFixture.cs already use, ported here (never
// referenced across test-project boundaries - each chunk's test project owns its own copy of this
// small helper, exactly like every sibling Tier 2 chunk's own test project already does).

namespace AgentPlatform.AgentRunner.Tests.TestSupport;

using System.Text;
using System.Text.Json;

using Microsoft.Data.SqlClient;

/// <summary>Real-database seeding helpers shared by this project's Infrastructure and ReplayTests suites.</summary>
public static class SqlTestSupport
{
    /// <summary>The real local SQL Server instance/database every Tier 1/2 chunk's own tests already run against.</summary>
    public static readonly string ConnectionString = TestDatabase.ConnectionString();

    /// <summary>The pre-existing dev user seeded by build-data-model-migrations' --seed fixtures - reused as WorkflowDefinitions.CreatedBy/WorkflowVersions.AuthorId.</summary>
    public static readonly Guid DevUserId = Guid.Parse("22222222-2222-2222-2222-222222222222");

    /// <summary>
    /// A private Durable Task schema name derived from a test run's task hub name. The SQL
    /// provider does not partition the queue by task hub name, so every test using the shared
    /// <c>dt</c> schema competed with any other worker on the database (including the dev stack's
    /// Agent Runner) - consuming each other's instances. Deriving the schema from the hub name
    /// keeps the worker process, its DTF clients and the approvals host of ONE test on the same
    /// private queue, and every other worker off it.
    /// </summary>
    /// <param name="taskHubName">The test's dedicated task hub name.</param>
    public static string DtfSchemaFor(string taskHubName)
    {
        var hash = System.Security.Cryptography.SHA1.HashData(Encoding.UTF8.GetBytes(taskHubName));
        return "dtt" + Convert.ToHexString(hash)[..12].ToLowerInvariant();
    }

    /// <summary>Best-effort drop of a private schema created by <see cref="DtfSchemaFor"/>; refuses the shared <c>dt</c> schema.</summary>
    /// <param name="schema">A schema name returned by <see cref="DtfSchemaFor"/>.</param>
    public static async Task DropDtfSchemaAsync(string schema)
    {
        if (!schema.StartsWith("dtt", StringComparison.Ordinal))
        {
            throw new ArgumentException("Refusing to drop a schema that is not a private test schema.", nameof(schema));
        }

        try
        {
            var service = new DurableTask.SqlServer.SqlOrchestrationService(
                new DurableTask.SqlServer.SqlOrchestrationServiceSettings(ConnectionString, schema, schema));
            await DtfSchemaGate.RunAsync(() => service.DeleteAsync()).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Cleanup only: a leftover inert private schema harms nothing.
        }
    }

    /// <summary>Opens a fresh, already-open connection to the shared real database.</summary>
    public static async Task<SqlConnection> OpenConnectionAsync()
    {
        var connection = new SqlConnection(ConnectionString);
        await connection.OpenAsync().ConfigureAwait(false);
        return connection;
    }

    /// <summary>
    /// Returns the fixed Test Main tenant (queue step 16): tests no longer insert tenants. The signature is kept so call sites read as before; the name is ignored.
    /// </summary>
    /// <param name="connection">An open connection (unused; the fixed data is ensured on its own connection).</param>
    /// <param name="name">Ignored.</param>
    /// <returns>The id of Test Main.</returns>
    /// <remarks>Steps: 1. Make sure the fixed test data exists (idempotent, once per process). 2. Return Test Main.</remarks>
    public static async Task<Guid> SeedTenantAsync(SqlConnection connection, string name)
    {
        await FixedTestData.EnsureAsync().ConfigureAwait(false);
        return FixedTestData.TestMain;
    }

    /// <summary>
    /// Returns a fixed Test Main user for a role in a test (queue step 16): the user whose display name mentions "approver" is the fixed Checker (Approver persona),
    /// every other one is the fixed Maker (Author persona). Nothing is inserted.
    /// </summary>
    /// <param name="connection">An open connection (unused).</param>
    /// <param name="tenantId">Must be Test Main; the fixed users belong to it.</param>
    /// <param name="displayName">A label saying what the user is for.</param>
    /// <returns>The fixed user id.</returns>
    /// <exception cref="ArgumentException">The tenant is not Test Main.</exception>
    /// <remarks>Steps: 1. Refuse any tenant but Test Main. 2. Map "approver" labels to the Checker, everything else to the Maker.</remarks>
    public static Task<Guid> SeedUserAsync(SqlConnection connection, Guid tenantId, string displayName)
    {
        if (tenantId != FixedTestData.TestMain)
        {
            throw new ArgumentException("The fixed test users belong to Test Main.", nameof(tenantId));
        }

        return Task.FromResult(displayName.Contains("approver", StringComparison.OrdinalIgnoreCase) ? FixedTestData.Users.MainChecker : FixedTestData.Users.MainMaker);
    }

    /// <summary>Checks that <paramref name="userId"/> already holds the named persona in <paramref name="tenantId"/> (the fixed users hold theirs); it never inserts a grant.</summary>
    /// <param name="connection">An open connection.</param>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="userId">The user (a fixed user).</param>
    /// <param name="roleName">The persona name, for example "Admin".</param>
    /// <returns>A task that completes when the grant is confirmed.</returns>
    /// <exception cref="InvalidOperationException">The user does not hold the persona: pick the fixed user that does.</exception>
    /// <remarks>Steps: 1. Count the user's grants of that persona in the tenant. 2. Throw when there is none.</remarks>
    public static async Task GrantRoleAsync(SqlConnection connection, Guid tenantId, Guid userId, string roleName)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = @"
            SELECT COUNT(*) FROM tenancy.TenantUserRoles tur JOIN tenancy.Roles r ON r.RoleId = tur.RoleId
            WHERE tur.TenantId = @TenantId AND tur.UserId = @UserId AND r.Name = @RoleName;";
        command.Parameters.AddWithValue("@TenantId", tenantId);
        command.Parameters.AddWithValue("@UserId", userId);
        command.Parameters.AddWithValue("@RoleName", roleName);
        if ((int)(await command.ExecuteScalarAsync().ConfigureAwait(false))! < 1)
        {
            throw new InvalidOperationException($"Fixed user {userId} does not hold the {roleName} persona in tenant {tenantId}.");
        }
    }

    /// <summary>
    /// Inserts a real <c>registry.WorkflowDefinitions</c> row plus its one <c>registry.WorkflowVersions</c>
    /// row, whose <c>GraphDocument</c> is the given, already-serialized graph JSON (see
    /// <see cref="BuildGraphDocumentJson"/>).
    /// </summary>
    /// <returns>The newly generated WorkflowVersionId - what a real Gateway dispatch's <c>WorkflowVersionId</c> points at.</returns>
    public static async Task<Guid> SeedWorkflowVersionAsync(SqlConnection connection, Guid tenantId, string workflowName, string graphDocumentJson, RowSet? rows = null)
    {
        var workflowId = Guid.NewGuid();
        (rows ?? RowSet.Ambient).AddWorkflow(workflowId);
        var workflowVersionId = Guid.NewGuid();
        var contentHash = System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(graphDocumentJson));

        await using var command = connection.CreateCommand();
        command.CommandText = @"
            INSERT INTO registry.WorkflowDefinitions (WorkflowId, TenantId, Name, Description, CreatedBy, CreatedAt)
            VALUES (@WorkflowId, @TenantId, @Name, 'Seeded by AgentPlatform.AgentRunner.Tests', @DevUserId, SYSUTCDATETIME());

            INSERT INTO registry.WorkflowVersions (WorkflowVersionId, WorkflowId, VersionNumber, GraphDocument, ContentHash, Status, AuthorId, CreatedAt)
            VALUES (@WorkflowVersionId, @WorkflowId, 1, @GraphDocument, @ContentHash, 'Draft', @DevUserId, SYSUTCDATETIME());";
        command.Parameters.AddWithValue("@WorkflowId", workflowId);
        command.Parameters.AddWithValue("@TenantId", tenantId);
        command.Parameters.AddWithValue("@Name", workflowName);
        command.Parameters.AddWithValue("@DevUserId", DevUserId);
        command.Parameters.AddWithValue("@WorkflowVersionId", workflowVersionId);
        command.Parameters.AddWithValue("@GraphDocument", graphDocumentJson);
        command.Parameters.AddWithValue("@ContentHash", contentHash);
        await command.ExecuteNonQueryAsync().ConfigureAwait(false);

        return workflowVersionId;
    }

    /// <summary>
    /// Inserts a real <c>execution.RunHistory</c> row for a specific, caller-chosen RunId (the
    /// DTF orchestration instance id every replay test dispatches under) - the row
    /// <c>hitl.ApprovalTasks</c>' own FK, and <c>ApprovalTaskService.GetOwningTenantIdAsync</c>'s
    /// own join, both require to exist before a Human Approval node's real CreateAsync call can
    /// succeed.
    /// </summary>
    public static async Task SeedRunHistoryAsync(SqlConnection connection, Guid runId, Guid tenantId, Guid workflowVersionId, RowSet? rows = null)
    {
        (rows ?? RowSet.Ambient).AddRun(runId);
        await using var command = connection.CreateCommand();
        command.CommandText = @"
            INSERT INTO execution.RunHistory (RunId, TenantId, WorkflowVersionId, TriggerId, Status, DtfInstanceId, StartedAt, CompletedAt)
            VALUES (@RunId, @TenantId, @WorkflowVersionId, NULL, 'Running', @DtfInstanceId, SYSUTCDATETIME(), NULL);";
        command.Parameters.AddWithValue("@RunId", runId);
        command.Parameters.AddWithValue("@TenantId", tenantId);
        command.Parameters.AddWithValue("@WorkflowVersionId", workflowVersionId);
        command.Parameters.AddWithValue("@DtfInstanceId", runId.ToString());
        await command.ExecuteNonQueryAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// Inserts a real <c>tenancy.TenantQuotas</c> row - the real Credential Broker's
    /// <c>PolicyEvaluatorService</c> fails every checkout CLOSED (Deny, never "no limit") when no
    /// quota row exists at all for the requesting tenant, so this must be seeded before any real
    /// credential checkout this chunk's own tests perform can succeed.
    /// </summary>
    public static async Task SeedTenantQuotaAsync(SqlConnection connection, Guid tenantId)
    {
        // Queue step 16: the fixed tenants already carry their quota row (FixedTestData.sql). This only proves it, so a missing row fails loudly here instead of as a
        // fail-closed Broker denial later. Steps: 1. Count the tenant's quota rows. 2. Throw when there is none.
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM tenancy.TenantQuotas WHERE TenantId = @TenantId;";
        command.Parameters.AddWithValue("@TenantId", tenantId);
        if ((int)(await command.ExecuteScalarAsync().ConfigureAwait(false))! < 1)
        {
            throw new InvalidOperationException($"Tenant {tenantId} has no quota row; use a fixed test tenant.");
        }
    }

    /// <summary>
    /// Inserts a real <c>registry.CredentialScopeDeclarations</c> row - the real Credential
    /// Broker's <c>EfCredentialScopeAuthorizationReader.IsScopeAuthorizedAsync</c> check this
    /// chunk's own real <c>HttpApiSessionProvider.OpenAsync</c> call is authorized under requires
    /// this exact (WorkflowVersionId, TargetType, ScopeName) row to exist before it will ever
    /// issue a lease - never bypassable, per that already-Approved chunk's own policy.
    /// </summary>
    public static async Task SeedCredentialScopeDeclarationAsync(SqlConnection connection, Guid workflowVersionId, string targetType, string scopeName)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = @"
            INSERT INTO registry.CredentialScopeDeclarations (WorkflowVersionId, TargetType, ScopeName)
            VALUES (@WorkflowVersionId, @TargetType, @ScopeName);";
        command.Parameters.AddWithValue("@WorkflowVersionId", workflowVersionId);
        command.Parameters.AddWithValue("@TargetType", targetType);
        command.Parameters.AddWithValue("@ScopeName", scopeName);
        await command.ExecuteNonQueryAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// Serializes a graph document into the exact JSON shape
    /// <c>AgentPlatform.WorkflowRegistry.Application.Mapping.GraphDocumentJsonMapper.FromJson</c> -
    /// and therefore this chunk's own real <c>RegistryWorkflowGraphSource</c> - expects to read
    /// back out of <c>registry.WorkflowVersions.GraphDocument</c>.
    /// </summary>
    public static string BuildGraphDocumentJson(string startNodeId, IReadOnlyList<GraphNodeSeed> nodes, IReadOnlyList<GraphEdgeSeed> edges)
    {
        var dto = new
        {
            StartNodeId = startNodeId,
            Nodes = nodes.Select(n => new { n.NodeId, n.NodeType, DisplayName = (string?)null, n.Properties }),
            Edges = edges.Select(e => new { e.EdgeId, e.FromNodeId, e.ToNodeId, ConditionType = e.ConditionType })
        };

        return JsonSerializer.Serialize(dto);
    }

    /// <summary>
    /// The rows one test, one test class (fixture) or, for the <see cref="Ambient"/> set, the whole test process put into a fixed (shared) tenant, removed by id when it is
    /// disposed (queue step 16: tests share Test Main and must not leave runs, workflows, assets or projects behind; leftover active runs also fill the 50-run quota).
    /// It can also own a <see cref="FixedTestData.LockAsync"/> lock on a serialized tenant (Test Settings or Test Isolation) for tests that need the tenant to themselves.
    /// </summary>
    /// <remarks>
    /// Removal is best effort: each statement runs on its own and a SqlException (a guard trigger, a child row some other table keeps) is traced as a warning, never thrown,
    /// so it cannot hide the test's own result. A run that cannot be deleted is marked Cancelled instead, so it no longer counts against the active-run quota.
    /// </remarks>
    public sealed class RowSet : IAsyncDisposable
    {
        private static readonly Lazy<RowSet> AmbientSet = new(CreateAmbient);

        private readonly object _gate = new();
        private readonly List<Guid> _runs = new();
        private readonly List<Guid> _workflows = new();
        private readonly List<Guid> _projects = new();
        private readonly List<(Guid TenantId, string Name)> _assets = new();
        private readonly List<(string TargetType, string ScopeName)> _scopes = new();
        private readonly List<(Guid TenantId, string TargetType, string ScopeName)> _tenantScopes = new();
        private readonly List<(Guid IntakeId, Guid QueueId)> _intakes = new();
        private readonly FixedTestData.LockScope? _lock;
        private bool _disposed;

        /// <summary>Creates a set that may own a held tenant lock.</summary>
        /// <param name="held">The lock to release after the rows are removed, or null.</param>
        internal RowSet(FixedTestData.LockScope? held = null) => _lock = held;

        /// <summary>The process-wide set that seeds use when the test passes none; it is removed when the test process exits.</summary>
        public static RowSet Ambient => AmbientSet.Value;

        /// <summary>Takes the cross-process lock of a serialized fixed tenant and returns a set that releases it (after removing the rows) when disposed.</summary>
        /// <param name="tenantId">Test Settings or Test Isolation.</param>
        /// <returns>The set holding the lock.</returns>
        /// <remarks>Steps: 1. Take the lock (it resets the tenant to its fixed state). 2. Wrap it so disposing purges the test's rows first and then resets and releases.</remarks>
        public static async Task<RowSet> LockAsync(Guid tenantId) => new(await FixedTestData.LockAsync(tenantId).ConfigureAwait(false));

        /// <summary>The locked tenant when the set owns a lock.</summary>
        public Guid? LockedTenant => _lock?.TenantId;

        /// <summary>Remembers a run row to remove.</summary>
        /// <param name="runId">The run id.</param>
        public void AddRun(Guid runId)
        {
            lock (_gate)
            {
                _runs.Add(runId);
            }
        }

        /// <summary>Remembers a workflow definition (with its versions, promotions and any runs of them) to remove.</summary>
        /// <param name="workflowId">The workflow id.</param>
        public void AddWorkflow(Guid workflowId)
        {
            lock (_gate)
            {
                _workflows.Add(workflowId);
            }
        }

        /// <summary>Remembers a project row (inserted by the test) to remove after its workflows and assets.</summary>
        /// <param name="projectId">The project id.</param>
        public void AddProject(Guid projectId)
        {
            lock (_gate)
            {
                _projects.Add(projectId);
            }
        }

        /// <summary>Remembers assets, by tenant and name, to remove (tenant level and every project level of that name).</summary>
        /// <param name="tenantId">The tenant.</param>
        /// <param name="names">The asset names the test inserted (unique to the test, or the test holds the tenant lock).</param>
        public void AddAssets(Guid tenantId, params string[] names)
        {
            lock (_gate)
            {
                foreach (var name in names)
                {
                    _assets.Add((tenantId, name));
                }
            }
        }

        /// <summary>Remembers an intake (with its stored messages and artifact grants) and the work queue it feeds, to remove (the cleanup script does not touch intakes).</summary>
        /// <param name="intakeId">The intake id.</param>
        /// <param name="queueId">The target work queue id.</param>
        public void AddIntake(Guid intakeId, Guid queueId)
        {
            lock (_gate)
            {
                _intakes.Add((intakeId, queueId));
            }
        }

        /// <summary>Remembers a credential scope a test registered for one tenant (security.TenantCredentialScopes, what adding a login does), to remove.</summary>
        /// <param name="tenantId">The tenant.</param>
        /// <param name="targetType">Mailbox, Relational or Browser.</param>
        /// <param name="scopeName">The scope name the test registered.</param>
        public void AddTenantScope(Guid tenantId, string targetType, string scopeName)
        {
            lock (_gate)
            {
                _tenantScopes.Add((tenantId, targetType, scopeName));
            }
        }

        /// <summary>Remembers a credential scope a test put on the platform's allowed list (registry.AllowedCredentialScopes), to remove.</summary>
        /// <param name="targetType">The credential target type, for example HttpApi.</param>
        /// <param name="scopeName">The scope name the test added.</param>
        public void AddAllowedScope(string targetType, string scopeName)
        {
            lock (_gate)
            {
                _scopes.Add((targetType, scopeName));
            }
        }

        /// <summary>Removes everything remembered, then releases the lock when the set owns one; the process-wide set also does so at process exit.</summary>
        /// <returns>A task that completes when removal was attempted and the lock released.</returns>
        /// <remarks>
        /// Steps:
        /// 1. Do nothing on a second call.
        /// 2. Run the purge statements (runs and their child rows first, then workflows, assets, projects), each on its own; a SqlException becomes a trace warning.
        /// 3. Dispose the owned lock (its reset removes the projects and memberships still in a serialized tenant and restores its fixed state).
        /// </remarks>
        public async ValueTask DisposeAsync()
        {
            lock (_gate)
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
            }

            try
            {
                await PurgeAsync().ConfigureAwait(false);
            }
            finally
            {
                if (_lock is not null)
                {
                    await _lock.DisposeAsync().ConfigureAwait(false);
                }
            }
        }

        /// <summary>Creates the process-wide set and arranges for it to be purged when the process exits.</summary>
        /// <returns>The new ambient set.</returns>
        private static RowSet CreateAmbient()
        {
            var set = new RowSet();
            AppDomain.CurrentDomain.ProcessExit += (_, _) =>
            {
                try
                {
                    set.DisposeAsync().AsTask().GetAwaiter().GetResult();
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Trace.TraceWarning($"Ambient test row purge failed: {ex.Message}");
                }
            };
            return set;
        }

        /// <summary>Runs one statement; a SqlException is traced as a warning.</summary>
        /// <param name="connection">An open connection.</param>
        /// <param name="sql">The statement.</param>
        /// <returns>True when it ran.</returns>
        private static async Task<bool> TryRunAsync(SqlConnection connection, string sql)
        {
            try
            {
                await using var command = connection.CreateCommand();
                command.CommandText = sql;
                command.CommandTimeout = 60;
                await command.ExecuteNonQueryAsync().ConfigureAwait(false);
                return true;
            }
            catch (SqlException ex)
            {
                System.Diagnostics.Trace.TraceWarning($"Test row purge statement refused (SQL error {ex.Number}): {ex.Message}");
                return false;
            }
        }

        /// <summary>Removes the remembered rows by id (Guids are inlined as literals; they cannot carry SQL).</summary>
        /// <returns>A task that completes when every statement ran or was refused.</returns>
        /// <remarks>
        /// Steps:
        /// 1. Collect the run ids: the remembered runs plus every run of a remembered workflow's versions, into a temp table.
        /// 2. Delete the run children, then the runs; any run that stays is marked Cancelled.
        /// 3. Delete the workflows' promotions, history, scope declarations, versions and definitions.
        /// 4. Delete the remembered assets by tenant and name, then the intakes (messages, grants) with their queues, the registered credential scopes, then the projects (with their memberships).
        /// </remarks>
        private async Task PurgeAsync()
        {
            List<Guid> runs;
            List<Guid> workflows;
            List<Guid> projects;
            List<(Guid TenantId, string Name)> assets;
            List<(string TargetType, string ScopeName)> scopes;
            List<(Guid TenantId, string TargetType, string ScopeName)> tenantScopes;
            List<(Guid IntakeId, Guid QueueId)> intakes;
            lock (_gate)
            {
                runs = _runs.Distinct().ToList();
                workflows = _workflows.Distinct().ToList();
                projects = _projects.Distinct().ToList();
                assets = _assets.Distinct().ToList();
                scopes = _scopes.Distinct().ToList();
                tenantScopes = _tenantScopes.Distinct().ToList();
                intakes = _intakes.Distinct().ToList();
            }

            if (runs.Count + workflows.Count + projects.Count + assets.Count + scopes.Count + tenantScopes.Count + intakes.Count == 0)
            {
                return;
            }

            await using var connection = await OpenConnectionAsync().ConfigureAwait(false);
            await TryRunAsync(connection, "CREATE TABLE #r (RunId UNIQUEIDENTIFIER PRIMARY KEY);").ConfigureAwait(false);
            foreach (var batch in runs.Chunk(500))
            {
                await TryRunAsync(connection, $"INSERT INTO #r (RunId) SELECT RunId FROM execution.RunHistory WHERE RunId IN ({Literals(batch)}) AND RunId NOT IN (SELECT RunId FROM #r);").ConfigureAwait(false);
            }

            foreach (var batch in workflows.Chunk(500))
            {
                await TryRunAsync(connection, $@"INSERT INTO #r (RunId) SELECT r.RunId FROM execution.RunHistory r JOIN registry.WorkflowVersions v ON v.WorkflowVersionId = r.WorkflowVersionId
                    WHERE v.WorkflowId IN ({Literals(batch)}) AND r.RunId NOT IN (SELECT RunId FROM #r);").ConfigureAwait(false);
            }

            // security.CredentialAuditLog is deleted here only because tests connect as dbo (the application role is DENY DELETE on it). Test database only
            // (TestDatabase.cs refuses AgentPlatformDev); audit.* is never touched.
            foreach (var table in new[]
            {
                "observability.CostLedger", "execution.RunInputs", "execution.RunOutputs", "execution.RunCancellationRequests", "execution.NodeExecutionLog",
                "execution.EmailSends", "hitl.ApprovalTasks", "knowledge.RunArtifacts", "intake.MessageArtifactGrants", "security.CredentialLeases",
                "security.CredentialAuditLog", "security.SessionRecordingIndex", "artifacts.Artifacts",
            })
            {
                await TryRunAsync(connection, $"DELETE FROM {table} WHERE RunId IN (SELECT RunId FROM #r);").ConfigureAwait(false);
            }

            await TryRunAsync(connection, "DELETE FROM execution.RunHistory WHERE RunId IN (SELECT RunId FROM #r) AND RerunOfRunId IS NOT NULL;").ConfigureAwait(false);
            if (!await TryRunAsync(connection, "DELETE FROM execution.RunHistory WHERE RunId IN (SELECT RunId FROM #r);").ConfigureAwait(false))
            {
                await TryRunAsync(connection, "UPDATE execution.RunHistory SET Status = 'Cancelled', CompletedAt = SYSUTCDATETIME() WHERE RunId IN (SELECT RunId FROM #r) AND Status NOT IN ('Completed', 'Failed', 'Cancelled');").ConfigureAwait(false);
            }

            foreach (var batch in workflows.Chunk(500))
            {
                var ids = Literals(batch);
                await TryRunAsync(connection, $"DELETE FROM registry.PromotionHistory WHERE WorkflowId IN ({ids});").ConfigureAwait(false);
                await TryRunAsync(connection, $"DELETE FROM registry.WorkflowPromotions WHERE WorkflowId IN ({ids});").ConfigureAwait(false);
                await TryRunAsync(connection, $"DELETE FROM registry.CredentialScopeDeclarations WHERE WorkflowVersionId IN (SELECT WorkflowVersionId FROM registry.WorkflowVersions WHERE WorkflowId IN ({ids}));").ConfigureAwait(false);
                await TryRunAsync(connection, $"DELETE FROM registry.WorkflowVersions WHERE WorkflowId IN ({ids});").ConfigureAwait(false);
                await TryRunAsync(connection, $"DELETE FROM registry.WorkflowDefinitions WHERE WorkflowId IN ({ids});").ConfigureAwait(false);
            }

            foreach (var (tenantId, name) in assets)
            {
                try
                {
                    await using var command = connection.CreateCommand();
                    command.CommandText = "DELETE FROM assets.Assets WHERE TenantId = @T AND Name = @N;";
                    command.Parameters.AddWithValue("@T", tenantId);
                    command.Parameters.AddWithValue("@N", name);
                    await command.ExecuteNonQueryAsync().ConfigureAwait(false);
                }
                catch (SqlException ex)
                {
                    System.Diagnostics.Trace.TraceWarning($"Test asset purge refused (SQL error {ex.Number}): {ex.Message}");
                }
            }

            foreach (var (intakeId, queueId) in intakes)
            {
                var id = $"'{intakeId:D}'";
                await TryRunAsync(connection, $"DELETE FROM intake.MessageArtifactGrants WHERE MessageId IN (SELECT MessageId FROM intake.Messages WHERE IntakeId = {id});").ConfigureAwait(false);
                await TryRunAsync(connection, $"DELETE FROM artifacts.Artifacts WHERE IntakeMessageId IN (SELECT MessageId FROM intake.Messages WHERE IntakeId = {id});").ConfigureAwait(false);
                await TryRunAsync(connection, $"DELETE FROM intake.Messages WHERE IntakeId = {id};").ConfigureAwait(false);
                await TryRunAsync(connection, $"DELETE FROM intake.Intakes WHERE IntakeId = {id};").ConfigureAwait(false);
                await TryRunAsync(connection, $"DELETE FROM queues.WorkQueues WHERE QueueId = '{queueId:D}';").ConfigureAwait(false);
            }

            foreach (var (tenantId, targetType, scopeName) in tenantScopes)
            {
                try
                {
                    await using var command = connection.CreateCommand();
                    command.CommandText = "DELETE FROM security.TenantCredentialScopes WHERE TenantId = @T AND TargetType = @Ty AND ScopeName = @S;";
                    command.Parameters.AddWithValue("@T", tenantId);
                    command.Parameters.AddWithValue("@Ty", targetType);
                    command.Parameters.AddWithValue("@S", scopeName);
                    await command.ExecuteNonQueryAsync().ConfigureAwait(false);
                }
                catch (SqlException ex)
                {
                    System.Diagnostics.Trace.TraceWarning($"Test tenant-scope purge refused (SQL error {ex.Number}): {ex.Message}");
                }
            }

            foreach (var (targetType, scopeName) in scopes)
            {
                try
                {
                    await using var command = connection.CreateCommand();
                    command.CommandText = "DELETE FROM registry.AllowedCredentialScopes WHERE TargetType = @Ty AND ScopeName = @S;";
                    command.Parameters.AddWithValue("@Ty", targetType);
                    command.Parameters.AddWithValue("@S", scopeName);
                    await command.ExecuteNonQueryAsync().ConfigureAwait(false);
                }
                catch (SqlException ex)
                {
                    System.Diagnostics.Trace.TraceWarning($"Test allowed-scope purge refused (SQL error {ex.Number}): {ex.Message}");
                }
            }

            foreach (var projectId in projects)
            {
                if (!await FixedTestData.TryDeleteProjectAsync(connection, projectId, CancellationToken.None).ConfigureAwait(false))
                {
                    System.Diagnostics.Trace.TraceWarning($"Test project {projectId} is still referenced or guarded; the sweep or the reset removes it later.");
                }
            }
        }

        /// <summary>Builds a SQL list of Guid literals ('a','b',...).</summary>
        /// <param name="ids">The ids (never empty).</param>
        /// <returns>The comma separated quoted list.</returns>
        private static string Literals(IEnumerable<Guid> ids) => string.Join(",", ids.Select(id => $"'{id:D}'"));
    }

    /// <summary>One node in a graph document being built for seeding, in the Registry's own wire shape.</summary>
    public sealed record GraphNodeSeed(string NodeId, string NodeType, Dictionary<string, string> Properties);

    /// <summary>One edge in a graph document being built for seeding, in the Registry's own wire shape ("Always"/"OnSuccess"/"OnFailure").</summary>
    public sealed record GraphEdgeSeed(string EdgeId, string FromNodeId, string ToNodeId, string ConditionType);
}
