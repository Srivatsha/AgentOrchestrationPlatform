// File: MailboxWizardEndToEndTests.cs
// The DEFINITION-OF-DONE proof of build-email-intake deliverable 1: "a mailbox connection created through the wizard, approved by a second person (the author refused), tested and
// discovered through Runner jobs against GreenMail with a vault-delivered credential, then an intake on it takes in a message end to end". Nothing between the user and the
// mail server is doubled except the vault's backing store:
//   * the REAL wizard services (ConnectionWizardService with the Mailbox type, ConnectionApprovalService) over the real platform stores of the test database, a maker and a
//     second person; the registered engines are READ FROM THE CATALOG (SqlRegisteredEngineSource) after the real Runner's startup registration reported Mailbox;
//   * the REAL intake API service (IntakeService over SqlIntakeApiStore) for the details' job requests, the intake and its start;
//   * a REAL Credential Broker PROCESS (Development secret provider) holding the GreenMail login under credentials/<tenant>/mailbox/mailbox-intake as { username, password };
//   * the REAL Runner composition (AddAgentRunnerInfrastructureCore, Development, EmailIntake:Enabled): the connector catalog registration (Mailbox engine report), the
//     mailbox job service (Test and Discover), the intake cycle (run-less Broker lease, IMAPS with the GreenMail pin, MIME parse, artifact store), the platform audit;
//   * the REAL dispatcher store (SqlIntakeDispatchStore) turning the stored message into a queue item.
// Proven: the card is available once the Runner registered imap; the author cannot approve; a second person activates; Test reports keywords; Discover lists the watched
// folder; one message becomes one Stored message with its PDF artifact, the server message carries $SwyftProcessed, the dispatcher delivers one queue item with reference
// email:<MessageId>; every lease is revoked; the GreenMail password appears in no audit row, lease row, log line, queue item or DTF payload.
// The test is [IMAP]: it is Skipped WITH THE REASON when Docker cannot run GreenMail.
// Queue step 16: runs in the fixed Test Main tenant (AgentInvokeTestSupport.CreateWorldAsync) as its fixed Maker and Checker; every name it creates carries the tst- prefix.

using System.Text;
using System.Text.Json;
using AgentPlatform.AgentCatalog.Application.Connectors;
using AgentPlatform.AgentCatalog.Application.Connectors.Wizard;
using AgentPlatform.AgentCatalog.Application.Interfaces;
using AgentPlatform.AgentCatalog.Application.Services;
using AgentPlatform.AgentCatalog.Domain.Exceptions;
using AgentPlatform.AgentCatalog.Infrastructure.Persistence;
using AgentPlatform.AgentRunner.Infrastructure.DependencyInjection;
using AgentPlatform.AgentRunner.Infrastructure.Orchestration;
using AgentPlatform.AgentRunner.Tests.TestSupport;
using AgentPlatform.AgentToolkit.Application.Manifests;
using AgentPlatform.Audit.Infrastructure;
using AgentPlatform.EmailIntake.Application;
using AgentPlatform.EmailIntake.Domain;
using AgentPlatform.EmailIntake.Infrastructure;
using AgentPlatform.EmailIntake.Tests;
using AgentPlatform.MultiTenancy.Application.Interfaces;
using AgentPlatform.MultiTenancy.Domain.ValueObjects;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace AgentPlatform.AgentRunner.Tests.Integration;

/// <summary>Runs alone: every other Runner host that starts writes the Mailbox providers Planned (EmailIntake off), which would flip the card mid-test.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class MailboxCatalogStateCollection
{
    /// <summary>The collection name.</summary>
    public const string Name = "MailboxCatalogState";
}

/// <summary>The wizard to Broker to Runner to GreenMail to queue proof for a mailbox connection.</summary>
[Collection(MailboxCatalogStateCollection.Name)]
public sealed class MailboxWizardEndToEndTests
{
    private const string Scope = "mailbox-intake";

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

    /// <summary>The intake routes' caller: the persona and project-access matrix is proved by IntakeRoutePermissionTests, so here the maker may do everything.</summary>
    private sealed class IntakeCaller : IIntakeCallerContext
    {
        public IntakeCaller(Guid tenantId, Guid userId)
        {
            TenantId = tenantId;
            UserId = userId;
        }

