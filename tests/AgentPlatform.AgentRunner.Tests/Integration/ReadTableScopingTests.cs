// File: ReadTableScopingTests.cs
// build-tabular-file-reading T2, integration tests of the file.read_table executor over the REAL pieces (rule 6a: the real scoping path runs end to end): the real composed Runner container
// (the Worker's order: AddPlatformAuditing, AddAgentRunnerInfrastructureCore, AddAgentRunnerWorkerHost, AddRunnerAuditing), the real artifact writer and IArtifactContentReader with encryption over
// the Local store in a test folder, the real SqlRunAttributionReader, the real SqlIntakeArtifactAccess (intake grant policy) and the real audit writer, all on the test database named by
// AGENTPLATFORM_TEST_DATABASE (AgentPlatformOwnerTest). The only wrapper is a counting reader that proves "no byte was read" for a refused file.
// Covered (TF-C01, TF-C02, TF-C19): an own-run artifact (csv and xlsx) is read; an email attachment is read by the run started for its message; the same attachment is refused to another run,
// another project and another tenant with the IDENTICAL FILE_NOT_FOUND (and read by a run holding a grant); a zip trace and a screenshot are refused without reading a byte; a JSON artifact is
// FILE_NOT_A_TABLE; a real SqlException during the intake grant lookup is FILE_UNAVAILABLE and nothing is read; the audit rows (Granted with the run's project and the declared attributes, Denied
// FILE_NOT_FOUND with only the artifact id) are written and hold no marker from the file, its headers, its sheet name or the failed path.
// Queue step 16: runs in the fixed Test Main tenant (AgentInvokeTestSupport.CreateWorldAsync) as its fixed Maker and Checker; every name it creates carries the tst- prefix.

namespace AgentPlatform.AgentRunner.Tests.Integration;

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentRunner.Application.Models;
using AgentPlatform.AgentRunner.Domain.Enums;
using AgentPlatform.AgentRunner.Infrastructure.AgentInvoke;
using AgentPlatform.AgentRunner.Infrastructure.DependencyInjection;
using AgentPlatform.AgentRunner.Infrastructure.ExternalServices;
using AgentPlatform.AgentRunner.Infrastructure.NodeExecutors;
using AgentPlatform.AgentRunner.Infrastructure.Options;
using AgentPlatform.AgentRunner.Tests.Documents;
using AgentPlatform.AgentRunner.Tests.TestSupport;
using AgentPlatform.Artifacts.Application.Interfaces;
using AgentPlatform.Artifacts.Domain;
using AgentPlatform.Audit.Infrastructure;
using AgentPlatform.EmailIntake.Application;
using AgentPlatform.EmailIntake.Infrastructure;
using AgentPlatform.LlmGateway.Domain;
using AgentPlatform.TabularFiles.Application;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;
using static AgentPlatform.AgentRunner.Tests.TestSupport.AgentInvokeTestSupport;
using static AgentPlatform.AgentRunner.Tests.TestSupport.DefinitionRig;

/// <summary>Composes the Runner once for the class: real artifact store, intake policy, run attribution and audit.</summary>
public sealed class ReadTableScopingFixture : IAsyncLifetime
{
    private string _root = string.Empty;

    /// <summary>The composed container.</summary>
    public ServiceProvider Provider { get; private set; } = null!;

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Configuration: the test database, a dedicated task hub, and the Local artifact backend in a temp folder with a random key.
    /// 2. Compose in the Worker's order, with the platform audit and the Runner's audit registrations.
    /// </remarks>
    public Task InitializeAsync()
    {
        _root = Path.Combine(Path.GetTempPath(), "runner-table-" + Guid.NewGuid().ToString("N"));
        var configuration = new ConfigurationBuilder()
            .AddConfiguration(BuildConfiguration("http://localhost:1"))
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Artifacts:Backend"] = "Local",
                ["Artifacts:Local:Root"] = _root,
                ["Artifacts:Encryption:KeyEncryptionKeys:rig"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
                ["Artifacts:Encryption:ActiveKeyEncryptionKeyId"] = "rig",
            })
            .Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddOptions();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddPlatformAuditing(configuration, "AgentRunner", "agent-runner-worker");
        services.AddTestHostEnvironment("Development");
        services.AddAgentRunnerInfrastructureCore(configuration, "Development");
        services.AddAgentRunnerWorkerHost();
        services.AddRunnerAuditing();
        Provider = services.BuildServiceProvider();
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public async Task DisposeAsync()
    {
        await Provider.DisposeAsync();
        try
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }
        }
        catch (IOException)
        {
            // A leftover temp folder harms nothing.
        }
    }
}

