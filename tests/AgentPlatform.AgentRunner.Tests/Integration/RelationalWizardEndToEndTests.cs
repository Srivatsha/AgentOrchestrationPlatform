// File: RelationalWizardEndToEndTests.cs
// The DEFINITION-OF-DONE proof of build-connection-wizard part B (SKILL.md deliverable 8, threat model controls W29 to W34, W40; closes R45): "a SQL Server connection created in the wizard
// tests and discovers with a vault-delivered login, and a run reads through it", with NOTHING between the user and the database doubled except the vault's backing store:
//   * the REAL wizard services (ConnectionWizardService, ConnectionApprovalService, RelationalWizardService) over the real platform stores of the test database, a maker and a second person;
//   * a REAL Credential Broker PROCESS (the Development secret provider holds the lab login under the tenant-bound path credentials/<tenant>/relational/db-read as { username, password });
//   * the REAL Runner composition (AddAgentRunnerInfrastructureCore, environment Development, NO integrated opt-in): BrokerDatabaseLoginSource, the relational job worker (Test and Discover jobs
//     claimed from connectors.RelationalIntrospectionJobs), the real SqlServer provider with the platform fingerprint, the real SQL details reader, the real tool runtime;
//   * the throwaway lab database DemoLabErpTest_Wiz (seeded by the lab's own seeder) and its read-only login demolab_reader_test_wiz: BOTH are DROPPED in a finally block. DemoLabErp,
//     demolab_reader and every other database and login are never touched (the seeder is handed a connection string that is verified to name the throwaway database).
// Proven in order: the Test job runs with a run-less probe lease and the read-only login (no write warning); the Discover job lists the lab's tables and views; the user's ticks generate the owned
// definition; a second person approves (the definition is Published and the connection Active in one approval); a run's tool call reads rows through a per-call run lease that is revoked when the
// step ends; the login password appears in NO audit row, lease row, Runner log, step output or DTF payload (R45, W33); the audit trail holds runner.database.login-delivered for the job and the run.
// QA-B04: every lease (the test job, the discover job, the direct run call and the tool-node run) exists as a row and has RevokedAt set. QA-B05: ONE run goes through the real DTF orchestration and a
// tool.run node (a published tool pinned to the generated definition and the connection) and reads a lab view that returns SUSER_NAME(), proving the read executed as the vault login; the password
// marker is searched for in every content column of the task hub's History and Payloads tables and in the Broker process output.
// The test is [LAB]: it FAILS when AGENTPLATFORM_REQUIRE_LIVE=1 and the lab cannot be built, and is skipped with a clear reason otherwise.
// QA-D07 (build-destination-simplification): a second test, with NO lab database, proves the negative: a submitted Draft on a scope an Active connection binds to another server gets no login
// (no lease, LOGIN_REFUSED, audited ScopeBoundElsewhere).
// Queue step 16: runs in the fixed Test Main tenant (AgentInvokeTestSupport.CreateWorldAsync) as its fixed Maker and Checker; every name it creates carries the tst- prefix.

using AgentPlatform.Tests.Shared;
using System.Diagnostics;
using System.Text.Json;
using AgentPlatform.AgentCatalog.Application.Connectors;
using AgentPlatform.AgentCatalog.Application.Connectors.Wizard;
using AgentPlatform.AgentCatalog.Application.Interfaces;
using AgentPlatform.AgentCatalog.Application.Services;
using AgentPlatform.AgentCatalog.Infrastructure.Persistence;
using AgentPlatform.AgentRunner.Infrastructure.DependencyInjection;
using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentRunner.Infrastructure.NodeExecutors;
using AgentPlatform.AgentRunner.Infrastructure.Orchestration;
using AgentPlatform.AgentRunner.Tests.TestSupport;
using static AgentPlatform.AgentRunner.Tests.TestSupport.ControlFlowSeeding;
using AgentPlatform.AgentToolkit.Application.Manifests;
using AgentPlatform.AgentToolkit.Infrastructure.Import;
using AgentPlatform.Audit.Infrastructure;
using AgentPlatform.MultiTenancy.Application.Interfaces;
using AgentPlatform.MultiTenancy.Domain.ValueObjects;
using AgentPlatform.RelationalEngine.Application.Execution;
using AgentPlatform.RelationalEngine.Application.Login;
using AgentPlatform.RelationalEngine.Domain;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using AgentPlatform.RelationalEngine.Application.Validation;

namespace AgentPlatform.AgentRunner.Tests.Integration;

/// <summary>The wizard to Broker to Runner to lab database proof.</summary>
public sealed class RelationalWizardEndToEndTests
{
    private const string LabDatabase = "DemoLabErpTest_Wiz";
    private const string LabReader = "demolab_reader_test_wiz";

