// File: TableReadAudit.cs
// The audit of one file.read_table read (build-tabular-file-reading D8, SE-T19, TF-C19): the event type runner.file.table-read (category "artifacts", next to
// artifacts.artifact.downloaded) and the writer over the shared platform audit (IAuditWriter).
//   * Typed columns: TenantId, ProjectId (the RUN's project, never the artifact row's), RunId, NodeId, DurationMs, Outcome and ReasonCode (the D4 code; null when Granted).
//   * Attributes (allow-listed): artifactId (the requested id), sourceKind (Run or EmailAttachment), intakeMessageId (email only), format (csv or xlsx), sizeBytes, rowCount, columnCount,
//     skippedCount, truncated. On FILE_NOT_FOUND the ONLY attribute is the requested artifactId, so the record never tells a foreign artifact from a missing one.
//   * NEVER a file name, sheet name, header, value, key or error text.
// Granted is REQUIRED: the executor writes it before the rows are returned and a failed write fails the step (FILE_UNAVAILABLE, no rows). Denied (FILE_NOT_FOUND, FILE_UNSAFE, FILE_MACROS,
// FILE_ENCRYPTED) and Error (every other code) are best effort: a failed write is logged by exception type and the refusal is returned unchanged (docs/audit.md section 2).
// The caller is the Runner's registered service client acting for the tenant, built explicitly because an activity has no HTTP request.

namespace AgentPlatform.AgentRunner.Infrastructure.ExternalServices;

using AgentPlatform.Audit.Application;
using AgentPlatform.Audit.Domain;
using AgentPlatform.TabularFiles.Domain;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

/// <summary>The audit event type of a table read.</summary>
public sealed class TableReadAuditEventTypes : IAuditEventTypeProvider
{
    /// <summary>The event type of one table read (any outcome).</summary>
    public const string TableRead = "runner.file.table-read";

    /// <summary>The category (an artifact content read).</summary>
    public const string Category = "artifacts";

    /// <inheritdoc/>
    public IEnumerable<AuditEventTypeDefinition> Definitions { get; } = new[]
    {
        AuditEventTypeDefinition.Of(
            TableRead,
            Category,
            AuditAttributeSpec.Identifier("artifactId", loggable: true),
            AuditAttributeSpec.Text("sourceKind", 20, loggable: true),
            AuditAttributeSpec.Identifier("intakeMessageId", loggable: true),
            AuditAttributeSpec.Text("format", 10, loggable: true),
            AuditAttributeSpec.Integer("sizeBytes", loggable: true),
            AuditAttributeSpec.Integer("rowCount", loggable: true),
            AuditAttributeSpec.Integer("columnCount", loggable: true),
            AuditAttributeSpec.Integer("skippedCount", loggable: true),
            AuditAttributeSpec.Flag("truncated", loggable: true)),
    };
}

/// <summary>The facts of one table read for the audit record. No file name, sheet name, header, value, key or message text.</summary>
/// <param name="TenantId">The run's tenant (validated run context).</param>
/// <param name="RunId">The run.</param>
/// <param name="NodeId">The graph node.</param>
/// <param name="ProjectId">The run's own project (null for a project-less or unknown run).</param>
/// <param name="ReasonCode">The D4 code; null when the read succeeded.</param>
/// <param name="DurationMs">Elapsed milliseconds.</param>
/// <param name="ArtifactId">The requested artifact id when it parsed.</param>
/// <param name="SourceKind">Run or EmailAttachment; null on FILE_NOT_FOUND.</param>
/// <param name="IntakeMessageId">The intake message of an email attachment; null otherwise and on FILE_NOT_FOUND.</param>
/// <param name="Format">csv or xlsx when known; null otherwise.</param>
/// <param name="SizeBytes">The file size from the artifact row; null on FILE_NOT_FOUND.</param>
/// <param name="RowCount">Rows in the output (success only).</param>
/// <param name="ColumnCount">Columns in the output (success only).</param>
/// <param name="SkippedCount">Rows skipped (success only).</param>
/// <param name="Truncated">True when the table was cut at MaxRows (success only).</param>
public sealed record TableReadAuditRecord(
    Guid TenantId, Guid RunId, string NodeId, Guid? ProjectId, string? ReasonCode, int DurationMs, Guid? ArtifactId,
    string? SourceKind = null, Guid? IntakeMessageId = null, string? Format = null, long? SizeBytes = null,
    int? RowCount = null, int? ColumnCount = null, int? SkippedCount = null, bool? Truncated = null)
{
    /// <summary>The outcome the code maps to: Granted without a code, Denied for FILE_NOT_FOUND, FILE_UNSAFE, FILE_MACROS and FILE_ENCRYPTED, Error for every other code.</summary>
    public AuditOutcome Outcome => ReasonCode is null
        ? AuditOutcome.Granted
        : ReasonCode is TableReadCodes.FileNotFound or TableReadCodes.FileUnsafe or TableReadCodes.FileMacros or TableReadCodes.FileEncrypted
            ? AuditOutcome.Denied
            : AuditOutcome.Error;
}