        public Guid TenantId { get; }

        public Guid UserId { get; }

        public Task<bool> CanAccessProjectAsync(Guid projectId, CancellationToken cancellationToken) => Task.FromResult(true);

        public Task<bool> HasPermissionAsync(string permissionCode, CancellationToken cancellationToken) => Task.FromResult(true);
    }

    private sealed class Audit : IConnectionWizardAudit
    {
        public Task RecordAsync(WizardAuditEvent auditEvent, bool required, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed record Caller(IConnectionWizardService Wizard, IConnectionApprovalService Approvals);

    /// <summary>The wizard services of one caller, with the registered engines read from the catalog the Runner wrote.</summary>
    private static Caller CallerFor(Guid tenantId, Guid userId, params string[] codes)
    {
        var guard = new CatalogCallerGuard(new FixedTenant(tenantId), new FixedCaller(userId), new FixedPermissions(codes), NullLogger<CatalogCallerGuard>.Instance);
        var connections = new SqlConnectionStore(TestDatabase.ConnectionString());
        var engines = new SqlRegisteredEngineSource(TestDatabase.ConnectionString());
        EngineManifestValidator validator = new ConnectorManifestValidator();
        var types = new ConnectionTypeCatalog(new IConnectionTypeRegistration[] { new RestConnectionTypeRegistration(), new MailboxConnectionTypeRegistration() });
        var baseUrl = new BaseUrlPolicy(false, true, AgentPlatform.CredentialHosts.Domain.PlatformEndpointSet.Empty);
        return new Caller(
            new ConnectionWizardService(new SqlConnectionWizardStore(TestDatabase.ConnectionString()), connections, engines, validator, types, baseUrl, guard, NullLogger<ConnectionWizardService>.Instance),
            new ConnectionApprovalService(new SqlConnectionApprovalStore(TestDatabase.ConnectionString()), connections, engines, validator, baseUrl, guard, NullLogger<ConnectionApprovalService>.Instance, new Audit()));
    }

    /// <summary>Reads every row of a query as pipe-joined text (a sink scan).</summary>
    private static string Slurp(string sql, params (string Name, object? Value)[] parameters)
    {
        var text = new StringBuilder();
        using var connection = new SqlConnection(TestDatabase.ConnectionString());
        connection.Open();
        using var command = new SqlCommand(sql, connection);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            for (var i = 0; i < reader.FieldCount; i++)
            {
                text.Append(reader.IsDBNull(i) ? "null" : Convert.ToString(reader.GetValue(i), System.Globalization.CultureInfo.InvariantCulture)).Append('|');
            }

            text.AppendLine();
        }

        return text.ToString();
    }

    /// <summary>A small invoice message with one PDF.</summary>
    private static string Invoice(string subject)
    {
        var pdf = Convert.ToBase64String(Encoding.ASCII.GetBytes("%PDF-1.4\n% wizard e2e\n1 0 obj<<>>endobj\ntrailer<<>>\n%%EOF\n"), Base64FormattingOptions.InsertLineBreaks);
        return "From: ap@supplier.example\r\nTo: intake@test.local\r\nSubject: " + subject + "\r\nMessage-ID: <" + Guid.NewGuid().ToString("N") + "@test.local>\r\n"
            + "Date: Thu, 19 Nov 2026 10:00:00 +0000\r\nMIME-Version: 1.0\r\nContent-Type: multipart/mixed; boundary=\"b1\"\r\n\r\n"
            + "--b1\r\nContent-Type: text/plain; charset=utf-8\r\n\r\nPlease pay.\r\n"
            + "--b1\r\nContent-Type: application/pdf\r\nContent-Disposition: attachment; filename=\"invoice.pdf\"\r\nContent-Transfer-Encoding: base64\r\n\r\n" + pdf + "\r\n--b1--\r\n";
    }