/// <summary>The scoping, type gate and audit of file.read_table over the real artifact store, intake grant and audit writer.</summary>
public sealed class ReadTableScopingTests : IClassFixture<ReadTableScopingFixture>
{
    private readonly ReadTableScopingFixture _fx;

    /// <summary>Receives the shared composition.</summary>
    /// <param name="fixture">The fixture.</param>
    public ReadTableScopingTests(ReadTableScopingFixture fixture) => _fx = fixture;

    /// <summary>A tenant world with one project and one run.</summary>
    private sealed record Seeded(World World, Guid ProjectId, Guid RunId)
    {
        public Guid TenantId => World.TenantId;
    }

    private static async Task<Seeded> SeedAsync()
    {
        var world = await CreateWorldAsync();
        var (project, run) = await SeedRunAsync(world, null);
        return new Seeded(world, project, run);
    }

    /// <summary>Seeds the foreign tenant (Acme Corp) with a project and a run, for the "another tenant" checks (nothing is published there).</summary>
    /// <returns>The seeded foreign tenant.</returns>
    /// <remarks>Steps: 1. Build the Acme Corp world. 2. Seed a project and a run in it (removed by id through the row set).</remarks>
    private static async Task<Seeded> SeedForeignAsync()
    {
        var world = await CreateForeignWorldAsync();
        var (project, run) = await SeedRunAsync(world, null);
        return new Seeded(world, project, run);
    }

    private async Task<Guid> StoreAsync(Seeded s, byte[] bytes, string contentType = ArtifactContentTypes.OctetStream, Guid? intakeMessageId = null, Guid? runId = null, Guid? projectId = null, Guid? tenantId = null)
    {
        var writer = _fx.Provider.GetRequiredService<IArtifactWriter>();
        var result = await writer.WriteAsync(
            new ArtifactWriteRequest(tenantId ?? s.TenantId, projectId ?? s.ProjectId, intakeMessageId is null ? runId ?? s.RunId : Guid.Empty, NodeKey.FromNodeId("t"), null, 1, bytes, contentType, intakeMessageId), default);
        return result.ArtifactId ?? throw new InvalidOperationException("The artifact was not written: " + result.UnavailableCode);
    }

