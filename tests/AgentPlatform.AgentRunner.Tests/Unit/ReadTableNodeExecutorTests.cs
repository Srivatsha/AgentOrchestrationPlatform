// File: ReadTableNodeExecutorTests.cs
// Unit tests of the file.read_table executor (build-tabular-file-reading T2) and its pieces over fakes (no database, no real artifact store): the shared RunArtifactScope rule, the strict
// ArtifactId forms, the type and size gate before any byte (TF-C02), every failure mapping and category (TF-C20), scoping and store failures failing closed (TF-C01), the 30 s deadline and the
// concurrency gate (TF-C14), the audit rules (TF-C19: Granted required and written before the result, Denied and Error best effort, the identical not-found shape), that logs carry no
// values (TF-C18), the lower-only options, and that the executor has no writer dependency and the orchestrator needed no change (TF-C20, TF-C21). The real artifact store, the real intake
// grant and the real audit rows are proved in Integration/ReadTableScopingTests.cs.

namespace AgentPlatform.AgentRunner.Tests.Unit;

using System.Data.Common;
using System.Reflection;
using System.Text.Json;
using AgentPlatform.AgentRunner.Application.Bindings;
using AgentPlatform.AgentRunner.Application.Models;
using AgentPlatform.AgentRunner.Application.NodeTypes;
using AgentPlatform.AgentRunner.Domain.Enums;
using AgentPlatform.AgentRunner.Infrastructure.AgentInvoke;
using AgentPlatform.AgentRunner.Infrastructure.ExternalServices;
using AgentPlatform.AgentRunner.Infrastructure.NodeExecutors;
using AgentPlatform.AgentRunner.Infrastructure.Options;
using AgentPlatform.AgentRunner.Infrastructure.Orchestration;
using AgentPlatform.AgentRunner.Tests.TestSupport;
using AgentPlatform.Artifacts.Application.Interfaces;
using AgentPlatform.Artifacts.Domain;
using AgentPlatform.AgentToolkit.Application.Definitions;
using AgentPlatform.Audit.Domain;
using AgentPlatform.TabularFiles.Application;
using AgentPlatform.TabularFiles.Domain;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;

/// <summary>A database exception stand-in (SqlException cannot be constructed in a test).</summary>
internal sealed class FakeDbException : DbException
{
    /// <summary>Creates the exception.</summary>
    public FakeDbException() : base("db marker message")
    {
    }
}