    /// <summary>The proof (see the file header).</summary>
    [ImapFact]
    public async Task WizardCreatedMailbox_TestsAndDiscoversWithAVaultLogin_AndAnIntakeTakesInAMessage()
    {
        var folder = "WizE2E" + Guid.NewGuid().ToString("N")[..8];
        using (var raw = new RawImap(GreenMailServer.User, GreenMailServer.MarkerPassword))
        {
            raw.Command("CREATE \"" + folder + "\"");
        }

        // The intake pass, the audit read and the intake stop below act on the whole tenant, so this test owns Test Isolation (its lock) for its length.
        await using var world = await AgentInvokeTestSupport.CreateIsolatedWorldAsync();
        var mailboxScope = world.Scope(Scope); // unique to the world: the Broker binds a scope to the destinations its connections approve
        await AgentInvokeTestSupport.RegisterTenantScopeAsync(world, "Mailbox", mailboxScope);
        var projectId = Guid.NewGuid();
        var queueId = Guid.NewGuid();
        world.Held.AddProject(projectId);
        await DefinitionRig.ExecAsync(
            "INSERT INTO projects.Projects (ProjectId, TenantId, Name, StatusId, CreatedBy) VALUES (@P, @T, @N, 1, @U); INSERT INTO queues.WorkQueues (QueueId, TenantId, ProjectId, Name) VALUES (@Q, @T, @P, @QN);",
            ("@P", projectId), ("@T", world.TenantId), ("@N", FixedTestData.UniqueName("mbx-e2e")), ("@U", world.Author.UserId), ("@Q", queueId), ("@QN", FixedTestData.UniqueName("invoices")));

        // No host list to arrange (owner decision 2026-11-20): the mailbox login goes only to the connection's own server once it is submitted (Draft) or approved (Active).
        SecretServingBrokerProcess? broker = null;
        ServiceProvider? provider = null;
        var artifactRoot = Path.Combine(AppContext.BaseDirectory, "mbx-e2e-artifacts-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            broker = await SecretServingBrokerProcess.StartAsync(world.TenantId, "Mailbox", mailboxScope, JsonSerializer.Serialize(new { username = GreenMailServer.User, password = GreenMailServer.MarkerPassword }));
            var logs = new CollectingLoggerProvider();
            var configuration = new ConfigurationBuilder()
                .AddConfiguration(AgentInvokeTestSupport.BuildConfiguration(broker.BaseAddress, allowedHost: "127.0.0.1"))
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["CredentialBrokerBaseAddress"] = broker.BaseAddress,
                    ["EmailIntake:Enabled"] = "true",
                    ["EmailIntake:Development:AllowLoopback"] = "true",
                    ["EmailIntake:Development:PinnedSpkiSha256"] = GreenMailServer.LeafSpkiSha256(),
                    // The REAL artifact store (local backend, envelope encryption with a throwaway key) so the attachment is stored, sealed and read back (EI-C27).
                    ["Artifacts:Backend"] = "Local",
                    ["Artifacts:Local:Root"] = artifactRoot,
                    ["Artifacts:Encryption:KeyEncryptionKeys:mbx"] = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)),
                    ["Artifacts:Encryption:ActiveKeyEncryptionKeyId"] = "mbx",
                })
                .Build();
            var services = new ServiceCollection();
            services.AddLogging(builder => builder.SetMinimumLevel(LogLevel.Trace).AddProvider(logs));
            services.AddSingleton<IConfiguration>(configuration);
            services.AddTestHostEnvironment("Development"); // SE-D04: the Runner reads its environment from IHostEnvironment only
            services.AddAgentRunnerInfrastructureCore(configuration, "Development");
            services.AddPlatformAuditing(configuration, "AgentRunner", "agent-runner-worker");
            services.AddRunnerAuditing();

            // The Platform API half of this test (IntakeService) writes connectors.test.requested (EI-R04); the Platform API host registers that type with its wizard
            // audit types, so this test registers the same definition for the IntakeService it composes here.
            services.AddSingleton<AgentPlatform.Audit.Domain.IAuditEventTypeProvider, PlatformApiTestRequestedType>();
            services.AddSingleton<ConnectorCatalogRegistrationHostedService>();
            provider = services.BuildServiceProvider();

            // 0. The Runner starts: its catalog registration reports the Mailbox engine (imap Available; graph Planned because Graph is off), so the card is available.
            var registration = provider.GetRequiredService<ConnectorCatalogRegistrationHostedService>();
            await registration.StartAsync(default);
            Assert.True(registration.Results.ContainsKey("Mailbox"), "the Runner did not register the Mailbox connector: " + string.Join(", ", registration.Results.Keys));
            var registered = await new SqlRegisteredEngineSource(TestDatabase.ConnectionString()).GetAsync(default);
            Assert.True(registered.IsProviderAvailable("Mailbox", "imap"));
            Assert.False(registered.IsProviderAvailable("Mailbox", "graph"));

            var maker = CallerFor(world.TenantId, world.Author.UserId, "agents.view", "connectors.manage");
            var checker = CallerFor(world.TenantId, world.Approver.UserId, "agents.view", "connectors.manage", "connectors.publish");
            Assert.Equal("available", (await maker.Wizard.ListTypesAsync(default)).Single(c => c.TypeKey == "mailbox").Status);

            // 1. Create the connection in the wizard: definition, Draft version, Draft revision and details in one transaction.
            var name = "AP inbox " + Guid.NewGuid().ToString("N")[..8];
            var saved = await maker.Wizard.SaveDraftAsync(
                new WizardSaveRequest(null, "mailbox", name, "Supplier invoices", string.Empty, "Mailbox", mailboxScope, null, null, null, null, null,
                    Mailbox: new MailboxDetailsInput("imap", "127.0.0.1", GreenMailServer.ImapsPort, "implicitTls", null)), default);
            var intakeApi = new IntakeService(new SqlIntakeApiStore(() => TestDatabase.ConnectionString()), new IntakeCaller(world.TenantId, world.Author.UserId), provider.GetRequiredService<IIntakeAudit>());
            Assert.Equal("127.0.0.1", (await intakeApi.GetDetailsAsync(saved.ConnectionId, saved.RevisionId, default)).Server);

            // 1b. SUBMIT for approval first: under the binding rule (D1) the Draft's mailbox login is leased only after submission, only for its own server and port (no list).
            var submission = await maker.Approvals.SubmitAsync(saved.ConnectionId, default);

            // 2. TEST and DISCOVER on the submitted Draft: Runner jobs with ids only, a run-less probe lease per job, the vault login.
            var jobs = provider.GetRequiredService<IServiceScopeFactory>();
            async Task<MailboxJobView> RunJobAsync(string kind)
            {
                var requested = await intakeApi.RequestJobAsync(saved.ConnectionId, kind, default);
                using var scope = jobs.CreateScope();
                var worker = scope.ServiceProvider.GetRequiredService<MailboxJobService>();
                while (await worker.RunOnceAsync(default) > 0)
                {
                }

                return await intakeApi.GetJobAsync(saved.ConnectionId, requested.JobId, default);
            }

            var tested = await RunJobAsync("test");
            Assert.Equal(("Completed", "OK"), (tested.Status, tested.ResultCode));
            Assert.True(tested.KeywordsSupported);
            var discovered = await RunJobAsync("discover");
            Assert.Equal(("Completed", "OK"), (discovered.Status, discovered.ResultCode));
            Assert.Contains(folder, discovered.Folders!);
            Assert.Contains("INBOX", discovered.Folders!);

            // 3. The ONE approval of that submission: the author is refused; a second person activates the connection and publishes the owned definition.
            var author = CallerFor(world.TenantId, world.Author.UserId, "agents.view", "connectors.manage", "connectors.publish");
            var authorView = await author.Approvals.GetAsync(submission.SubmissionId, default);
            await Assert.ThrowsAsync<ConnectorMakerCheckerException>(() => author.Approvals.ApproveAsync(submission.SubmissionId, authorView.RevisionRowVersion, new ApprovalEcho(authorView.ManifestSha256, authorView.RevisionSha256), default));
            var view = await checker.Approvals.GetAsync(submission.SubmissionId, default);
            Assert.Contains(view.Revision, c => c.Field == "server" && c.After == "127.0.0.1");
            await checker.Approvals.ApproveAsync(submission.SubmissionId, view.RevisionRowVersion, new ApprovalEcho(view.ManifestSha256, view.RevisionSha256), default);
            Assert.Equal("Active", Slurp("SELECT Status FROM connectors.ConnectionRevisions WHERE RevisionId = @R;", ("@R", saved.RevisionId)).Trim().TrimEnd('|'));

            // 3b. build-project-connections D4: the intake's project is linked to the (now approved) mailbox connection, with the connection's own login (what an approved link holds).
            await DefinitionRig.SeedLinkAsync(world, saved.ConnectionId, projectId, "Mailbox", mailboxScope);

            // 4. An intake on the connection (queue target), started; one invoice arrives in the watched folder.
            var intake = await intakeApi.CreateAsync(
                projectId,
                new IntakeWriteRequest("Invoices " + folder, saved.ConnectionId, folder, "Keyword", null, null, null, null, null, null, null, "Queue", queueId, null),
                default);
            await intakeApi.StartAsync(projectId, intake.IntakeId, default);
            using (var raw = new RawImap(GreenMailServer.User, GreenMailServer.MarkerPassword))
            {
                raw.Append(folder, Invoice("Invoice wizard e2e"));
            }

            // 5. ONE CYCLE of the Runner (what EmailIntakeWorker runs under its lease) stores the message and its PDF and keywords the server message.
            var runnerIntake = await provider.GetRequiredService<IIntakeRunnerStore>().FindAsync(world.TenantId, intake.IntakeId, default);
            using (var scope = jobs.CreateScope())
            {
                var (code, counts) = await scope.ServiceProvider.GetRequiredService<EmailIntakeCycleService>().RunCycleAsync(runnerIntake!, _ => Task.FromResult(true), default);
                Assert.Equal("OK", code);
                Assert.True(counts.Stored == 1, $"listed {counts.Listed}, stored {counts.Stored}, refused {counts.Refused}, skipped {counts.Skipped}; " + string.Join(" / ", logs.Lines.Where(l => l.Contains("ntake", StringComparison.Ordinal) || l.Contains("rtifact", StringComparison.Ordinal)).TakeLast(15)));
            }

            var messages = await intakeApi.ListMessagesAsync(projectId, intake.IntakeId, null, null, default);
            var message = Assert.Single(messages);
            Assert.Equal(IntakeMessageStates.Stored, message.State);
            Assert.True(message.AttachmentsAccepted == 1, string.Join(" // ", logs.Lines.Where(l => l.Contains("rtifact", StringComparison.Ordinal)).Select(l => l.Length > 1500 ? l[..1500] : l).TakeLast(4)));
            Assert.Equal("1", Slurp("SELECT COUNT(*) FROM artifacts.Artifacts WHERE IntakeMessageId = @M AND TenantId = @T AND ContentType = N'application/pdf';", ("@M", message.MessageId), ("@T", world.TenantId)).Trim().TrimEnd('|'));
            using (var raw = new RawImap(GreenMailServer.User, GreenMailServer.MarkerPassword))
            {
                Assert.Contains(raw.Flags(folder), f => f.Contains(IntakeKeywords.Processed, StringComparison.Ordinal));
            }

            // 6. The dispatcher (the Platform API's, here over its real store) turns the stored message into ONE queue item with reference email:<MessageId>.
            var dispatcher = new IntakeDispatcherService(
                new OneIntakeStore(intake.IntakeId), new NoRuns(), new AllowAll(), provider.GetRequiredService<IIntakeAudit>(), NullLogger<IntakeDispatcherService>.Instance);
            while (await dispatcher.DispatchOnceAsync(50, _ => Task.FromResult(true), default) > 0)
            {
            }

            Assert.Equal(IntakeMessageStates.Delivered, Assert.Single(await intakeApi.ListMessagesAsync(projectId, intake.IntakeId, null, null, default)).State);
            var item = Slurp("SELECT Reference, SpecificContent FROM queues.QueueItems WHERE QueueId = @Q;", ("@Q", queueId));
            Assert.Single(item.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries));
            Assert.StartsWith("email:" + message.MessageId.ToString("D"), item, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("\"untrusted\":true", item, StringComparison.Ordinal);

            // 7. Every lease (the two jobs and the cycle) is revoked; the password is in no sink.
            var leases = Slurp(
                @"SELECT l.LeaseId, l.TargetType, l.ScopeName, l.RevokedAt FROM security.CredentialLeases l
                  WHERE l.MailboxJobId IN (SELECT JobId FROM intake.MailboxJobs WHERE ConnectionId = @C)
                     OR l.IntakeCycleId IN (SELECT IntakeCycleId FROM intake.IntakeCycles WHERE IntakeId = @I);",
                ("@C", saved.ConnectionId), ("@I", intake.IntakeId));
            var leaseRows = leases.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
            Assert.Equal(3, leaseRows.Length);
            Assert.All(leaseRows, row => Assert.False(row.EndsWith("null|", StringComparison.Ordinal), "a lease was left unrevoked: " + row));
            var audit = Slurp("SELECT EventType, Outcome, ReasonCode, Attributes FROM audit.AuditEvents WHERE TenantId = @T;", ("@T", world.TenantId));
            Assert.Contains("broker.probe.granted|Granted|", audit, StringComparison.Ordinal);
            var dtf = Slurp("SELECT CASE WHEN OBJECT_ID(N'dt.Payloads') IS NULL THEN N'' ELSE N'dt' END").Contains("dt|", StringComparison.Ordinal)
                ? Slurp("SELECT Text FROM dt.Payloads") + Slurp("SELECT CONVERT(nvarchar(max), InstanceId) FROM dt.History")
                : string.Empty;
            foreach (var sink in new[] { audit, leases, dtf, item })
            {
                Assert.DoesNotContain(GreenMailServer.MarkerPassword, sink, StringComparison.Ordinal);
            }

            Assert.DoesNotContain(logs.Lines, line => line.Contains(GreenMailServer.MarkerPassword, StringComparison.Ordinal));
        }
        finally
        {
            await DefinitionRig.ExecAsync("UPDATE intake.Intakes SET Status = N'Stopped' WHERE TenantId = @T;", ("@T", world.TenantId));
            // Test Isolation holds nothing else, so everything the intake left in it goes (the cleanup script does not touch intakes); a guard that refuses leaves the row for the reset.
            foreach (var statement in new[]
            {
                "DELETE FROM intake.MessageArtifactGrants WHERE TenantId = @T;",
                "DELETE FROM artifacts.Artifacts WHERE TenantId = @T AND IntakeMessageId IS NOT NULL;",
                "DELETE FROM intake.Messages WHERE TenantId = @T;",
                "DELETE FROM intake.Intakes WHERE TenantId = @T;",
                "DELETE FROM queues.WorkQueues WHERE TenantId = @T;",
            })
            {
                try
                {
                    await DefinitionRig.ExecAsync(statement, ("@T", world.TenantId));
                }
                catch (Microsoft.Data.SqlClient.SqlException)
                {
                    // Left for the next reset.
                }
            }

            // Leave the shared catalog as a Runner WITHOUT EmailIntake:Enabled writes it (Mailbox registered but every provider Planned), so other suites see the default card state.
            await DefinitionRig.ExecAsync("UPDATE connectors.ConnectorOperations SET Status = N'Planned' WHERE ConnectorType = N'Mailbox';");
            provider?.Dispose();
            if (broker is not null)
            {
                await broker.DisposeAsync();
            }

            if (Directory.Exists(artifactRoot))
            {
                Directory.Delete(artifactRoot, true);
            }
        }
    }

    /// <summary>The real dispatch store limited to this test's intake, so the pass never delivers (or stops early on) other tests' stored messages in the shared database.</summary>
    private sealed class OneIntakeStore : IIntakeDispatchStore
    {
        private readonly SqlIntakeDispatchStore _inner = new(() => TestDatabase.ConnectionString());
        private readonly Guid _intakeId;

        public OneIntakeStore(Guid intakeId) => _intakeId = intakeId;

        public async Task<IReadOnlyList<DispatchCandidate>> ListStoredAsync(int take, CancellationToken cancellationToken) =>
            (await _inner.ListStoredAsync(int.MaxValue / 2, cancellationToken)).Where(c => c.IntakeId == _intakeId).Take(take).ToList();

        public Task<DispatchTarget?> GetTargetAsync(Guid tenantId, Guid intakeId, CancellationToken cancellationToken) => _inner.GetTargetAsync(tenantId, intakeId, cancellationToken);

        public Task<Guid?> FindQueueItemAsync(Guid queueId, string reference, CancellationToken cancellationToken) => _inner.FindQueueItemAsync(queueId, reference, cancellationToken);

        public Task<Guid?> DeliverToQueueAsync(Guid messageId, Guid queueId, string reference, string payloadJson, Guid newItemId, CancellationToken cancellationToken) =>
            _inner.DeliverToQueueAsync(messageId, queueId, reference, payloadJson, newItemId, cancellationToken);

        public Task<Guid?> FindRunForMessageAsync(Guid tenantId, Guid messageId, CancellationToken cancellationToken) => _inner.FindRunForMessageAsync(tenantId, messageId, cancellationToken);

        public Task<bool> MarkDeliveredRunAsync(Guid messageId, Guid runId, CancellationToken cancellationToken) => _inner.MarkDeliveredRunAsync(messageId, runId, cancellationToken);

        public Task MarkFailedAndPauseAsync(Guid messageId, Guid tenantId, Guid intakeId, string reason, CancellationToken cancellationToken) =>
            _inner.MarkFailedAndPauseAsync(messageId, tenantId, intakeId, reason, cancellationToken);

        public Task DeferAsync(Guid messageId, TimeSpan delay, bool countAttempt, CancellationToken cancellationToken) => _inner.DeferAsync(messageId, delay, countAttempt, cancellationToken);

        public Task<int> DeferTenantRunsAsync(Guid tenantId, TimeSpan delay, CancellationToken cancellationToken) => _inner.DeferTenantRunsAsync(tenantId, delay, cancellationToken);
    }

    /// <summary>The connectors.test.requested definition as the Platform API host registers it (ConnectionWizardAuditEventTypes), for the IntakeService composed in this test.</summary>
    private sealed class PlatformApiTestRequestedType : AgentPlatform.Audit.Domain.IAuditEventTypeProvider
    {
        public IEnumerable<AgentPlatform.Audit.Domain.AuditEventTypeDefinition> Definitions { get; } = new[]
        {
            AgentPlatform.Audit.Domain.AuditEventTypeDefinition.Of(
                AgentPlatform.EmailIntake.Application.IntakeAuditEvents.TestRequested,
                AgentPlatform.EmailIntake.Application.IntakeAuditEvents.ConnectorsCategory,
                AgentPlatform.Audit.Domain.AuditAttributeSpec.Identifier("connectionId", loggable: true),
                AgentPlatform.Audit.Domain.AuditAttributeSpec.Identifier("revisionId", loggable: true),
                AgentPlatform.Audit.Domain.AuditAttributeSpec.Identifier("testId", loggable: true),
                AgentPlatform.Audit.Domain.AuditAttributeSpec.Text("kind", 20, loggable: true),
                AgentPlatform.Audit.Domain.AuditAttributeSpec.Text("revisionState", 10, loggable: true),
                AgentPlatform.Audit.Domain.AuditAttributeSpec.Text("expectedCredentialMode", 30, loggable: true)),
        };
    }

    /// <summary>The dispatcher's run starter; a queue target never starts a run.</summary>
    private sealed class NoRuns : IIntakeRunStarter
    {
        public Task EnsureCapacityAsync(Guid tenantId, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("a queue target never starts a run");

        public Task<Guid> StartAsync(Guid tenantId, Guid workflowId, Guid messageId, string payloadJson, Guid runId, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("a queue target never starts a run");
    }

    /// <summary>The email-intake account's permission check (the real database check is proved by the PlatformApi intake tests).</summary>
    private sealed class AllowAll : IIntakeServicePermission
    {
        public Task<bool> HasAsync(Guid tenantId, string permissionCode, CancellationToken cancellationToken) => Task.FromResult(true);
    }
}