    /// <summary>Seeds a mailbox connection, an intake and one stored message of the tenant in the project.</summary>
    private static async Task<Guid> AddMessageAsync(Seeded s)
    {
        var (definition, connection, revision, queue, intake, message) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await ExecAsync(
            @"INSERT INTO connectors.ConnectorDefinitions (DefinitionId, TenantId, [Key], EngineType, Provider, DisplayName, IconKey, CreatedBy) VALUES (@D, @T, CONCAT(N'tst-mb-', LOWER(LEFT(CONVERT(NVARCHAR(36), @D), 8))), N'Mailbox', N'imap', N'Mailbox', N'mail', @U);
              INSERT INTO connectors.Connections (ConnectionId, TenantId, DefinitionId, Name, CreatedBy) VALUES (@C, @T, @D, CONCAT(N'tst-inbox-', LEFT(CONVERT(NVARCHAR(36), @C), 8)), @U);
              INSERT INTO connectors.ConnectionRevisions (RevisionId, ConnectionId, TenantId, RevisionNumber, Status, BaseUrl, CredentialTargetType, CredentialScopeName, AuthoredBy) VALUES (@R, @C, @T, 1, N'Draft', N'mailbox:details', N'Mailbox', N'mailbox-intake', @U);
              INSERT INTO queues.WorkQueues (QueueId, TenantId, ProjectId, Name) VALUES (@Q, @T, @P, CONCAT(N'tst-q-', LEFT(CONVERT(NVARCHAR(36), @Q), 8)));
              INSERT INTO intake.Intakes (IntakeId, TenantId, ProjectId, ConnectionId, Name, Status, Folder, ProcessedAction, TargetKind, TargetQueueId, CreatedBy) VALUES (@I, @T, @P, @C, CONCAT(N'tst-intake-', LEFT(CONVERT(NVARCHAR(36), @I), 8)), N'Stopped', N'INBOX', N'Keyword', N'Queue', @Q, @U);
              INSERT INTO intake.Messages (MessageId, TenantId, ProjectId, IntakeId, UidValidity, Uid, State, ContentSha256, SenderDomain, SizeBytes, PayloadJson, StoredAt) VALUES (@M, @T, @P, @I, 1, 1, N'Stored', REPLICATE('a', 64), N'supplier.example', 10, N'{}', SYSUTCDATETIME());",
            ("@D", definition), ("@C", connection), ("@R", revision), ("@Q", queue), ("@I", intake), ("@M", message), ("@T", s.TenantId), ("@P", s.ProjectId), ("@U", s.World.Author.UserId));
        s.World.Held.AddIntake(intake, queue);
        return message;
    }

    /// <summary>Builds the executor over the real services, with the artifact reader wrapped by a counter (and optionally another intake policy).</summary>
    private (ReadTableNodeExecutor Executor, RecordingContentReader Reader) Build(IIntakeArtifactReadPolicy? intake = null)
    {
        var provider = _fx.Provider;
        var reader = new RecordingContentReader(provider.GetRequiredService<IArtifactContentReader>());
        var options = provider.GetRequiredService<Microsoft.Extensions.Options.IOptions<TabularFileReadingOptions>>();
        var scope = new RunArtifactScope(reader, provider.GetRequiredService<IRunAttributionReader>(), intake ?? provider.GetRequiredService<IIntakeArtifactReadPolicy>());
        var executor = new ReadTableNodeExecutor(
            scope, reader, provider.GetRequiredService<ITabularFileReader>(), new TableReadGate(options), provider.GetRequiredService<ITableReadAudit>(), options, provider.GetRequiredService<ILogger<ReadTableNodeExecutor>>());
        return (executor, reader);
    }

    private static Task<NodeResult> ExecuteAsync(ReadTableNodeExecutor executor, Seeded s, Guid artifactId, string nodeId = "read", params (string Key, string Value)[] extra)
    {
        var properties = new Dictionary<string, string> { ["ArtifactId"] = artifactId.ToString("D") };
        foreach (var (key, value) in extra)
        {
            properties[key] = value;
        }

        return executor.ExecuteAsync(new NodeContext(s.RunId, s.TenantId, nodeId, ReadTableNodeExecutor.NodeType, properties, 1, null, null), default);
    }

    private static string ErrorCode(NodeResult result) => JsonDocument.Parse(result.OutputPayloadJson!).RootElement.GetProperty("errorCode").GetString()!;

    private static async Task<string> AuditJsonAsync(Guid runId, string nodeId)
    {
        await using var connection = await SqlTestSupport.OpenConnectionAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT (SELECT * FROM audit.AuditEvents WHERE RunId = @R AND NodeId = @N AND EventType = N'runner.file.table-read' ORDER BY Sequence FOR JSON PATH);";
        command.Parameters.AddWithValue("@R", runId);
        command.Parameters.AddWithValue("@N", nodeId);
        return (await command.ExecuteScalarAsync() as string) ?? "[]";
    }

    // ---- own run ----