/// <summary>Records table reads in the platform audit.</summary>
public interface ITableReadAudit
{
    /// <summary>Records one read.</summary>
    /// <param name="record">The facts.</param>
    /// <param name="required">True: a failed write throws so the caller can withhold the rows. False: a failed write is logged and swallowed.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>A task that completes when the record is written.</returns>
    Task RecordAsync(TableReadAuditRecord record, bool required, CancellationToken cancellationToken);
}

/// <summary>The fail-closed audit of a host that composed no platform audit: a required write throws, so no rows are ever returned without a record.</summary>
public sealed class UnavailableTableReadAudit : ITableReadAudit
{
    /// <inheritdoc/>
    /// <remarks>Steps: a required write throws InvalidOperationException (the executor then returns FILE_UNAVAILABLE and no rows); an optional write is dropped.</remarks>
    public Task RecordAsync(TableReadAuditRecord record, bool required, CancellationToken cancellationToken) =>
        required ? throw new InvalidOperationException("No platform audit is configured for table reads.") : Task.CompletedTask;
}

/// <summary>Writes table read events through the shared audit writer.</summary>
public sealed class TableReadAudit : ITableReadAudit
{
    private readonly IAuditWriter _writer;
    private readonly AuditCallerContextBuilder _contexts;
    private readonly string _clientId;
    private readonly ILogger<TableReadAudit> _logger;

    /// <summary>Creates the writer.</summary>
    /// <param name="writer">The shared audit writer.</param>
    /// <param name="contexts">Builds the explicit caller context (no HTTP request exists in the worker).</param>
    /// <param name="serviceAuth">The Runner's service-auth settings (the registered client id).</param>
    /// <param name="logger">Logs a failed best-effort write (event type and exception type only).</param>
    public TableReadAudit(IAuditWriter writer, AuditCallerContextBuilder contexts, IOptions<ServiceAuthOptions> serviceAuth, ILogger<TableReadAudit> logger)
    {
        _writer = writer;
        _contexts = contexts;
        _clientId = serviceAuth.Value.ClientId;
        _logger = logger;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Build the explicit caller context: the Runner's service client for the run's tenant, correlated by the run id.
    /// 2. Build the attributes from the record, skipping every value that is null (a not-found record then carries only the requested artifact id).
    /// 3. Append. A failure throws when required, otherwise it is logged by exception type and swallowed.
    /// </remarks>
    public async Task RecordAsync(TableReadAuditRecord record, bool required, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(record);
        var attributes = new Dictionary<string, object?>();
        Put(attributes, "artifactId", record.ArtifactId);
        Put(attributes, "sourceKind", record.SourceKind);
        Put(attributes, "intakeMessageId", record.IntakeMessageId);
        Put(attributes, "format", record.Format);
        Put(attributes, "sizeBytes", record.SizeBytes is { } size ? (int)Math.Min(size, int.MaxValue) : null);
        Put(attributes, "rowCount", record.RowCount);
        Put(attributes, "columnCount", record.ColumnCount);
        Put(attributes, "skippedCount", record.SkippedCount);
        Put(attributes, "truncated", record.Truncated);

        var auditEvent = new AuditEvent
        {
            Category = TableReadAuditEventTypes.Category,
            EventType = TableReadAuditEventTypes.TableRead,
            Outcome = record.Outcome,
            ReasonCode = record.ReasonCode,
            TenantId = record.TenantId,
            ProjectId = record.ProjectId,
            RunId = record.RunId,
            NodeId = record.NodeId,
            DurationMs = record.DurationMs,
            Caller = _contexts.ForService(_clientId, record.TenantId, record.RunId.ToString("D")),
            Attributes = attributes,
        };
        try
        {
            await _writer.AppendAsync(auditEvent, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (!required && ex is not OperationCanceledException)
        {
            _logger.LogError("The table read audit event could not be written ({FailureType}); the result stands.", ex.GetType().Name);
        }
    }

    /// <summary>Adds an attribute when the value is not null.</summary>
    /// <param name="attributes">The attribute bag.</param>
    /// <param name="name">The attribute name.</param>
    /// <param name="value">The value.</param>
    private static void Put(Dictionary<string, object?> attributes, string name, object? value)
    {
        if (value is not null)
        {
            attributes[name] = value;
        }
    }
}