    private sealed class FixedCaller : ICallerContextAccessor
    {
        public FixedCaller(Guid userId) => CurrentUserId = userId;

        public Guid CurrentUserId { get; }
    }

    private sealed class FixedTenant : ITenantContextAccessor
    {
        public FixedTenant(Guid tenantId) => Current = new TenantId(tenantId);

        public TenantId Current { get; }
    }

    private sealed class FixedPermissions : IPermissionChecker
    {
        private readonly HashSet<string> _codes;

        public FixedPermissions(IEnumerable<string> codes) => _codes = new HashSet<string>(codes);

        public Task<bool> HasPermissionAsync(Guid tenantId, Guid userId, string permissionCode) => Task.FromResult(_codes.Contains(permissionCode));
    }

    private sealed class Engines : IRegisteredEngineSource
    {
        public Task<RegisteredEngines> GetAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new RegisteredEngines(new Dictionary<string, IReadOnlySet<string>> { ["HttpApi"] = new HashSet<string> { "generic" }, ["Relational"] = new HashSet<string> { "SqlServer" } }));
    }

    private sealed class Audit : IRelationalWizardAudit, IConnectionWizardAudit
    {
        public Task RecordJobRequestAsync(Guid tenantId, Guid userId, Guid connectionId, Guid jobId, string kind, string? refusalCode, bool required, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task RecordAsync(WizardAuditEvent auditEvent, bool required, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed record Caller(IConnectionWizardService Wizard, IConnectionApprovalService Approvals, IRelationalWizardService Relational, Guid UserId);

    private static Caller CallerFor(Guid tenantId, Guid userId, params string[] codes)
    {
        var guard = new CatalogCallerGuard(new FixedTenant(tenantId), new FixedCaller(userId), new FixedPermissions(codes), NullLogger<CatalogCallerGuard>.Instance);
        var connections = new SqlConnectionStore(TestDatabase.ConnectionString());
        var engines = new Engines();
        EngineManifestValidator validator = new ConnectorManifestValidator();
        var policy = new DatabaseTargetPolicy(new RelationalEngineOptions(), "Development");
        var checker = new RelationalDetailsChecker(policy);
        var jobs = new SqlRelationalJobStore(TestDatabase.ConnectionString());
        var types = new ConnectionTypeCatalog(new IConnectionTypeRegistration[] { new RestConnectionTypeRegistration(), new SqlServerConnectionTypeRegistration() });
        var baseUrl = new BaseUrlPolicy(false, true, AgentPlatform.CredentialHosts.Domain.PlatformEndpointSet.Empty);
        var audit = new Audit();
        return new Caller(
            new ConnectionWizardService(new SqlConnectionWizardStore(TestDatabase.ConnectionString()), connections, engines, validator, types, baseUrl, guard, NullLogger<ConnectionWizardService>.Instance, checker, jobs),
            new ConnectionApprovalService(new SqlConnectionApprovalStore(TestDatabase.ConnectionString()), connections, engines, validator, baseUrl, guard, NullLogger<ConnectionApprovalService>.Instance, audit, null, checker),
            new RelationalWizardService(new SqlRelationalDetailsStore(TestDatabase.ConnectionString()), jobs, checker, guard, NullLogger<RelationalWizardService>.Instance, audit),
            userId);
    }

    private static string SeederProject()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "AgentOrchestrationPlatform.sln")))
        {
            directory = directory.Parent;
        }

        return Path.Combine(directory?.FullName ?? string.Empty, "demo-lab", "erp-db", "AgentPlatform.DemoLab.ErpDb.csproj");
    }

    // Connect Timeout=90 (build-test-stability): this string is also handed to the lab seeder process, which failed with a connection timeout while
    // other suites loaded the shared SQL Server; SqlClient's 15-second default is too short there.
    private static string AdminString(string database) => $@"Server=.\SRI;Database={database};Trusted_Connection=True;TrustServerCertificate=True;Encrypt=Optional;Connect Timeout=90";

    private static async Task AdminAsync(string database, string sql)
    {
        await using var connection = new SqlConnection(AdminString(database));
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.CommandTimeout = 120;
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<string?> ScalarTextAsync(string database, string sql, params (string Name, object? Value)[] parameters)
    {
        await using var connection = new SqlConnection(AdminString(database));
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        return Convert.ToString(await command.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture);
    }

    private static async Task RunSeederAsync(string password, string labRoot, params string[] arguments)
    {
        var connectionIndex = Array.IndexOf(arguments, "--connection");
        Assert.Equal(LabDatabase, new SqlConnectionStringBuilder(arguments[connectionIndex + 1]).InitialCatalog);
        var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var argument in new[] { "run", "--project", SeederProject(), "--no-launch-profile", "--" }.Concat(arguments))
        {
            start.ArgumentList.Add(argument);
        }

        start.Environment["MSBUILDDISABLENODEREUSE"] = "1";
        start.Environment["DEMOLAB_READER_LOGIN"] = LabReader;
        start.Environment["DEMOLAB_READER_PASSWORD"] = password;
        start.Environment["DEMOLAB_ROOT"] = labRoot;
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(300_000))
        {
            process.Kill(true);
            Assert.Fail("the lab seeder did not finish in five minutes");
        }

        Assert.True(process.ExitCode == 0, $"lab seeder '{arguments[0]}' exited {process.ExitCode}: {(await output).Replace(password, "***")} {(await error).Replace(password, "***")}");
    }

    private static Task DropLabAsync() => AdminAsync(
        "master",
        $@"DECLARE @sid int, @cmd varchar(20);
           DECLARE c CURSOR LOCAL FAST_FORWARD FOR SELECT s.session_id FROM sys.dm_exec_sessions s WHERE s.login_name = N'{LabReader}' AND s.session_id <> @@SPID;
           OPEN c; FETCH NEXT FROM c INTO @sid;
           WHILE @@FETCH_STATUS = 0 BEGIN SET @cmd = 'KILL ' + CAST(@sid AS varchar(10)); EXEC(@cmd); FETCH NEXT FROM c INTO @sid; END
           CLOSE c; DEALLOCATE c;
           IF DB_ID(N'{LabDatabase}') IS NOT NULL BEGIN ALTER DATABASE [{LabDatabase}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{LabDatabase}]; END
           IF EXISTS (SELECT 1 FROM sys.server_principals WHERE name = N'{LabReader}') DROP LOGIN [{LabReader}];");

    /// <summary>One lease row of the run or the jobs of this test.</summary>
    private sealed record LeaseRow(Guid LeaseId, Guid? RunId, Guid? JobId, DateTime? RevokedAt);

    /// <summary>Reads the lease rows of two runs and two jobs (plain SQL on the platform test database).</summary>
    private static async Task<List<LeaseRow>> LeaseRowsAsync(Guid runA, Guid runB, Guid jobA, Guid jobB)
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString());
        await connection.OpenAsync();
        await using var command = new SqlCommand("SELECT LeaseId, RunId, RelationalJobId, RevokedAt FROM security.CredentialLeases WHERE RunId IN (@ra, @rb) OR RelationalJobId IN (@ja, @jb);", connection);
        command.Parameters.AddWithValue("@ra", runA);
        command.Parameters.AddWithValue("@rb", runB);
        command.Parameters.AddWithValue("@ja", jobA);
        command.Parameters.AddWithValue("@jb", jobB);
        var rows = new List<LeaseRow>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            rows.Add(new LeaseRow(reader.GetGuid(0), reader.IsDBNull(1) ? null : reader.GetGuid(1), reader.IsDBNull(2) ? null : reader.GetGuid(2), reader.IsDBNull(3) ? null : reader.GetDateTime(3)));
        }

        return rows;
    }

    /// <summary>Returns EVERY column of the task hub's History and Payloads tables as one JSON text (FOR JSON), so a search covers all content columns whatever the engine names them.</summary>
    /// <param name="schema">The task hub schema of the in-process host.</param>
    private static async Task<string> SearchTaskHubAsync(string schema)
    {
        var text = new System.Text.StringBuilder();
        await using var connection = new SqlConnection(TestDatabase.ConnectionString());
        await connection.OpenAsync();
        foreach (var table in new[] { "History", "Payloads", "Instances", "NewEvents" })
        {
            await using var command = new SqlCommand($"IF OBJECT_ID(N'[{schema}].[{table}]') IS NOT NULL SELECT (SELECT * FROM [{schema}].[{table}] FOR JSON AUTO) ELSE SELECT N'';", connection);
            text.Append(Convert.ToString(await command.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture));
        }

        return text.ToString();
    }

    private static string Slurp(string sql, string[] columns, Guid? runId, Guid? jobId)
    {
        var text = new System.Text.StringBuilder();
        using var connection = new SqlConnection(TestDatabase.ConnectionString());
        connection.Open();
        using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@r", (object?)runId ?? DBNull.Value);
        command.Parameters.AddWithValue("@j", (object?)jobId ?? DBNull.Value);
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            for (var i = 0; i < reader.FieldCount; i++)
            {
                text.Append(reader.IsDBNull(i) ? "null" : Convert.ToString(reader.GetValue(i), System.Globalization.CultureInfo.InvariantCulture)).Append('|');
            }

            text.AppendLine();
        }

        _ = columns;
        return text.ToString();
    }

    /// <summary>The proof (see the file header).</summary>
    [ScratchDatabaseFact]
    public async Task WizardCreatedConnection_TestsAndDiscoversWithAVaultLogin_AndARunReadsThroughIt()
    {
        var requireLive = Environment.GetEnvironmentVariable("AGENTPLATFORM_REQUIRE_LIVE") == "1";
        if (!File.Exists(SeederProject()))
        {
            Assert.False(requireLive, "the lab seeder project demo-lab/erp-db was not found");
            return;
        }

        var password = "Wz!" + Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(12)) + "a1";
        var labRoot = Path.Combine(AppContext.BaseDirectory, "lab-root-wiz");
        Directory.CreateDirectory(labRoot);
        await DropLabAsync();
        SecretServingBrokerProcess? broker = null;
        ServiceProvider? provider = null;
        try
        {
            await AdminAsync("master", $"CREATE DATABASE [{LabDatabase}];");
            await RunSeederAsync(password, labRoot, "seed", "--connection", AdminString(LabDatabase));
            await RunSeederAsync(password, labRoot, "readonly-login", "--connection", AdminString(LabDatabase));

            // A view that answers who is asking: the tool-node read below must come back as the vault's lab login (QA-B05).
            await AdminAsync(LabDatabase, "CREATE VIEW erp.WhoAmI AS SELECT SUSER_NAME() AS LoginName;");
            await AdminAsync(LabDatabase, $"GRANT SELECT ON erp.WhoAmI TO [{LabReader}];");

            await using var world = await AgentInvokeTestSupport.CreateIsolatedWorldAsync(); // the relational job limits are per tenant per minute
            await AgentInvokeTestSupport.RegisterTenantScopeAsync(world, "Relational", world.Scope("db-read"));
            var maker = CallerFor(world.TenantId, world.Author.UserId, "agents.view", "connectors.manage");
            var checker = CallerFor(world.TenantId, world.Approver.UserId, "agents.view", "connectors.manage", "connectors.publish");
            broker = await SecretServingBrokerProcess.StartAsync(world.TenantId, "Relational", world.Scope("db-read"), JsonSerializer.Serialize(new { username = LabReader, password }));

            // The Runner exactly as the Worker host composes it: Development, the Broker source (no integrated opt-in), the real relational engine, the platform audit.
            var (runProject, runId) = await DefinitionRig.SeedRunAsync(world, projectId: null);
            await DefinitionRig.ExecAsync(
                "INSERT INTO registry.CredentialScopeDeclarations (WorkflowVersionId, TargetType, ScopeName) SELECT WorkflowVersionId, N'Relational', @S FROM execution.RunHistory WHERE RunId = @R;", ("@R", runId), ("@S", world.Scope("db-read")));
            var logs = new CollectingLoggerProvider();
            var configuration = new ConfigurationBuilder()
                .AddConfiguration(AgentInvokeTestSupport.BuildConfiguration(broker.BaseAddress, allowedHost: "localhost"))
                .AddInMemoryCollection(new Dictionary<string, string?> { ["CredentialBrokerBaseAddress"] = broker.BaseAddress, ["Audit:ChainLockTimeoutMs"] = "25000" }) // no server list (owner decision 2026-11-20)
                .Build();
            var services = new ServiceCollection();
            services.AddLogging(builder => builder.AddProvider(logs));
            services.AddSingleton<IConfiguration>(configuration);
            services.AddTestHostEnvironment("Development"); // SE-D04: the Runner reads its environment from IHostEnvironment only
            services.AddAgentRunnerInfrastructureCore(configuration, "Development");
            services.AddPlatformAuditing(configuration, "AgentRunner", "agent-runner-worker");
            services.AddRunnerAuditing();
            // QA-B06: the job store claims and expires only THIS test's tenant, so suites sharing the database never lose a job to this worker.
            services.AddSingleton<AgentPlatform.RelationalEngine.Application.Discovery.IRelationalJobResultStore>(new AgentPlatform.RelationalEngine.SqlServer.Platform.SqlRelationalJobResultStore(TestDatabase.ConnectionString(), world.TenantId));
            services.AddAgentRunnerWorkerHost(); // the worker host half (relational job worker, connector catalog registration): the test starts what it needs by hand and never runs the hosted loops
            provider = services.BuildServiceProvider();
            Assert.IsType<AgentPlatform.AgentRunner.Infrastructure.ExternalServices.BrokerDatabaseLoginSource>(provider.GetRequiredService<IDatabaseLoginSource>());
            var worker = provider.GetRequiredService<RelationalJobWorker>();
            await provider.GetRequiredService<AgentPlatform.AgentRunner.Infrastructure.Orchestration.ConnectorCatalogRegistrationHostedService>().StartAsync(default); // as the Worker host does: the Runner writes its connector catalog rows

            // 1. Create the connection in the wizard (details only: the Draft is what Test needs), and SUBMIT it for approval: under the binding rule (D1) a Draft's login is leased only
            //    after submission, only for its own server and port. No list entry, no setting, no script (the owner's definition of done).
            var details = new RelationalDetailsInput("localhost\\SRI", 1433, LabDatabase, "Optional", true, true, null, null);
            var saved = await maker.Wizard.SaveDraftAsync(
                new WizardSaveRequest(null, "sql-server", FixedTestData.UniqueName("wiz-lab"), "Lab ERP", string.Empty, "Relational", world.Scope("db-read"), null, null, null, null, null, details, null), default);
            await maker.Approvals.SubmitAsync(saved.ConnectionId, default);

            // 2. TEST: a run-less probe lease of the job, the read-only login, no write warning, the lease revoked when the job ends.
            var testJob = await maker.Relational.RequestJobAsync(saved.ConnectionId, "test", default);
            while (await worker.RunOnceAsync(default) > 0)
            {
            }

            var tested = await maker.Relational.GetJobAsync(saved.ConnectionId, testJob.JobId, default);
            Assert.Equal(("Completed", "OK"), (tested.Status, tested.OutcomeCode));
            Assert.Empty(tested.WarningCodes);
            Assert.NotNull(tested.ElapsedMs);

            // 3. DISCOVER: the lab's tables and views, as tick-box items.
            var discoverJob = await maker.Relational.RequestJobAsync(saved.ConnectionId, "discover", default);
            while (await worker.RunOnceAsync(default) > 0)
            {
            }

            var discovered = await maker.Relational.GetJobAsync(saved.ConnectionId, discoverJob.JobId, default);
            Assert.Equal("Completed", discovered.Status);
            Assert.Contains(discovered.Items!, i => i.Schema == "erp" && i.Object == "Vendors");
            Assert.Contains(discovered.Items!, i => i.Schema == "erp" && i.Object == "PurchaseOrders");
            Assert.DoesNotContain(discovered.Items!, i => i.Schema is "sys" or "INFORMATION_SCHEMA");
            var vendors = discovered.Items!.Single(i => i.Schema == "erp" && i.Object == "Vendors").Key;
            var whoAmI = discovered.Items!.Single(i => i.Schema == "erp" && i.Object == "WhoAmI").Key;

            // 4. TICK: the owned definition is generated from the choice; ONE approval by a second person publishes it and activates the connection.
            var final = await maker.Wizard.SaveDraftAsync(
                new WizardSaveRequest(saved.ConnectionId, "sql-server", FixedTestData.UniqueName("wiz-lab"), "Lab ERP", string.Empty, "Relational", world.Scope("db-read"), null, null, null, null, null, details,
                    new RelationalDiscoverySelection(discoverJob.JobId, new[] { vendors, whoAmI })), default);
            var submission = await maker.Approvals.SubmitAsync(saved.ConnectionId, default);
            var view = await checker.Approvals.GetAsync(submission.SubmissionId, default);
            await checker.Approvals.ApproveAsync(submission.SubmissionId, view.RevisionRowVersion, new ApprovalEcho(view.ManifestSha256, view.RevisionSha256), default);
            Assert.Equal("Active", await ScalarTextAsync("master", $"SELECT Status FROM [{new SqlConnectionStringBuilder(TestDatabase.ConnectionString()).InitialCatalog}].connectors.ConnectionRevisions WHERE RevisionId = @R;", ("@R", final.RevisionId)));

            // 4b. LINKS (build-project-connections): a run leases only through an APPROVED project link, and approving the connection creates none. As an admin would after the approval, link the run's
            // project and the workflows outside a project (the DTF run below) to the connection with its own pair, through the legal Pending-then-Approved path.
            await DefinitionRig.SeedLinkAsync(world, final.ConnectionId, runProject, "Relational", world.Scope("db-read"));
            await DefinitionRig.SeedLinkAsync(world, final.ConnectionId, null, "Relational", world.Scope("db-read"));

            // 5. RUN: a tool call reads rows through the connection; the run lease is per call and revoked at step end.
            var runtime = provider.GetRequiredService<IRelationalToolRuntime>();
            var outcome = await runtime.RunAsync(
                new RelationalToolCall(world.TenantId, runId, "node-1", Guid.NewGuid(), null, final.DefinitionVersionId!.Value, final.ConnectionId, vendors, "Relational", world.Scope("db-read"), null, "{\"limit\":3}"), default);

            Assert.True(outcome.IsOk, outcome.ErrorCode);
            using (var document = JsonDocument.Parse(outcome.ResultJson!))
            {
                Assert.True(document.RootElement.GetProperty("rowCount").GetInt32() >= 1);
            }

            // 5b. QA-B05: a run through the REAL DTF orchestration and a tool.run node: a published tool pinned to the generated definition and the connection reads the WhoAmI view as the vault login.
            // The tool is authored through the REAL catalog path (revision cycle 2): the wizard's draft-tools service creates the draft over the approved SQL Server connection (the tool store validates the
            // Relational pin with the engine-aware validator and derives the schema), and a SECOND person publishes it through the normal tool maker-checker. No SQL arrangement.
            var authorCodes = new[] { "agents.view", "agents.manage", "tools.manage" };
            var toolEngines = new Engines();
            var authorTools = AgentInvokeTestSupport.ActAs(world.TenantId, world.Author.UserId, authorCodes, toolEngines);
            var draftGuard = new CatalogCallerGuard(new FixedTenant(world.TenantId), new FixedCaller(world.Author.UserId), new FixedPermissions(authorCodes), NullLogger<CatalogCallerGuard>.Instance);
            var draftService = new ConnectionDraftToolService(new SqlConnectionStore(TestDatabase.ConnectionString()), new SqlConnectorDefinitionStore(TestDatabase.ConnectionString()), authorTools.Tools, draftGuard, NullLogger<ConnectionDraftToolService>.Instance);
            var drafted = (await draftService.GenerateAsync(final.ConnectionId, new DraftToolsRequest(null, new[] { whoAmI }), default)).Single();
            var toolId = drafted.ToolId;
            var toolVersionId = drafted.ToolVersionId;
            var draftRowVersion = (await world.Approver.ToolReader.GetVersionsAsync(world.TenantId, new[] { toolVersionId }, default)).Single().RowVersion;
            await world.Approver.Tools.PublishVersionAsync(toolVersionId, draftRowVersion, default);
            var node = N("who", "tool.run", ("ToolId", toolId.ToString()), ("ToolVersionId", toolVersionId.ToString()), ("Arguments", "{}"));
            var dtfRunId = Guid.NewGuid();
            Guid dtfVersionId;
            await using (var seed = await SqlTestSupport.OpenConnectionAsync())
            {
                (_, dtfVersionId) = await SeedWorkflowAsync(seed, world.TenantId, Guid.NewGuid(), node.NodeId, new[] { node, N("end", "terminal") }, new[] { E(node.NodeId, "end") });
                await SqlTestSupport.SeedRunHistoryAsync(seed, dtfRunId, world.TenantId, dtfVersionId);
            }

            await DefinitionRig.ExecAsync("INSERT INTO registry.CredentialScopeDeclarations (WorkflowVersionId, TargetType, ScopeName) VALUES (@V, N'Relational', @S);", ("@V", dtfVersionId), ("@S", world.Scope("db-read")));
            var toolRun = provider.GetServices<INodeExecutor>().OfType<ToolRunNodeExecutor>().Single();
            await using var dtf = await InProcessDtfHost.StartAsync(new INodeExecutor[] { toolRun });
            var dtfOutcome = await dtf.RunAsync(dtfRunId, dtfVersionId, "{}", TimeSpan.FromSeconds(120));
            Assert.True(dtfOutcome.Output!.Succeeded, dtfOutcome.Output.OutputSummary);
            var dtfText = await SearchTaskHubAsync(dtf.Schema);
            Assert.Contains(LabReader, dtfText, StringComparison.Ordinal); // the node's output (the view's row) is in the task hub: the read ran as the vault login
            Assert.DoesNotContain(LabReader + "x", dtfText, StringComparison.Ordinal);

            // 6. NOTHING SECRET ANYWHERE (R45, W33): the password is in no audit row, lease row, Runner log line, step output or DTF payload; the leases are revoked; the audit trail names the deliveries.
            // QA-B04: a lease row EXISTS for the test job, the discover job, the direct run call and the tool-node run, and each has RevokedAt set (waiting briefly for the dispose-time revoke).
            var leaseRows = await LeaseRowsAsync(runId, dtfRunId, testJob.JobId, discoverJob.JobId);
            for (var wait = 0; wait < 50 && leaseRows.Any(l => l.RevokedAt is null); wait++)
            {
                await Task.Delay(200);
                leaseRows = await LeaseRowsAsync(runId, dtfRunId, testJob.JobId, discoverJob.JobId);
            }

            Assert.Equal(1, leaseRows.Count(l => l.JobId == testJob.JobId));
            Assert.Equal(1, leaseRows.Count(l => l.JobId == discoverJob.JobId));
            Assert.Equal(1, leaseRows.Count(l => l.RunId == runId));
            Assert.True(leaseRows.Count(l => l.RunId == dtfRunId) >= 1, "the tool-node run took no lease");
            Assert.All(leaseRows, l => Assert.NotNull(l.RevokedAt));
            var leases = string.Join(Environment.NewLine, leaseRows.Select(l => $"{l.LeaseId}|{l.RunId}|{l.JobId}|{l.RevokedAt}|"));
            var audit = Slurp("SELECT EventType, Outcome, ScopeName, Attributes, ReasonCode, TargetType FROM audit.AuditEvents WHERE RunId = @r OR JSON_VALUE(Attributes, '$.relationalJobId') IN (CONVERT(nvarchar(36), @j), CONVERT(nvarchar(36), @j))", Array.Empty<string>(), runId, testJob.JobId)
                + Slurp("SELECT EventType, Outcome, ScopeName, Attributes, ReasonCode, TargetType FROM audit.AuditEvents WHERE JSON_VALUE(Attributes, '$.relationalJobId') = CONVERT(nvarchar(36), @j)", Array.Empty<string>(), runId, discoverJob.JobId);
            Assert.Contains("runner.database.login-delivered|Granted|", audit, StringComparison.Ordinal);
            Assert.Contains("broker.probe.granted|Granted|", audit, StringComparison.Ordinal);
            Assert.Contains("broker.lease.granted|Granted|", audit, StringComparison.Ordinal);
            var brokerOutput = broker.Output;
            Assert.DoesNotContain(password, audit + leases + dtfText + outcome.ResultJson + brokerOutput, StringComparison.Ordinal);
            Assert.DoesNotContain(logs.Lines, line => line.Contains(password, StringComparison.Ordinal));
            Assert.DoesNotContain(logs.Lines, line => line.Contains(LabReader, StringComparison.Ordinal));
            Assert.DoesNotContain(LabReader, audit + leases + brokerOutput, StringComparison.Ordinal); // the login name is a secret too: it appears only in the node's own output (the view row)
        }
        finally
        {
            provider?.Dispose();
            if (broker is not null)
            {
                await broker.DisposeAsync();
            }

            await DropLabAsync();
            if (Directory.Exists(labRoot))
            {
                Directory.Delete(labRoot, true);
            }
        }

        Assert.Equal("0", await ScalarTextAsync("master", $"SELECT COUNT(*) FROM sys.databases WHERE name = N'{LabDatabase}';"));
        Assert.Equal("0", await ScalarTextAsync("master", $"SELECT COUNT(*) FROM sys.server_principals WHERE name = N'{LabReader}';"));
    }

    /// <summary>
    /// QA-D07 (binding rule D1, SE-D01): the credential scope db-read is bound by an ACTIVE connection to sql-a.corp.example.test:1433. A maker creates a NEW connection on the same scope pointed at
    /// a second server (localhost\SRI:1433) in the wizard and SUBMITS it. Its Test job is refused before any login: no lease row exists for the job, the job ends LOGIN_REFUSED, and the refusal is
    /// audited (runner.database.login-delivered, reason ScopeBoundElsewhere). No database is created and the second server never receives the login (none is leased).
    /// </summary>
    [Fact]
    public async Task DraftOnBoundScope_AtASecondServer_TestJobRefused_NoLogin_Audited()
    {
        await using var world = await AgentInvokeTestSupport.CreateIsolatedWorldAsync(); // the relational job limits are per tenant per minute
            await AgentInvokeTestSupport.RegisterTenantScopeAsync(world, "Relational", world.Scope("db-read"));
        var maker = CallerFor(world.TenantId, world.Author.UserId, "agents.view", "connectors.manage");
        await using var broker = await SecretServingBrokerProcess.StartAsync(world.TenantId, "Relational", world.Scope("db-read"), JsonSerializer.Serialize(new { username = "never_used_login", password = "Never!" + Guid.NewGuid().ToString("N") }));

        // The scope's approved destination: an Active relational connection at sql-a (seeded through the real constraints; activated by the second person).
        var definitionId = Guid.NewGuid();
        var boundConnection = Guid.NewGuid();
        var boundRevision = Guid.NewGuid();
        await DefinitionRig.ExecAsync(
            "INSERT INTO connectors.ConnectorDefinitions (DefinitionId, TenantId, [Key], EngineType, Provider, DisplayName, IconKey, CreatedBy) VALUES (@D, @T, @K, N'Relational', N'SqlServer', N'Bound', N'database', @U);",
            ("@D", definitionId), ("@T", world.TenantId), ("@K", FixedTestData.UniqueName("b")), ("@U", world.Author.UserId));
        await DefinitionRig.ExecAsync(
            "INSERT INTO connectors.Connections (ConnectionId, TenantId, DefinitionId, Name, CreatedBy) VALUES (@C, @T, @D, @N, @U);",
            ("@C", boundConnection), ("@T", world.TenantId), ("@D", definitionId), ("@N", FixedTestData.UniqueName("bound")), ("@U", world.Author.UserId));
        await DefinitionRig.ExecAsync(
            "INSERT INTO connectors.ConnectionRevisions (RevisionId, ConnectionId, TenantId, RevisionNumber, Status, BaseUrl, CredentialTargetType, CredentialScopeName, MaxRecordsPerCall, AuthoredBy) VALUES (@R, @C, @T, 1, N'Draft', N'relational:details', N'Relational', @S, 1000, @U);",
            ("@R", boundRevision), ("@C", boundConnection), ("@T", world.TenantId), ("@U", world.Author.UserId), ("@S", world.Scope("db-read")));
        await DefinitionRig.ExecAsync(
            "INSERT INTO connectors.RelationalConnectionDetails (TenantId, ConnectionId, RevisionId, ServerName, Port, DatabaseName, EncryptMode) VALUES (@T, @C, @R, N'sql-a.corp.example.test', 1433, N'Erp', N'Mandatory');",
            ("@T", world.TenantId), ("@C", boundConnection), ("@R", boundRevision));
        await DefinitionRig.ExecAsync(
            "UPDATE connectors.ConnectionRevisions SET Status = N'Active', ActivatedBy = @A, ActivatedAt = SYSUTCDATETIME() WHERE RevisionId = @R; UPDATE connectors.Connections SET ActiveRevisionId = @R WHERE ConnectionId = @C;",
            ("@A", world.Approver.UserId), ("@R", boundRevision), ("@C", boundConnection));

        var configuration = new ConfigurationBuilder()
            .AddConfiguration(AgentInvokeTestSupport.BuildConfiguration(broker.BaseAddress, allowedHost: "localhost"))
            .AddInMemoryCollection(new Dictionary<string, string?> { ["CredentialBrokerBaseAddress"] = broker.BaseAddress, ["Audit:ChainLockTimeoutMs"] = "25000" })
            .Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddTestHostEnvironment("Development"); // SE-D04: the Runner reads its environment from IHostEnvironment only
        services.AddAgentRunnerInfrastructureCore(configuration, "Development");
        services.AddPlatformAuditing(configuration, "AgentRunner", "agent-runner-worker");
        services.AddRunnerAuditing();
        services.AddSingleton<AgentPlatform.RelationalEngine.Application.Discovery.IRelationalJobResultStore>(new AgentPlatform.RelationalEngine.SqlServer.Platform.SqlRelationalJobResultStore(TestDatabase.ConnectionString(), world.TenantId));
        services.AddAgentRunnerWorkerHost(); // the test runs the relational job worker by hand and never starts the hosted loops
        await using var provider = services.BuildServiceProvider();
        var worker = provider.GetRequiredService<RelationalJobWorker>();

        // The maker's new connection on the bound scope, pointed at a second server, submitted for approval (so only the binding rule can refuse it).
        var details = new RelationalDetailsInput("localhost\\SRI", 1433, "Erp", "Optional", true, true, null, null);
        var saved = await maker.Wizard.SaveDraftAsync(
            new WizardSaveRequest(null, "sql-server", FixedTestData.UniqueName("wiz-bound"), "Second server", string.Empty, "Relational", world.Scope("db-read"), null, null, null, null, null, details, null), default);
        await maker.Approvals.SubmitAsync(saved.ConnectionId, default);

        var testJob = await maker.Relational.RequestJobAsync(saved.ConnectionId, "test", default);
        while (await worker.RunOnceAsync(default) > 0)
        {
        }

        var tested = await maker.Relational.GetJobAsync(saved.ConnectionId, testJob.JobId, default);
        Assert.Equal(RelationalErrorCodes.LoginRefused, tested.OutcomeCode);
        Assert.DoesNotContain(await LeaseRowsAsync(Guid.NewGuid(), Guid.NewGuid(), testJob.JobId, testJob.JobId), l => l.JobId == testJob.JobId);
        var audit = Slurp("SELECT EventType, Outcome, ScopeName, Attributes, ReasonCode, TargetType FROM audit.AuditEvents WHERE JSON_VALUE(Attributes, '$.relationalJobId') = CONVERT(nvarchar(36), @j)", Array.Empty<string>(), null, testJob.JobId);
        Assert.Contains("runner.database.login-delivered|", audit, StringComparison.Ordinal);
        Assert.Contains("ScopeBoundElsewhere", audit, StringComparison.Ordinal);
        Assert.DoesNotContain("broker.probe.granted", audit, StringComparison.Ordinal);
    }
}