    /// <summary>An artifact the run itself wrote is read, as CSV and as xlsx, through the real store.</summary>
    [Fact]
    public async Task OwnRunArtifact_Read()
    {
        var s = await SeedAsync();
        var csv = await StoreAsync(s, TableTestFiles.InvoiceCsv(3));
        var xlsx = await StoreAsync(s, TableTestFiles.Xlsx("Invoices", new[] { "Name", "Qty" }, new[] { "bolt", "4" }));
        var (executor, reader) = Build();

        var csvResult = await ExecuteAsync(executor, s, csv, "csv");
        var xlsxResult = await ExecuteAsync(executor, s, xlsx, "xlsx", ("Sheet", "Invoices"));

        Assert.Equal(NodeExecutionStatus.Succeeded, csvResult.Status);
        using (var json = JsonDocument.Parse(csvResult.OutputPayloadJson!))
        {
            Assert.Equal(3, json.RootElement.GetProperty("rowCount").GetInt32());
            Assert.Equal("INV-003", json.RootElement.GetProperty("rows")[2].GetProperty("Invoice_Number").GetString());
        }

        Assert.Equal(NodeExecutionStatus.Succeeded, xlsxResult.Status);
        using (var json = JsonDocument.Parse(xlsxResult.OutputPayloadJson!))
        {
            Assert.Equal("bolt", json.RootElement.GetProperty("rows")[0].GetProperty("Name").GetString());
            Assert.Equal("xlsx", json.RootElement.GetProperty("file").GetProperty("format").GetString());
        }

        Assert.Equal(2, reader.PlaintextReads);
    }

    // ---- email attachment ----

    /// <summary>An email attachment is read by the run started for its message, and the audit record says EmailAttachment with the message id.</summary>
    [Fact]
    public async Task AttachmentOfRunsOwnMessage_Read()
    {
        var s = await SeedAsync();
        var message = await AddMessageAsync(s);
        await ExecAsync("UPDATE execution.RunHistory SET IntakeMessageId = @M WHERE RunId = @R;", ("@M", message), ("@R", s.RunId));
        var attachment = await StoreAsync(s, TableTestFiles.InvoiceCsv(2), ArtifactContentTypes.Csv, message);
        var (executor, reader) = Build();

        var result = await ExecuteAsync(executor, s, attachment, "mail");

        Assert.Equal(NodeExecutionStatus.Succeeded, result.Status);
        Assert.Equal(1, reader.PlaintextReads);
        using var audit = JsonDocument.Parse(await AuditJsonAsync(s.RunId, "mail"));
        var row = Assert.Single(audit.RootElement.EnumerateArray().ToList());
        var attributes = JsonDocument.Parse(row.GetProperty("Attributes").GetString()!).RootElement;
        Assert.Equal("EmailAttachment", attributes.GetProperty("sourceKind").GetString());
        Assert.Equal(message, attributes.GetProperty("intakeMessageId").GetGuid());
    }

    /// <summary>The same attachment is refused to another run, another project and another tenant with the identical FILE_NOT_FOUND (a missing id too), and read once a grant exists.</summary>
    [Fact]
    public async Task SameAttachment_OtherRun_OtherProject_OtherTenant_IdenticalNotFound()
    {
        var owner = await SeedAsync();
        var message = await AddMessageAsync(owner);
        await ExecAsync("UPDATE execution.RunHistory SET IntakeMessageId = @M WHERE RunId = @R;", ("@M", message), ("@R", owner.RunId));
        var attachment = await StoreAsync(owner, TableTestFiles.InvoiceCsv(1), ArtifactContentTypes.Csv, message);
        var (otherProject, otherProjectRun) = await SeedRunAsync(owner.World, null);
        var sameProjectOtherRunId = (await SeedRunAsync(owner.World, owner.ProjectId)).RunId;
        var otherTenant = await SeedForeignAsync();
        var (executor, reader) = Build();
        var otherRun = owner with { RunId = sameProjectOtherRunId };
        var otherProjectSeeded = new Seeded(owner.World, otherProject, otherProjectRun);

        var results = new[]
        {
            await ExecuteAsync(executor, otherRun, attachment),
            await ExecuteAsync(executor, otherProjectSeeded, attachment),
            await ExecuteAsync(executor, otherTenant, attachment),
            await ExecuteAsync(executor, owner, Guid.NewGuid()),
        };

        Assert.All(results, r =>
        {
            Assert.Equal(NodeExecutionStatus.Failed, r.Status);
            Assert.Equal("FILE_NOT_FOUND", ErrorCode(r));
        });
        Assert.Single(results.Select(r => (r.ErrorMessage, r.ErrorCategory, r.OutputPayloadJson)).Distinct());
        Assert.Equal(0, reader.PlaintextReads);

        // A grant for the other run in the same project makes the same attachment readable for it (and still not for the foreign project or tenant).
        await ExecAsync("INSERT INTO intake.MessageArtifactGrants (TenantId, MessageId, RunId) VALUES (@T, @M, @R);", ("@T", owner.TenantId), ("@M", message), ("@R", sameProjectOtherRunId));
        var granted = await ExecuteAsync(executor, otherRun, attachment);
        Assert.Equal(NodeExecutionStatus.Succeeded, granted.Status);
        Assert.Equal("FILE_NOT_FOUND", ErrorCode(await ExecuteAsync(executor, otherProjectSeeded, attachment)));
        Assert.Equal("FILE_NOT_FOUND", ErrorCode(await ExecuteAsync(executor, otherTenant, attachment)));
        Assert.Equal(1, reader.PlaintextReads);
    }