/// <summary>Unit tests of RunArtifactScope and ReadTableNodeExecutor over fakes.</summary>
public sealed class ReadTableNodeExecutorTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid Project = Guid.NewGuid();
    private static readonly Guid Run = Guid.NewGuid();

    /// <summary>Everything one test needs.</summary>
    private sealed class Rig
    {
        public FakeArtifactStore Store { get; } = new();
        public FakeAttribution Attribution { get; } = new() { ProjectId = Project };
        public FakeIntakePolicy Intake { get; } = new();
        public RecordingTableAudit Audit { get; } = new();
        public CapturingLogger<ReadTableNodeExecutor> Logger { get; } = new();
        public TabularFileReadingOptions Options { get; } = new();
        public ITabularFileReader Reader { get; set; } = new TabularFileReader();
        public bool WithIntake { get; set; } = true;
        public TableReadGate Gate { get; private set; } = null!;

        public ReadTableNodeExecutor Build()
        {
            Gate = new TableReadGate(Microsoft.Extensions.Options.Options.Create(Options));
            var scope = new RunArtifactScope(Store, Attribution, WithIntake ? Intake : null);
            return new ReadTableNodeExecutor(scope, Store, Reader, Gate, Audit, Microsoft.Extensions.Options.Options.Create(Options), Logger);
        }

        public Guid AddCsv(byte[]? bytes = null, string contentType = ArtifactContentTypes.OctetStream, long? size = null) =>
            Store.Add(Tenant, Project, Run, bytes ?? TableTestFiles.InvoiceCsv(2), contentType, null, size);
    }

    private static NodeContext Context(string artifactId, params (string Key, string Value)[] extra)
    {
        var properties = new Dictionary<string, string> { ["ArtifactId"] = artifactId };
        foreach (var (key, value) in extra)
        {
            properties[key] = value;
        }

        return new NodeContext(Run, Tenant, "read", ReadTableNodeExecutor.NodeType, properties, NodeVisitCount: 1, PreviousOutputPayloadJson: null, ExternalEventPayloadJson: null);
    }

    private static string ErrorCode(NodeResult result) => JsonDocument.Parse(result.OutputPayloadJson!).RootElement.GetProperty("errorCode").GetString()!;

    // ---- the happy path ----

    /// <summary>A CSV of the run's own reads into rows, the output shape holds _row and field names, and Granted is written (required).</summary>
    [Fact]
    public async Task Csv_ReadsIntoRows_AndWritesTheRequiredGrantedRecord()
    {
        var rig = new Rig();
        var id = rig.AddCsv();

        var result = await rig.Build().ExecuteAsync(Context(id.ToString("D"), ("ColumnTypes", "Amount = number")), default);

        Assert.Equal(NodeExecutionStatus.Succeeded, result.Status);
        using var json = JsonDocument.Parse(result.OutputPayloadJson!);
        Assert.Equal(2, json.RootElement.GetProperty("rowCount").GetInt32());
        var first = json.RootElement.GetProperty("rows")[0];
        Assert.Equal(2, first.GetProperty("_row").GetInt32());
        Assert.Equal("INV-001", first.GetProperty("Invoice_Number").GetString());
        Assert.Equal(1.5, first.GetProperty("Amount").GetDouble());
        Assert.True(json.RootElement.GetProperty("untrusted").GetBoolean());
        var (record, required) = Assert.Single(rig.Audit.Records);
        Assert.True(required);
        Assert.Equal(AuditOutcome.Granted, record.Outcome);
        Assert.Equal((Tenant, Run, "read", (Guid?)Project, (Guid?)id), (record.TenantId, record.RunId, record.NodeId, record.ProjectId, record.ArtifactId));
        Assert.Equal(("Run", "csv"), (record.SourceKind, record.Format));
        Assert.Equal((2, 2), (record.RowCount, record.ColumnCount));
        Assert.Null(record.IntakeMessageId);
    }

    /// <summary>An email attachment the run may read is read and audited with source kind EmailAttachment and its message id.</summary>
    [Fact]
    public async Task EmailAttachment_WithGrant_IsRead_AndAuditedWithItsMessage()
    {
        var rig = new Rig();
        rig.Intake.Allow = true;
        var message = Guid.NewGuid();
        var id = rig.Store.Add(Tenant, Project, Guid.Empty, TableTestFiles.InvoiceCsv(1), ArtifactContentTypes.Csv, message);

        var result = await rig.Build().ExecuteAsync(Context(id.ToString("D")), default);

        Assert.Equal(NodeExecutionStatus.Succeeded, result.Status);
        var record = Assert.Single(rig.Audit.Records).Record;
        Assert.Equal(("EmailAttachment", (Guid?)message), (record.SourceKind, record.IntakeMessageId));
    }

    // ---- strict ArtifactId (SE-T18, TF-C02) ----

    /// <summary>ArtifactId is trimmed and may carry the artifact: prefix; every other form is the same FILE_NOT_FOUND and nothing is looked up.</summary>
    [Theory]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData("not-a-guid", false)]
    [InlineData("00000000-0000-0000-0000-000000000000", false)]
    [InlineData("{GUID}", false)]
    [InlineData("N-FORMAT", false)]
    [InlineData("artifact:", false)]
    [InlineData("artifact:artifact:GUID", false)]
    [InlineData("GUID", true)]
    [InlineData("  GUID  ", true)]
    [InlineData("artifact:GUID", true)]
    [InlineData("ARTIFACT:GUID", true)]
    [InlineData("artifact: GUID", true)]
    public async Task ArtifactIdForms(string form, bool valid)
    {
        var rig = new Rig();
        var id = rig.AddCsv();
        var text = form.Replace("N-FORMAT", id.ToString("N"), StringComparison.Ordinal).Replace("{GUID}", "{" + id.ToString("D") + "}", StringComparison.Ordinal).Replace("GUID", id.ToString("D"), StringComparison.Ordinal);

        var result = await rig.Build().ExecuteAsync(Context(text), default);

        if (valid)
        {
            Assert.Equal(NodeExecutionStatus.Succeeded, result.Status);
        }
        else
        {
            Assert.Equal("FILE_NOT_FOUND", ErrorCode(result));
            Assert.Equal(NodeErrorCategory.Validation, result.ErrorCategory);
            Assert.Equal(0, rig.Store.Finds);
            Assert.Equal(0, rig.Store.PlaintextReads);
        }
    }

    // ---- type and size gate (TF-C02) ----

    /// <summary>A browser trace (zip) and a screenshot (png, jpeg) are FILE_NOT_FOUND, byte-identical to a missing file, and their bytes are never read.</summary>
    [Theory]
    [InlineData(ArtifactContentTypes.Zip)]
    [InlineData(ArtifactContentTypes.Png)]
    [InlineData(ArtifactContentTypes.Jpeg)]
    public async Task ZipTrace_NotFound_ReaderNeverCalled(string contentType)
    {
        var rig = new Rig();
        var trace = rig.AddCsv(contentType: contentType);

        var traceResult = await rig.Build().ExecuteAsync(Context(trace.ToString("D")), default);
        var missingResult = await rig.Build().ExecuteAsync(Context(Guid.NewGuid().ToString("D")), default);

        Assert.Equal(0, rig.Store.PlaintextReads);
        Assert.Equal("FILE_NOT_FOUND", ErrorCode(traceResult));
        Assert.Equal((missingResult.ErrorMessage, missingResult.ErrorCategory, missingResult.OutputPayloadJson), (traceResult.ErrorMessage, traceResult.ErrorCategory, traceResult.OutputPayloadJson));
    }

    /// <summary>A JSON result, a PDF, a TIFF and an unknown type are FILE_NOT_A_TABLE (Validation) before any byte is read.</summary>
    [Theory]
    [InlineData(ArtifactContentTypes.Json)]
    [InlineData(ArtifactContentTypes.Pdf)]
    [InlineData(ArtifactContentTypes.Tiff)]
    [InlineData("text/plain")]
    public async Task Json_Pdf_NotATable_NoRead(string contentType)
    {
        var rig = new Rig();
        var id = rig.AddCsv(contentType: contentType);

        var result = await rig.Build().ExecuteAsync(Context(id.ToString("D")), default);

        Assert.Equal("FILE_NOT_A_TABLE", ErrorCode(result));
        Assert.Equal(NodeErrorCategory.Validation, result.ErrorCategory);
        Assert.Equal(0, rig.Store.PlaintextReads);
        Assert.Equal(TableReadCodes.FileNotATable, Assert.Single(rig.Audit.Records).Record.ReasonCode);
    }

    /// <summary>A file over 16 MiB (from the row's size) is FILE_TOO_LARGE with its size in MB, and the bytes are never read.</summary>
    [Fact]
    public async Task OverSize_Refused_NoRead()
    {
        var rig = new Rig();
        var id = rig.AddCsv(size: 21L * 1024 * 1024 + 400 * 1024);

        var result = await rig.Build().ExecuteAsync(Context(id.ToString("D")), default);

        Assert.Equal("FILE_TOO_LARGE", ErrorCode(result));
        Assert.Contains("21.4 MB", result.ErrorMessage, StringComparison.Ordinal);
        Assert.Equal(0, rig.Store.PlaintextReads);
    }

    // ---- scoping (TF-C01) ----

    /// <summary>Foreign tenant, other run, other project, a missing id and an intake artifact with no grant are all the identical FILE_NOT_FOUND, with the identical audit shape (only the artifact id).</summary>
    [Fact]
    public async Task NotFound_SameShapeForForeignAndMissing()
    {
        var rig = new Rig();
        var otherTenant = rig.Store.Add(Guid.NewGuid(), Project, Run, TableTestFiles.InvoiceCsv(1));
        var otherRun = rig.Store.Add(Tenant, Project, Guid.NewGuid(), TableTestFiles.InvoiceCsv(1));
        var otherProject = rig.Store.Add(Tenant, Guid.NewGuid(), Run, TableTestFiles.InvoiceCsv(1));
        var noGrant = rig.Store.Add(Tenant, Project, Guid.Empty, TableTestFiles.InvoiceCsv(1), ArtifactContentTypes.Csv, Guid.NewGuid());
        var executor = rig.Build();
        var results = new List<NodeResult>();
        foreach (var id in new[] { otherTenant, otherRun, otherProject, noGrant, Guid.NewGuid() })
        {
            results.Add(await executor.ExecuteAsync(Context(id.ToString("D")), default));
        }

        Assert.All(results, r => Assert.Equal("FILE_NOT_FOUND", ErrorCode(r)));
        Assert.Single(results.Select(r => (r.ErrorMessage, r.ErrorCategory, r.OutputPayloadJson)).Distinct());
        Assert.Equal(0, rig.Store.PlaintextReads);
        var shapes = rig.Audit.Records.Select(r => r.Record with { ArtifactId = null, DurationMs = 0 }).Distinct().ToList();
        Assert.Single(shapes);
        var shape = shapes[0];
        Assert.Equal(AuditOutcome.Denied, shape.Outcome);
        Assert.Equal((TableReadCodes.FileNotFound, (Guid?)Project), (shape.ReasonCode, shape.ProjectId));
        Assert.Null(shape.SourceKind);
        Assert.Null(shape.IntakeMessageId);
        Assert.Null(shape.SizeBytes);
        Assert.Null(shape.Format);
        Assert.All(rig.Audit.Records, r => Assert.False(r.Required));
    }

    /// <summary>An unknown run and a host with no intake policy composed are the same not-found; the unknown run's audit record has no project.</summary>
    [Fact]
    public async Task UnknownRun_And_NoIntakePolicy_AreNotFound()
    {
        var rig = new Rig { WithIntake = false };
        var attachment = rig.Store.Add(Tenant, Project, Guid.Empty, TableTestFiles.InvoiceCsv(1), ArtifactContentTypes.Csv, Guid.NewGuid());
        var own = rig.AddCsv();

        var noPolicy = await rig.Build().ExecuteAsync(Context(attachment.ToString("D")), default);
        rig.Attribution.Unknown = true;
        var unknown = await rig.Build().ExecuteAsync(Context(own.ToString("D")), default);

        Assert.Equal("FILE_NOT_FOUND", ErrorCode(noPolicy));
        Assert.Equal("FILE_NOT_FOUND", ErrorCode(unknown));
        Assert.Null(rig.Audit.Records.Last().Record.ProjectId);
        Assert.Equal(0, rig.Store.PlaintextReads);
    }

    /// <summary>A database failure or timeout while scoping (find, attribution or the intake grant) is FILE_UNAVAILABLE (Transient), never found and never not-found, and nothing is read.</summary>
    [Fact]
    public async Task ScopingSqlFailure_Unavailable_NeverRead()
    {
        foreach (var failure in new Exception[] { new FakeDbException(), new TimeoutException("marker") })
        {
            var findRig = new Rig();
            var id = findRig.AddCsv();
            findRig.Store.FindThrows = failure;
            var attributionRig = new Rig();
            var id2 = attributionRig.AddCsv();
            attributionRig.Attribution.Throws = failure;
            var intakeRig = new Rig();
            intakeRig.Intake.Throws = failure;
            var id3 = intakeRig.Store.Add(Tenant, Project, Guid.Empty, TableTestFiles.InvoiceCsv(1), ArtifactContentTypes.Csv, Guid.NewGuid());

            foreach (var (rig, artifact) in new[] { (findRig, id), (attributionRig, id2), (intakeRig, id3) })
            {
                var result = await rig.Build().ExecuteAsync(Context(artifact.ToString("D")), default);

                Assert.Equal("FILE_UNAVAILABLE", ErrorCode(result));
                Assert.Equal(NodeErrorCategory.Transient, result.ErrorCategory);
                Assert.Equal(0, rig.Store.PlaintextReads);
                Assert.DoesNotContain("marker", result.ErrorMessage, StringComparison.Ordinal);
            }
        }
    }

    // ---- store failures ----

    /// <summary>A missing object is FILE_NOT_FOUND (identical, only the artifact id audited); an unreachable store is Transient FILE_UNAVAILABLE; integrity and key failures are FILE_UNAVAILABLE as ToolFailure (retrying will not help).</summary>
    [Fact]
    public async Task ReadPlaintextFailures_MapByCode()
    {
        var notFound = new Rig();
        var a = notFound.AddCsv();
        notFound.Store.ReadThrows = new ArtifactException(ArtifactErrorCodes.NotFound);
        var unavailable = new Rig();
        var b = unavailable.AddCsv();
        unavailable.Store.ReadThrows = new ArtifactException(ArtifactErrorCodes.Unavailable);
        var integrity = new Rig();
        var c = integrity.AddCsv();
        integrity.Store.ReadThrows = new ArtifactException(ArtifactErrorCodes.Integrity);
        var io = new Rig();
        var d = io.AddCsv();
        io.Store.ReadThrows = new IOException("marker path C:\\secret");

        var rN = await notFound.Build().ExecuteAsync(Context(a.ToString("D")), default);
        var rU = await unavailable.Build().ExecuteAsync(Context(b.ToString("D")), default);
        var rI = await integrity.Build().ExecuteAsync(Context(c.ToString("D")), default);
        var rIo = await io.Build().ExecuteAsync(Context(d.ToString("D")), default);

        Assert.Equal(("FILE_NOT_FOUND", NodeErrorCategory.Validation), (ErrorCode(rN), rN.ErrorCategory));
        var notFoundRecord = Assert.Single(notFound.Audit.Records).Record;
        Assert.Null(notFoundRecord.SourceKind);
        Assert.Null(notFoundRecord.SizeBytes);
        Assert.Null(notFoundRecord.Format);
        Assert.Equal(("FILE_UNAVAILABLE", NodeErrorCategory.Transient), (ErrorCode(rU), rU.ErrorCategory));
        Assert.Equal(("FILE_UNAVAILABLE", NodeErrorCategory.ToolFailure), (ErrorCode(rI), rI.ErrorCategory));
        Assert.Equal(("FILE_UNAVAILABLE", NodeErrorCategory.Transient), (ErrorCode(rIo), rIo.ErrorCategory));
        Assert.DoesNotContain("marker", rIo.ErrorMessage, StringComparison.Ordinal);
        Assert.Equal(io.Gate.Slots, io.Gate.Available);
    }

    // ---- failure mapping and categories (TF-C20) ----

    /// <summary>FILE_UNAVAILABLE is the only Transient code, TABLE_READ_TIMEOUT is a ToolFailure, every other code is Validation.</summary>
    [Fact]
    public void OnlyUnavailableIsTransient()
    {
        foreach (var code in TableReadCodes.All)
        {
            var expected = code switch
            {
                TableReadCodes.FileUnavailable => NodeErrorCategory.Transient,
                TableReadCodes.TableReadTimeout => NodeErrorCategory.ToolFailure,
                _ => NodeErrorCategory.Validation,
            };
            Assert.Equal(expected, ReadTableNodeExecutor.CategoryFor(code));
        }

        Assert.False(NodeTypeDescriptorCatalog.Find("file.read_table")!.Behaviour.RetrySupported);
    }

    /// <summary>A parse failure carries its code, row and column in the output and "CODE: text" in the message, as Validation, and writes an Error audit record (best effort).</summary>
    [Fact]
    public async Task ParseFailure_CarriesCodeRowAndColumn()
    {
        var rig = new Rig();
        var id = rig.AddCsv(System.Text.Encoding.UTF8.GetBytes("A,B\r\n1,2\r\n3,4,5\r\n"));

        var result = await rig.Build().ExecuteAsync(Context(id.ToString("D")), default);

        Assert.Equal(NodeExecutionStatus.Failed, result.Status);
        Assert.Equal(NodeErrorCategory.Validation, result.ErrorCategory);
        Assert.StartsWith("ROW_COLUMN_COUNT: ", result.ErrorMessage, StringComparison.Ordinal);
        using var json = JsonDocument.Parse(result.OutputPayloadJson!);
        Assert.Equal("ROW_COLUMN_COUNT", json.RootElement.GetProperty("errorCode").GetString());
        Assert.Equal(3, json.RootElement.GetProperty("row").GetInt32());
        var (record, required) = Assert.Single(rig.Audit.Records);
        Assert.False(required);
        Assert.Equal((AuditOutcome.Error, "ROW_COLUMN_COUNT"), (record.Outcome, record.ReasonCode));
    }

    /// <summary>The refusals of the real reader map to the right category: too many rows, unknown sheet, encrypted-looking OLE2, a bad option.</summary>
    [Fact]
    public async Task ReaderRefusals_MapToValidation_AndBadOptionsAreValidation()
    {
        var rig = new Rig();
        var many = rig.AddCsv(TableTestFiles.InvoiceCsv(501));
        var xlsx = rig.Store.Add(Tenant, Project, Run, TableTestFiles.Xlsx("Invoices", new[] { "A" }, new[] { "1" }));
        var ole2 = rig.Store.Add(Tenant, Project, Run, new byte[] { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1, 0, 0, 0, 0 });
        var executor = rig.Build();

        var tooMany = await executor.ExecuteAsync(Context(many.ToString("D")), default);
        var sheet = await executor.ExecuteAsync(Context(xlsx.ToString("D"), ("Sheet", "Nope")), default);
        var legacy = await executor.ExecuteAsync(Context(ole2.ToString("D")), default);
        var badOption = await executor.ExecuteAsync(Context(many.ToString("D"), ("HeaderRow", "abc")), default);
        var takeFirst = await executor.ExecuteAsync(Context(many.ToString("D"), ("IfMoreRows", "takeFirst")), default);

        Assert.Equal("TABLE_TOO_MANY_ROWS", ErrorCode(tooMany));
        Assert.Equal("SHEET_NOT_FOUND", ErrorCode(sheet));
        Assert.Equal("FILE_LEGACY_XLS", ErrorCode(legacy));
        Assert.All(new[] { tooMany, sheet, legacy, badOption }, r => Assert.Equal(NodeErrorCategory.Validation, r.ErrorCategory));
        Assert.Equal(ReadTableNodeExecutor.OptionsInvalidCode, ErrorCode(badOption));
        Assert.Equal(NodeExecutionStatus.Succeeded, takeFirst.Status);
        using var json = JsonDocument.Parse(takeFirst.OutputPayloadJson!);
        Assert.True(json.RootElement.GetProperty("truncated").GetBoolean());
        Assert.Equal(500, json.RootElement.GetProperty("rowCount").GetInt32());
    }

    /// <summary>An unexpected exception from the reader is FILE_INVALID, its message never escapes (result or logs), and the gate slot is released.</summary>
    [Fact]
    public async Task UnexpectedReaderException_IsFileInvalid_MessageNeverEscapes()
    {
        var rig = new Rig { Reader = new FakeTableReader { Throws = new InvalidOperationException("EXCEPTION-MARKER-xyz") } };
        var id = rig.AddCsv();

        var result = await rig.Build().ExecuteAsync(Context(id.ToString("D")), default);

        Assert.Equal("FILE_INVALID", ErrorCode(result));
        Assert.DoesNotContain("EXCEPTION-MARKER", result.ErrorMessage + result.OutputPayloadJson, StringComparison.Ordinal);
        Assert.DoesNotContain(rig.Logger.Entries, e => e.Message.Contains("EXCEPTION-MARKER", StringComparison.Ordinal));
        Assert.Equal(rig.Gate.Slots, rig.Gate.Available);
    }

    /// <summary>An output over the lowered cap is TABLE_TOO_LARGE.</summary>
    [Fact]
    public async Task OutputOverTheLoweredCap_IsTableTooLarge()
    {
        var rig = new Rig { Reader = new FakeTableReader { Outcome = TabularReadOutcome.Ok("{}", 5000, new TabularReadFacts("csv", 10, 1, 1, 0, false)) } };
        rig.Options.MaxOutputBytes = 1000;
        var id = rig.AddCsv();

        var result = await rig.Build().ExecuteAsync(Context(id.ToString("D")), default);

        Assert.Equal("TABLE_TOO_LARGE", ErrorCode(result));
        Assert.Empty(rig.Audit.Records.Where(r => r.Record.Outcome == AuditOutcome.Granted));
    }

    // ---- deadline and gate (TF-C14) ----

    /// <summary>The executor owns the deadline: a reader that waits for its token is cancelled at the deadline and the step is TABLE_READ_TIMEOUT (ToolFailure), with the gate slot released.</summary>
    [Fact]
    public async Task InjectedToken_Timeout()
    {
        var rig = new Rig { Reader = new FakeTableReader { WaitForDeadlineAndThrow = true } };
        rig.Options.DeadlineSeconds = 1;
        var id = rig.AddCsv();

        var result = await rig.Build().ExecuteAsync(Context(id.ToString("D")), CancellationToken.None);

        Assert.Equal(("TABLE_READ_TIMEOUT", NodeErrorCategory.ToolFailure), (ErrorCode(result), result.ErrorCategory));
        Assert.Equal(rig.Gate.Slots, rig.Gate.Available);
        Assert.Equal(TableReadCodes.TableReadTimeout, Assert.Single(rig.Audit.Records).Record.ReasonCode);
    }

    /// <summary>With two slots, a third read waits (its reader is not called) until one finishes, then runs.</summary>
    [Fact]
    public async Task ThirdReadWaits()
    {
        var release = new ManualResetEventSlim(false);
        var reader = new FakeTableReader { Block = release };
        var rig = new Rig { Reader = reader };
        var id = rig.AddCsv();
        var executor = rig.Build();

        var first = Task.Run(() => executor.ExecuteAsync(Context(id.ToString("D")), default));
        var second = Task.Run(() => executor.ExecuteAsync(Context(id.ToString("D")), default));
        await WaitUntilAsync(() => reader.Calls == 2);
        var third = Task.Run(() => executor.ExecuteAsync(Context(id.ToString("D")), default));
        await Task.Delay(300);

        Assert.Equal(2, reader.Calls);
        Assert.Equal(0, rig.Gate.Available);
        release.Set();
        var results = await Task.WhenAll(first, second, third);
        Assert.All(results, r => Assert.Equal(NodeExecutionStatus.Succeeded, r.Status));
        Assert.Equal(3, reader.Calls);
        Assert.Equal(rig.Gate.Slots, rig.Gate.Available);
    }

    /// <summary>A wait for the gate that expires is FILE_UNAVAILABLE (Transient) and nothing is read for the waiter.</summary>
    [Fact]
    public async Task GateTimeout_Unavailable()
    {
        var release = new ManualResetEventSlim(false);
        var reader = new FakeTableReader { Block = release };
        var rig = new Rig { Reader = reader };
        rig.Options.MaxConcurrentReads = 1;
        rig.Options.GateWaitSeconds = 1;
        var id = rig.AddCsv();
        var executor = rig.Build();
        var first = Task.Run(() => executor.ExecuteAsync(Context(id.ToString("D")), default));
        await WaitUntilAsync(() => reader.Calls == 1);

        var waiter = await executor.ExecuteAsync(Context(id.ToString("D")), default);

        Assert.Equal(("FILE_UNAVAILABLE", NodeErrorCategory.Transient), (ErrorCode(waiter), waiter.ErrorCategory));
        Assert.Equal(1, reader.Calls);
        release.Set();
        Assert.Equal(NodeExecutionStatus.Succeeded, (await first).Status);
    }

    /// <summary>Configuration can only lower the platform maxima and never goes below 1.</summary>
    [Fact]
    public void ConfigCannotRaise()
    {
        var raised = new TabularFileReadingOptions { MaxConcurrentReads = 99, DeadlineSeconds = 999, GateWaitSeconds = 999, MaxOutputBytes = int.MaxValue };
        var zero = new TabularFileReadingOptions { MaxConcurrentReads = 0, DeadlineSeconds = -5, GateWaitSeconds = 0, MaxOutputBytes = 0 };
        var lowered = new TabularFileReadingOptions { MaxConcurrentReads = 1, DeadlineSeconds = 7, GateWaitSeconds = 9, MaxOutputBytes = 1000 };

        Assert.Equal((2, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(60), 256 * 1024), (raised.EffectiveConcurrentReads(), raised.EffectiveDeadline(), raised.EffectiveGateWait(), raised.EffectiveMaxOutputBytes()));
        Assert.Equal((1, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1), 1), (zero.EffectiveConcurrentReads(), zero.EffectiveDeadline(), zero.EffectiveGateWait(), zero.EffectiveMaxOutputBytes()));
        Assert.Equal((1, TimeSpan.FromSeconds(7), TimeSpan.FromSeconds(9), 1000), (lowered.EffectiveConcurrentReads(), lowered.EffectiveDeadline(), lowered.EffectiveGateWait(), lowered.EffectiveMaxOutputBytes()));
        Assert.Equal(2, new TableReadGate(Microsoft.Extensions.Options.Options.Create(raised)).Slots);
    }

    // ---- audit (TF-C19) ----

    /// <summary>Granted is required: when its write fails the step is FILE_UNAVAILABLE (Transient) and no rows are returned.</summary>
    [Fact]
    public async Task GrantedWriteFails_NoRows_Unavailable()
    {
        var rig = new Rig();
        rig.Audit.ThrowOnRequired = new InvalidOperationException("AUDIT-MARKER");
        var id = rig.AddCsv();

        var result = await rig.Build().ExecuteAsync(Context(id.ToString("D")), default);

        Assert.Equal(NodeExecutionStatus.Failed, result.Status);
        Assert.Equal(("FILE_UNAVAILABLE", NodeErrorCategory.Transient), (ErrorCode(result), result.ErrorCategory));
        Assert.DoesNotContain("INV-001", result.OutputPayloadJson, StringComparison.Ordinal);
        Assert.DoesNotContain("AUDIT-MARKER", result.ErrorMessage + result.OutputPayloadJson, StringComparison.Ordinal);
        Assert.Equal(rig.Gate.Slots, rig.Gate.Available);
    }

    /// <summary>The Granted record is written before the result is returned (the call that returns the rows has already recorded it).</summary>
    [Fact]
    public async Task Granted_WrittenBeforeResult()
    {
        var rig = new Rig();
        var id = rig.AddCsv();
        var seenAtAudit = -1;
        var audit = new RecordingTableAudit();
        var executor = new ReadTableNodeExecutor(
            new RunArtifactScope(rig.Store, rig.Attribution, null), rig.Store, new OrderProbeReader(() => seenAtAudit = audit.Records.Count), new TableReadGate(Microsoft.Extensions.Options.Options.Create(rig.Options)), audit,
            Microsoft.Extensions.Options.Options.Create(rig.Options), rig.Logger);

        var result = await executor.ExecuteAsync(Context(id.ToString("D")), default);

        Assert.Equal(NodeExecutionStatus.Succeeded, result.Status);
        Assert.Equal(0, seenAtAudit);
        Assert.Single(audit.Records);
        Assert.Equal(AuditOutcome.Granted, audit.Records[0].Record.Outcome);
    }

    /// <summary>A failed Denied or Error write never changes the refusal.</summary>
    [Fact]
    public async Task DeniedWriteFails_RefusalUnchanged()
    {
        var good = new Rig();
        var failing = new Rig();
        failing.Audit.ThrowOnOptional = new InvalidOperationException("AUDIT-MARKER");

        var expected = await good.Build().ExecuteAsync(Context(Guid.NewGuid().ToString("D")), default);
        var actual = await failing.Build().ExecuteAsync(Context(Guid.NewGuid().ToString("D")), default);

        Assert.Equal((expected.ErrorMessage, expected.ErrorCategory, expected.OutputPayloadJson), (actual.ErrorMessage, actual.ErrorCategory, actual.OutputPayloadJson));
        Assert.Contains(failing.Logger.Entries, e => e.Level == LogLevel.Error && !e.Message.Contains("AUDIT-MARKER", StringComparison.Ordinal));
    }

    /// <summary>Denied for FILE_NOT_FOUND, FILE_UNSAFE, FILE_MACROS and FILE_ENCRYPTED; Error for every other code; Granted without a code.</summary>
    [Fact]
    public void OutcomeMapping_EveryCode()
    {
        foreach (var code in TableReadCodes.All)
        {
            var expected = code is TableReadCodes.FileNotFound or TableReadCodes.FileUnsafe or TableReadCodes.FileMacros or TableReadCodes.FileEncrypted ? AuditOutcome.Denied : AuditOutcome.Error;
            Assert.Equal(expected, new TableReadAuditRecord(Tenant, Run, "n", null, code, 0, null).Outcome);
        }

        Assert.Equal(AuditOutcome.Granted, new TableReadAuditRecord(Tenant, Run, "n", null, null, 0, null).Outcome);
    }

    /// <summary>The event type declares exactly the allowed attributes in category artifacts and nothing that could hold a file name, sheet name, header or value.</summary>
    [Fact]
    public void AuditEventType_DeclaresOnlyAllowedAttributes()
    {
        var definition = Assert.Single(new TableReadAuditEventTypes().Definitions);

        Assert.Equal(("runner.file.table-read", "artifacts"), (definition.EventType, definition.Category));
        Assert.Equal(
            new[] { "artifactId", "columnCount", "format", "intakeMessageId", "rowCount", "sizeBytes", "skippedCount", "sourceKind", "truncated" },
            definition.Attributes.Select(a => a.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray());
    }

    // ---- logs (TF-C18) ----

    /// <summary>Logs at every level carry ids, counts and codes only: markers in a header, a cell, a sheet name and an error excerpt never appear.</summary>
    [Fact]
    public async Task Logs_CarryNoValues()
    {
        var rig = new Rig();
        var csv = rig.AddCsv(System.Text.Encoding.UTF8.GetBytes("HEADER-MARKER,Amount\r\nCELL-MARKER,abc\r\n"));
        var xlsx = rig.Store.Add(Tenant, Project, Run, TableTestFiles.Xlsx("SHEET-MARKER", new[] { "H" }, new[] { "v" }));
        var executor = rig.Build();

        var ok = await executor.ExecuteAsync(Context(csv.ToString("D")), default);
        var mismatch = await executor.ExecuteAsync(Context(csv.ToString("D"), ("ColumnTypes", "Amount = number")), default);
        var sheet = await executor.ExecuteAsync(Context(xlsx.ToString("D"), ("Sheet", "NO-SUCH-MARKER")), default);

        Assert.Equal(NodeExecutionStatus.Succeeded, ok.Status);
        Assert.Contains("abc", mismatch.ErrorMessage, StringComparison.Ordinal);
        Assert.Contains("SHEET-MARKER", sheet.ErrorMessage, StringComparison.Ordinal);
        Assert.NotEmpty(rig.Logger.Entries);
        foreach (var marker in new[] { "HEADER-MARKER", "CELL-MARKER", "SHEET-MARKER", "NO-SUCH-MARKER", "'abc'", "Invoice-001" })
        {
            Assert.DoesNotContain(rig.Logger.Entries, e => e.Message.Contains(marker, StringComparison.Ordinal));
        }
    }

    // ---- structure (TF-C20, TF-C21) ----

    /// <summary>The executor and its scoping helper take no artifact writer, result sink or file system dependency.</summary>
    [Fact]
    public void Executor_HasNoWriterOrFileSystemDependency()
    {
        var parameterTypes = typeof(ReadTableNodeExecutor).GetConstructors().SelectMany(c => c.GetParameters()).Select(p => p.ParameterType)
            .Concat(typeof(RunArtifactScope).GetConstructors().SelectMany(c => c.GetParameters()).Select(p => p.ParameterType)).ToList();

        Assert.DoesNotContain(parameterTypes, t => t == typeof(IArtifactWriter) || t == typeof(IResultArtifactSink) || t.Namespace == "System.IO");
        Assert.Contains(typeof(IArtifactContentReader), parameterTypes);
    }

    /// <summary>No orchestration change: version unchanged, the node is an activity (not orchestration-handled), only ArtifactId is bindable and the sub-workflow allow-list does not hold it.</summary>
    [Fact]
    public void OrchestrationNeedsNoChange()
    {
        Assert.Equal("1.0", WorkflowOrchestration.OrchestrationVersion);
        Assert.False(ControlNodeTypes.IsOrchestrationHandled(ReadTableNodeExecutor.NodeType));
        Assert.Equal(new[] { "ArtifactId" }, NodeBindings.BindableKeys(ReadTableNodeExecutor.NodeType).ToArray());
        var allowed = (HashSet<string>)typeof(WorkflowOrchestration).GetField("SubWorkflowAllowedNodeTypes", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
        Assert.DoesNotContain(ReadTableNodeExecutor.NodeType, allowed);
    }

    private sealed class OrderProbeReader : ITabularFileReader
    {
        private readonly Action _onRead;

        public OrderProbeReader(Action onRead) => _onRead = onRead;

        public TabularReadOutcome Read(ReadOnlyMemory<byte> content, string? storedContentType, TableReadOptions options, CancellationToken ct)
        {
            _onRead();
            return TabularReadOutcome.Ok("{\"rows\":[]}", 11, new TabularReadFacts("csv", content.Length, 0, 0, 0, false));
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "The condition was not reached in time.");
            await Task.Delay(20);
        }
    }
}

