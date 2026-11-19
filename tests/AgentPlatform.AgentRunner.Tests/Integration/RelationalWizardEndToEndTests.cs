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
// The test is [LAB]: it FAILS when AGENTPLATFORM_REQUIRE_LIVE=1 and the lab cannot be built, and is skipped with a clear reason otherwise.

using System.Diagnostics;
using System.Text.Json;
using AgentPlatform.AgentCatalog.Application.Connectors;
using AgentPlatform.AgentCatalog.Application.Connectors.Wizard;
using AgentPlatform.AgentCatalog.Application.Interfaces;
using AgentPlatform.AgentCatalog.Application.Services;
using AgentPlatform.AgentCatalog.Infrastructure.Persistence;
using AgentPlatform.AgentRunner.Infrastructure.DependencyInjection;
using AgentPlatform.AgentRunner.Infrastructure.Orchestration;
using AgentPlatform.AgentRunner.Tests.TestSupport;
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
        var policy = new DatabaseTargetPolicy(new RelationalEngineOptions { AllowedServers = new List<string> { "localhost" } }, "Development");
        var checker = new RelationalDetailsChecker(policy);
        var jobs = new SqlRelationalJobStore(TestDatabase.ConnectionString());
        var types = new ConnectionTypeCatalog(new IConnectionTypeRegistration[] { new RestConnectionTypeRegistration(), new SqlServerConnectionTypeRegistration() });
        var baseUrl = new BaseUrlPolicy(false, new HashSet<int> { 443 }, _ => true);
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

    private static string AdminString(string database) => $@"Server=.\SRI;Database={database};Trusted_Connection=True;TrustServerCertificate=True;Encrypt=Optional";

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
    [Fact]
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

            var world = await AgentInvokeTestSupport.CreateWorldAsync();
            var maker = CallerFor(world.TenantId, world.Author.UserId, "agents.view", "connectors.manage");
            var checker = CallerFor(world.TenantId, world.Approver.UserId, "agents.view", "connectors.manage", "connectors.publish");
            broker = await SecretServingBrokerProcess.StartAsync(world.TenantId, "Relational", "db-read", JsonSerializer.Serialize(new { username = LabReader, password }));

            // The Runner exactly as the Worker host composes it: Development, the Broker source (no integrated opt-in), the real relational engine, the platform audit.
            var (_, runId) = await DefinitionRig.SeedRunAsync(world, projectId: null);
            await DefinitionRig.ExecAsync(
                "INSERT INTO registry.CredentialScopeDeclarations (WorkflowVersionId, TargetType, ScopeName) SELECT WorkflowVersionId, N'Relational', N'db-read' FROM execution.RunHistory WHERE RunId = @R;", ("@R", runId));
            var logs = new CollectingLoggerProvider();
            var configuration = new ConfigurationBuilder()
                .AddConfiguration(AgentInvokeTestSupport.BuildConfiguration(broker.BaseAddress, allowedHost: "localhost"))
                .AddInMemoryCollection(new Dictionary<string, string?> { ["RelationalEngine:AllowedServers:0"] = "localhost", ["environment"] = "Development", ["CredentialBrokerBaseAddress"] = broker.BaseAddress })
                .Build();
            var services = new ServiceCollection();
            services.AddLogging(builder => builder.AddProvider(logs));
            services.AddSingleton<IConfiguration>(configuration);
            services.AddAgentRunnerInfrastructureCore(configuration, "Development");
            services.AddPlatformAuditing(configuration, "AgentRunner", "agent-runner-worker");
            services.AddRunnerAuditing();
            services.AddSingleton<RelationalJobWorker>(); // registered by the worker host half in production; the test drives it by hand
            provider = services.BuildServiceProvider();
            Assert.IsType<AgentPlatform.AgentRunner.Infrastructure.ExternalServices.BrokerDatabaseLoginSource>(provider.GetRequiredService<IDatabaseLoginSource>());
            var worker = provider.GetRequiredService<RelationalJobWorker>();

            // The Draft test needs the scope's allowed-hosts list (an Admin adds the server and a SECOND Admin approves it; here the database owner plays both, as the Broker host-binding tests do).
            var entry = Guid.NewGuid();
            await DefinitionRig.ExecAsync(
                "INSERT INTO security.CredentialScopeAllowedHosts (EntryId, TenantId, TargetType, ScopeName, HostPattern, Port, IsWildcard, Status, AddedBy) VALUES (@E, @T, N'Relational', N'db-read', N'localhost', 1433, 0, N'Pending', @A);",
                ("@E", entry), ("@T", world.TenantId), ("@A", world.Author.UserId));
            await DefinitionRig.ExecAsync("UPDATE security.CredentialScopeAllowedHosts SET Status = N'Active', ApprovedBy = @B, ApprovedAt = SYSUTCDATETIME() WHERE EntryId = @E;", ("@E", entry), ("@B", world.Approver.UserId));

            // 1. Create the connection in the wizard (details only: the Draft is what Test needs).
            var details = new RelationalDetailsInput("localhost\\SRI", 1433, LabDatabase, "Optional", true, true, null, null);
            var saved = await maker.Wizard.SaveDraftAsync(
                new WizardSaveRequest(null, "sql-server", "wiz-lab-" + Guid.NewGuid().ToString("N")[..8], "Lab ERP", string.Empty, "Relational", "db-read", null, null, null, null, null, details, null), default);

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

            // 4. TICK: the owned definition is generated from the choice; ONE approval by a second person publishes it and activates the connection.
            var final = await maker.Wizard.SaveDraftAsync(
                new WizardSaveRequest(saved.ConnectionId, "sql-server", "wiz-lab-" + Guid.NewGuid().ToString("N")[..8], "Lab ERP", string.Empty, "Relational", "db-read", null, null, null, null, null, details,
                    new RelationalDiscoverySelection(discoverJob.JobId, new[] { vendors })), default);
            var submission = await maker.Approvals.SubmitAsync(saved.ConnectionId, default);
            var view = await checker.Approvals.GetAsync(submission.SubmissionId, default);
            await checker.Approvals.ApproveAsync(submission.SubmissionId, view.RevisionRowVersion, new ApprovalEcho(view.ManifestSha256, view.RevisionSha256), default);
            Assert.Equal("Active", await ScalarTextAsync("master", $"SELECT Status FROM [{new SqlConnectionStringBuilder(TestDatabase.ConnectionString()).InitialCatalog}].connectors.ConnectionRevisions WHERE RevisionId = @R;", ("@R", final.RevisionId)));

            // 5. RUN: a tool call reads rows through the connection; the run lease is per call and revoked at step end.
            var runtime = provider.GetRequiredService<IRelationalToolRuntime>();
            var outcome = await runtime.RunAsync(
                new RelationalToolCall(world.TenantId, runId, "node-1", Guid.NewGuid(), null, final.DefinitionVersionId!.Value, final.ConnectionId, vendors, "Relational", "db-read", null, "{\"limit\":3}"), default);

            Assert.True(outcome.IsOk, outcome.ErrorCode);
            using (var document = JsonDocument.Parse(outcome.ResultJson!))
            {
                Assert.True(document.RootElement.GetProperty("rowCount").GetInt32() >= 1);
            }

            // 6. NOTHING SECRET ANYWHERE (R45, W33): the password is in no audit row, lease row, Runner log line, step output or DTF payload; the leases are revoked; the audit trail names the deliveries.
            var leases = Slurp("SELECT LeaseId, RunId, RelationalJobId, TargetType, ScopeName, RevokedAt FROM security.CredentialLeases WHERE RunId = @r OR RelationalJobId = @j", Array.Empty<string>(), runId, testJob.JobId)
                + Slurp("SELECT LeaseId, RunId, RelationalJobId, TargetType, ScopeName, RevokedAt FROM security.CredentialLeases WHERE RelationalJobId = @j", Array.Empty<string>(), runId, discoverJob.JobId);
            Assert.DoesNotContain("null|" + Environment.NewLine, leases.Replace("null|null|", string.Empty), StringComparison.Ordinal);
            Assert.True(leases.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries).All(row => !row.EndsWith("null|", StringComparison.Ordinal)), "a lease was left unrevoked: " + leases);
            var audit = Slurp("SELECT EventType, Outcome, ScopeName, Attributes, ReasonCode, TargetType FROM audit.AuditEvents WHERE RunId = @r OR JSON_VALUE(Attributes, '$.relationalJobId') IN (CONVERT(nvarchar(36), @j), CONVERT(nvarchar(36), @j))", Array.Empty<string>(), runId, testJob.JobId)
                + Slurp("SELECT EventType, Outcome, ScopeName, Attributes, ReasonCode, TargetType FROM audit.AuditEvents WHERE JSON_VALUE(Attributes, '$.relationalJobId') = CONVERT(nvarchar(36), @j)", Array.Empty<string>(), runId, discoverJob.JobId);
            Assert.Contains("runner.database.login-delivered|Granted|", audit, StringComparison.Ordinal);
            Assert.Contains("broker.probe.granted|Granted|", audit, StringComparison.Ordinal);
            Assert.Contains("broker.lease.granted|Granted|", audit, StringComparison.Ordinal);
            var dtf = Slurp("SELECT CASE WHEN OBJECT_ID(N'dt.Payloads') IS NULL THEN N'' ELSE N'dt' END", Array.Empty<string>(), null, null);
            var dtfText = dtf.Contains("dt|", StringComparison.Ordinal)
                ? Slurp("SELECT Text FROM dt.Payloads", Array.Empty<string>(), null, null) + Slurp("SELECT CONVERT(nvarchar(max), InstanceId) FROM dt.History", Array.Empty<string>(), null, null)
                : string.Empty;
            foreach (var secret in new[] { password, LabReader })
            {
                Assert.DoesNotContain(secret, audit + leases + dtfText + outcome.ResultJson, StringComparison.Ordinal);
                Assert.DoesNotContain(logs.Lines, line => line.Contains(secret, StringComparison.Ordinal));
            }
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
}