    /// <summary>A real database failure (a real SqlException) during the intake grant lookup is FILE_UNAVAILABLE (Transient) and no byte is read.</summary>
    [Fact]
    public async Task ScopingSqlFailure_Unavailable_NeverRead()
    {
        var s = await SeedAsync();
        var message = await AddMessageAsync(s);
        var attachment = await StoreAsync(s, TableTestFiles.InvoiceCsv(1), ArtifactContentTypes.Csv, message);
        var unreachable = new SqlIntakeArtifactAccess(() => "Server=tcp:127.0.0.1,1;Database=none;Integrated Security=true;Encrypt=false;Connect Timeout=1");
        var (executor, reader) = Build(unreachable);

        var result = await ExecuteAsync(executor, s, attachment);

        Assert.Equal("FILE_UNAVAILABLE", ErrorCode(result));
        Assert.Equal(NodeErrorCategory.Transient, result.ErrorCategory);
        Assert.Equal(0, reader.PlaintextReads);
    }

    // ---- type gate ----

    /// <summary>A zip trace and a screenshot of the run's own are refused as FILE_NOT_FOUND without reading a byte, identical to a missing file.</summary>
    [Fact]
    public async Task ZipTrace_RefusedWithoutReading()
    {
        var s = await SeedAsync();
        var trace = await StoreAsync(s, TableTestFiles.Xlsx("Trace", new[] { "a" }), ArtifactContentTypes.Zip);
        var screenshot = await StoreAsync(s, new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3 }, ArtifactContentTypes.Png);
        var (executor, reader) = Build();

        var traceResult = await ExecuteAsync(executor, s, trace);
        var screenshotResult = await ExecuteAsync(executor, s, screenshot);
        var missing = await ExecuteAsync(executor, s, Guid.NewGuid());