/// <summary>Unit tests of the shared RunArtifactScope rule over fakes (TF-C01).</summary>
public sealed class RunArtifactScopeTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid Project = Guid.NewGuid();
    private static readonly Guid Run = Guid.NewGuid();

    /// <summary>Every unreachable case is the same answer (no row), the positive controls are reachable.</summary>
    [Fact]
    public async Task EveryUnreachableCase_SameAnswer()
    {
        var store = new FakeArtifactStore();
        var attribution = new FakeAttribution { ProjectId = Project };
        var intake = new FakeIntakePolicy();
        var bytes = new byte[] { 1 };
        var foreignTenant = store.Add(Guid.NewGuid(), Project, Run, bytes);
        var otherRun = store.Add(Tenant, Project, Guid.NewGuid(), bytes);
        var otherProject = store.Add(Tenant, Guid.NewGuid(), Run, bytes);
        var noGrant = store.Add(Tenant, Project, Guid.Empty, bytes, ArtifactContentTypes.Csv, Guid.NewGuid());
        var zip = store.Add(Tenant, Project, Run, bytes, ArtifactContentTypes.Zip);
        var png = store.Add(Tenant, Project, Run, bytes, ArtifactContentTypes.Png);
        var jpeg = store.Add(Tenant, Project, Run, bytes, ArtifactContentTypes.Jpeg);
        var runWithMessageId = store.Add(Tenant, Project, Run, bytes, ArtifactContentTypes.Csv, Guid.NewGuid()); // EI-R10: an intake message owns it, so RunId must not match
        var own = store.Add(Tenant, Project, Run, bytes);
        var attachment = store.Add(Tenant, Project, Guid.Empty, bytes, ArtifactContentTypes.Csv, Guid.NewGuid());
        var withPolicy = new RunArtifactScope(store, attribution, intake);
        var withoutPolicy = new RunArtifactScope(store, attribution, null);

        foreach (var id in new[] { foreignTenant, otherRun, otherProject, noGrant, zip, png, jpeg, runWithMessageId, Guid.NewGuid() })
        {
            var result = await withPolicy.ResolveAsync(Tenant, Run, id, default);
            Assert.Null(result.Metadata);
            Assert.Equal(Project, result.RunProjectId);
        }

        Assert.NotNull((await withPolicy.ResolveAsync(Tenant, Run, own, default)).Metadata);
        Assert.Null((await withPolicy.ResolveAsync(Tenant, Run, attachment, default)).Metadata);
        intake.Allow = true;
        Assert.NotNull((await withPolicy.ResolveAsync(Tenant, Run, attachment, default)).Metadata);
        Assert.Null((await withoutPolicy.ResolveAsync(Tenant, Run, attachment, default)).Metadata);
        Assert.NotNull((await withoutPolicy.ResolveAsync(Tenant, Run, own, default)).Metadata);
    }

    /// <summary>An unknown run is not found; a database or timeout failure is NOT swallowed (the caller decides), so it can never turn into found.</summary>
    [Fact]
    public async Task UnknownRun_IsNotFound_AndFailuresPropagate()
    {
        var store = new FakeArtifactStore();
        var own = store.Add(Tenant, Project, Run, new byte[] { 1 });
        var attribution = new FakeAttribution { ProjectId = Project, Unknown = true };
        var scope = new RunArtifactScope(store, attribution, null);

        var unknown = await scope.ResolveAsync(Tenant, Run, own, default);

        Assert.Null(unknown.Metadata);
        Assert.Null(unknown.RunProjectId);
        attribution.Unknown = false;
        attribution.Throws = new FakeDbException();
        await Assert.ThrowsAsync<FakeDbException>(() => scope.ResolveAsync(Tenant, Run, own, default));
        attribution.Throws = null;
        store.FindThrows = new TimeoutException();
        await Assert.ThrowsAsync<TimeoutException>(() => scope.ResolveAsync(Tenant, Run, own, default));
    }
}