        Assert.Equal(0, reader.PlaintextReads);
        Assert.Equal("FILE_NOT_FOUND", ErrorCode(traceResult));
        Assert.Single(new[] { traceResult, screenshotResult, missing }.Select(r => (r.ErrorMessage, r.ErrorCategory, r.OutputPayloadJson)).Distinct());
    }

    /// <summary>A JSON result artifact is FILE_NOT_A_TABLE and its bytes are never read.</summary>
    [Fact]
    public async Task JsonArtifact_NotATable()
    {
        var s = await SeedAsync();
        var json = await StoreAsync(s, Encoding.UTF8.GetBytes("{\"rows\":[1,2]}"), ArtifactContentTypes.Json);
        var (executor, reader) = Build();

        var result = await ExecuteAsync(executor, s, json);

        Assert.Equal("FILE_NOT_A_TABLE", ErrorCode(result));
        Assert.Equal(NodeErrorCategory.Validation, result.ErrorCategory);
        Assert.Equal(0, reader.PlaintextReads);
    }

    // ---- audit rows ----

    /// <summary>The audit rows exist: Granted with the run's project and the declared attributes; Denied FILE_NOT_FOUND with only the artifact id; no marker from the file, its headers or its sheet name appears in any column.</summary>
    [Fact]
    public async Task AuditRowsWritten()
    {
        var s = await SeedAsync();
        var (otherProject, otherRun) = await SeedRunAsync(s.World, null);
        var own = await StoreAsync(s, Encoding.UTF8.GetBytes("HEADER-MARKER,Amount\r\nCELL-MARKER,1\r\n"));
        var foreign = await StoreAsync(new Seeded(s.World, otherProject, otherRun), TableTestFiles.InvoiceCsv(1), runId: otherRun, projectId: otherProject);
        var workbook = await StoreAsync(s, TableTestFiles.Xlsx("SHEET-MARKER", new[] { "H" }, new[] { "v" }));
        var (executor, _) = Build();

        var granted = await ExecuteAsync(executor, s, own, "granted");
        var denied = await ExecuteAsync(executor, s, foreign, "denied");
        var badSheet = await ExecuteAsync(executor, s, workbook, "bad-sheet", ("Sheet", "NO-SUCH-MARKER"));

        Assert.Equal(NodeExecutionStatus.Succeeded, granted.Status);
        Assert.Equal("FILE_NOT_FOUND", ErrorCode(denied));
        Assert.Equal("SHEET_NOT_FOUND", ErrorCode(badSheet));

        var grantedRow = Assert.Single(JsonDocument.Parse(await AuditJsonAsync(s.RunId, "granted")).RootElement.EnumerateArray().ToList());
        Assert.Equal("Granted", grantedRow.GetProperty("Outcome").GetString());
        Assert.Equal("artifacts", grantedRow.GetProperty("Category").GetString());
        Assert.Equal(s.ProjectId, grantedRow.GetProperty("ProjectId").GetGuid());
        Assert.Equal(s.TenantId, grantedRow.GetProperty("TenantId").GetGuid());
        var attributes = JsonDocument.Parse(grantedRow.GetProperty("Attributes").GetString()!).RootElement;
        Assert.Equal(own, attributes.GetProperty("artifactId").GetGuid());
        Assert.Equal(("Run", "csv", 1, 2), (attributes.GetProperty("sourceKind").GetString(), attributes.GetProperty("format").GetString(), attributes.GetProperty("rowCount").GetInt32(), attributes.GetProperty("columnCount").GetInt32()));
        Assert.False(attributes.GetProperty("truncated").GetBoolean());

        var deniedRow = Assert.Single(JsonDocument.Parse(await AuditJsonAsync(s.RunId, "denied")).RootElement.EnumerateArray().ToList());
        Assert.Equal(("Denied", "FILE_NOT_FOUND"), (deniedRow.GetProperty("Outcome").GetString(), deniedRow.GetProperty("ReasonCode").GetString()));
        Assert.Equal(s.ProjectId, deniedRow.GetProperty("ProjectId").GetGuid());
        var deniedAttributes = JsonDocument.Parse(deniedRow.GetProperty("Attributes").GetString()!).RootElement;
        Assert.Equal(new[] { "artifactId" }, deniedAttributes.EnumerateObject().Select(p => p.Name).ToArray());

        var errorRow = Assert.Single(JsonDocument.Parse(await AuditJsonAsync(s.RunId, "bad-sheet")).RootElement.EnumerateArray().ToList());
        Assert.Equal(("Error", "SHEET_NOT_FOUND"), (errorRow.GetProperty("Outcome").GetString(), errorRow.GetProperty("ReasonCode").GetString()));

        var everything = string.Concat(await AuditJsonAsync(s.RunId, "granted"), await AuditJsonAsync(s.RunId, "denied"), await AuditJsonAsync(s.RunId, "bad-sheet"));
        foreach (var marker in new[] { "HEADER-MARKER", "CELL-MARKER", "SHEET-MARKER", "NO-SUCH-MARKER", "Invoice_Number" })
        {
            Assert.DoesNotContain(marker, everything, StringComparison.Ordinal);
        }
    }
}
