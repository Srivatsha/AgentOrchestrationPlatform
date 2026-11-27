// File: ReadTableNodeExecutor.cs
// build-tabular-file-reading T2. The "file.read_table" node type ("Read table"): a CSV or .xlsx file held in the artifact store (an artifact the run itself wrote, such as a browser download,
// or an email attachment the run may read) becomes rows a For Each step can loop over. Read-only: it writes no file and no artifact. It runs entirely inside the node activity (the
// orchestrator only resolves the one bindable property, ArtifactId), so no orchestration step changed and no orchestration version bump is needed (TF-C20).
//
// FLOW: strict options -> the ONE scoping rule (RunArtifactScope, shared with read_document; TF-C01) -> type and size gate from the artifact row, before any byte (TF-C02) -> concurrency gate
// (at most 2 reads per Runner process, 60 s wait outside the parse deadline; TF-C14) -> ReadPlaintextAsync -> the pure parser (ITabularFileReader) under this executor's OWN 30 s deadline
// (NodeExecutionActivity passes CancellationToken.None, SE-T14) -> audit Granted (REQUIRED, written before the result is returned; a failed write is FILE_UNAVAILABLE and no rows; TF-C19)
// -> NodeResult.Succeeded with the shaped output (at most 256 KiB, `untrusted: true`).
//
// FAILURES carry a stable code and fixed text: NodeResult.Failed(node, category, "<CODE>: <text>", {"errorCode","row","column"}) like tool.run's Refusal. Categories: FILE_UNAVAILABLE is the only
// Transient code; TABLE_READ_TIMEOUT is a ToolFailure; every other code is Validation. Nothing is ever retried by this node's descriptor (it offers no retry keys); the generic retry handling is untouched.
// An artifact store failure that is not "unavailable" (integrity, key missing) is FILE_UNAVAILABLE as a ToolFailure (a retry of the same file will not help).
// Every unreachable artifact (foreign tenant, other run, other project, expired, Pending, deleted, random id, a zip trace, an unparseable id) is the IDENTICAL FILE_NOT_FOUND; its audit record
// carries only the requested artifact id (SE-T19).
//
// LOGS (NLog behind ILogger): ids, counts, codes, durations and exception type names only; never a cell value, header, sheet name, file name, or the failure message text (which can hold a
// sheet or column name). The property bag is never logged. No secret exists on this path.

namespace AgentPlatform.AgentRunner.Infrastructure.NodeExecutors;

using System.Diagnostics;
using System.Text.Json.Nodes;
using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentRunner.Application.Models;
using AgentPlatform.AgentRunner.Domain.Enums;
using AgentPlatform.AgentRunner.Infrastructure.AgentInvoke;
using AgentPlatform.AgentRunner.Infrastructure.ExternalServices;
using AgentPlatform.AgentRunner.Infrastructure.Options;
using AgentPlatform.Artifacts.Application.Interfaces;
using AgentPlatform.Artifacts.Domain;
using AgentPlatform.TabularFiles.Application;
using AgentPlatform.TabularFiles.Domain;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

/// <summary>Executor for a <c>"file.read_table"</c> node: reads a CSV or xlsx artifact of the run into rows.</summary>
public sealed class ReadTableNodeExecutor : INodeExecutor
{
    /// <summary>The node type this executor handles.</summary>
    public const string NodeType = "file.read_table";

    /// <summary>Code: the node's table options are not valid (a plain message names each problem).</summary>
    public const string OptionsInvalidCode = "TABLE_OPTIONS_INVALID";

    private readonly RunArtifactScope _scope;
    private readonly IArtifactContentReader _artifacts;
    private readonly ITabularFileReader _reader;
    private readonly TableReadGate _gate;
    private readonly ITableReadAudit _audit;
    private readonly TabularFileReadingOptions _options;
    private readonly ILogger<ReadTableNodeExecutor> _logger;

    /// <summary>Creates the executor.</summary>
    /// <param name="scope">The shared artifact scoping rule.</param>
    /// <param name="artifacts">Reads and decrypts the artifact (the only source of file bytes).</param>
    /// <param name="reader">The pure CSV and xlsx reader.</param>
    /// <param name="gate">The process-wide concurrency gate.</param>
    /// <param name="audit">The audit of the read (Granted required).</param>
    /// <param name="options">The table reading options (lower-only).</param>
    /// <param name="logger">Logger (ids, counts and codes only).</param>
    public ReadTableNodeExecutor(
        RunArtifactScope scope, IArtifactContentReader artifacts, ITabularFileReader reader, TableReadGate gate, ITableReadAudit audit,
        IOptions<TabularFileReadingOptions> options, ILogger<ReadTableNodeExecutor> logger)
    {
        _scope = scope;
        _artifacts = artifacts;
        _reader = reader;
        _gate = gate;
        _audit = audit;
        _options = options.Value;
        _logger = logger;
    }

    /// <inheritdoc/>
    public bool CanHandle(string nodeType) => string.Equals(nodeType, NodeType, StringComparison.Ordinal);

    /// <summary>What is known about one read, for the failure and audit paths.</summary>
    private sealed class ReadState
    {
        public required NodeContext Context { get; init; }
        public required Stopwatch Clock { get; init; }
        public Guid? ArtifactId { get; init; }
        public Guid? ProjectId { get; set; }
        public ArtifactMetadata? Metadata { get; set; }
    }

    /// <summary>Reads the table for this node.</summary>
    /// <param name="context">The node's context; its TenantId and RunId are the only identities used.</param>
    /// <param name="cancellationToken">Cancellation of the caller (the activity passes None; this executor owns its own deadline).</param>
    /// <returns>The node result: the shaped output on success, a coded failure otherwise.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Parse ArtifactId strictly (anything else is the same FILE_NOT_FOUND) and the table options (a bad option is Validation, nothing read).
    /// 2. Apply the shared scoping rule; a store or database failure is FILE_UNAVAILABLE (Transient), never "found"; every unreachable case is FILE_NOT_FOUND.
    /// 3. From the artifact row, before any byte: a type that is not csv, xlsx or octet-stream is FILE_NOT_A_TABLE; a size over 16 MiB is FILE_TOO_LARGE.
    /// 4. Wait for the concurrency gate (up to 60 s); an expired wait is FILE_UNAVAILABLE (Transient). The wait is outside the parse deadline.
    /// 5. Start the executor's own deadline (30 s at most), read the plaintext (NotFound is FILE_NOT_FOUND, an unavailable store FILE_UNAVAILABLE) and parse it.
    /// 6. A parse failure maps by its code (see the file header); a deadline expiry is TABLE_READ_TIMEOUT; an exception is FILE_INVALID (type name logged only).
    /// 7. On success write the Granted audit record (required, before the result); a failed write is FILE_UNAVAILABLE and no rows are returned.
    /// 8. Return the output. Every failure writes a Denied or Error audit record, best effort.
    /// </remarks>
    public async Task<NodeResult> ExecuteAsync(NodeContext context, CancellationToken cancellationToken)
    {
        var clock = Stopwatch.StartNew();
        var options = ReadTableNodeOptions.FromProperties(context.Properties);
        var state = new ReadState { Context = context, Clock = clock, ArtifactId = options.ArtifactId };
        if (options.ArtifactId is not { } artifactId)
        {
            return await FailAsync(state, TableReadCodes.FileNotFound, TableReadCodes.TextFor(TableReadCodes.FileNotFound), null, null, cancellationToken).ConfigureAwait(false);
        }

        if (options.Errors.Count > 0)
        {
            return NodeResult.Failed(context.NodeId, NodeErrorCategory.Validation, $"{OptionsInvalidCode}: {string.Join(" ", options.Errors)}", FailureJson(OptionsInvalidCode, null, null));
        }

        RunArtifactScopeResult scoped;
        try
        {
            scoped = await _scope.ResolveAsync(context.TenantId, context.RunId, artifactId, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // SE-T18: a SQL failure or timeout while scoping is never "found" and never "not found": the step is unavailable and nothing is read.
            _logger.LogWarning("Node {NodeId}: file.read_table could not scope artifact {ArtifactId} ({FailureType}).", context.NodeId, artifactId, ex.GetType().Name);
            return await FailAsync(state, TableReadCodes.FileUnavailable, TableReadCodes.TextFor(TableReadCodes.FileUnavailable), null, null, cancellationToken).ConfigureAwait(false);
        }

        state.ProjectId = scoped.RunProjectId;
        if (scoped.Metadata is not { } metadata)
        {
            return await FailAsync(state, TableReadCodes.FileNotFound, TableReadCodes.TextFor(TableReadCodes.FileNotFound), null, null, cancellationToken).ConfigureAwait(false);
        }

        state.Metadata = metadata;
        if (metadata.ContentType is not (ArtifactContentTypes.Csv or ArtifactContentTypes.Xlsx or ArtifactContentTypes.OctetStream))
        {
            return await FailAsync(state, TableReadCodes.FileNotATable, TableReadCodes.TextFor(TableReadCodes.FileNotATable), null, null, cancellationToken).ConfigureAwait(false);
        }

        if (metadata.SizeBytes > TableReadLimits.MaxFileBytes)
        {
            return await FailAsync(state, TableReadCodes.FileTooLarge, TableReadCodes.TooLarge(metadata.SizeBytes).Message, null, null, cancellationToken).ConfigureAwait(false);
        }

        bool acquired;
        try
        {
            acquired = await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
            acquired = false;
        }

        if (!acquired)
        {
            _logger.LogWarning("Node {NodeId}: file.read_table waited too long for a free read slot.", context.NodeId);
            return await FailAsync(state, TableReadCodes.FileUnavailable, TableReadCodes.TextFor(TableReadCodes.FileUnavailable), null, null, cancellationToken).ConfigureAwait(false);
        }

        try
        {
            return await ReadUnderGateAsync(state, metadata, options, artifactId, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Reads and parses the file while holding a gate slot, then audits and returns.</summary>
    /// <param name="state">The read's state.</param>
    /// <param name="metadata">The scoped artifact row.</param>
    /// <param name="options">The node options.</param>
    /// <param name="artifactId">The artifact id (logging only).</param>
    /// <param name="cancellationToken">Cancellation of the caller.</param>
    /// <returns>The node result.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Create the deadline token (linked to the caller's, at most 30 s).
    /// 2. Read the plaintext; map store failures; a deadline expiry here is the store being too slow (FILE_UNAVAILABLE).
    /// 3. Parse on a worker thread with the deadline token; map exceptions defensively (the reader does not throw for file content).
    /// 4. Map a failed outcome; check the output against the (lowered) cap; audit Granted (required) and return the output.
    /// </remarks>
    private async Task<NodeResult> ReadUnderGateAsync(ReadState state, ArtifactMetadata metadata, ReadTableNodeOptions options, Guid artifactId, CancellationToken cancellationToken)
    {
        var context = state.Context;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(_options.EffectiveDeadline());

        byte[] plaintext;
        try
        {
            plaintext = await _artifacts.ReadPlaintextAsync(metadata, deadline.Token).ConfigureAwait(false);
        }
        catch (ArtifactException ex)
        {
            _logger.LogWarning("Node {NodeId}: file.read_table artifact {ArtifactId} could not be read: {Code}.", context.NodeId, artifactId, ex.Code);
            if (ex.Code == ArtifactErrorCodes.NotFound)
            {
                return await FailAsync(state, TableReadCodes.FileNotFound, TableReadCodes.TextFor(TableReadCodes.FileNotFound), null, null, cancellationToken).ConfigureAwait(false);
            }

            return await FailAsync(
                state, TableReadCodes.FileUnavailable, TableReadCodes.TextFor(TableReadCodes.FileUnavailable), null, null, cancellationToken,
                ex.Code == ArtifactErrorCodes.Unavailable ? NodeErrorCategory.Transient : NodeErrorCategory.ToolFailure).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || (deadline.IsCancellationRequested && !cancellationToken.IsCancellationRequested))
        {
            _logger.LogWarning("Node {NodeId}: file.read_table artifact {ArtifactId} could not be read ({FailureType}).", context.NodeId, artifactId, ex.GetType().Name);
            return await FailAsync(state, TableReadCodes.FileUnavailable, TableReadCodes.TextFor(TableReadCodes.FileUnavailable), null, null, cancellationToken).ConfigureAwait(false);
        }

        TabularReadOutcome outcome;
        try
        {
            var table = options.Table;
            var contentType = metadata.ContentType;
            outcome = await Task.Run(() => _reader.Read(plaintext, contentType, table, deadline.Token), CancellationToken.None).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            return await FailAsync(state, TableReadCodes.TableReadTimeout, TableReadCodes.TextFor(TableReadCodes.TableReadTimeout), null, null, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The reader never throws for file content; this is the last guard (TF-C24). The type name only is logged, never the message.
            _logger.LogWarning("Node {NodeId}: file.read_table artifact {ArtifactId} raised {FailureType}.", context.NodeId, artifactId, ex.GetType().Name);
            return await FailAsync(state, TableReadCodes.FileInvalid, TableReadCodes.TextFor(TableReadCodes.FileInvalid), null, null, cancellationToken).ConfigureAwait(false);
        }

        if (!outcome.Succeeded || outcome.Failure is not null || outcome.OutputJson is null || outcome.Facts is null)
        {
            var failure = outcome.Failure ?? new TableFailure(TableReadCodes.FileInvalid, TableReadCodes.TextFor(TableReadCodes.FileInvalid), null, null);
            if (outcome.UnexpectedExceptionType is { } typeName)
            {
                _logger.LogWarning("Node {NodeId}: file.read_table artifact {ArtifactId} hit an unexpected {FailureType}.", context.NodeId, artifactId, typeName);
            }

            return await FailAsync(state, failure.Code, failure.Message, failure.Row, failure.Column, cancellationToken).ConfigureAwait(false);
        }

        if (outcome.OutputBytes > _options.EffectiveMaxOutputBytes())
        {
            return await FailAsync(state, TableReadCodes.TableTooLarge, TableReadCodes.TextFor(TableReadCodes.TableTooLarge), null, null, cancellationToken).ConfigureAwait(false);
        }

        var facts = outcome.Facts;
        try
        {
            await _audit.RecordAsync(BuildRecord(state, null, facts), required: true, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // SE-T19: Granted is required and written before the result; no record means no rows (fail closed).
            _logger.LogError("Node {NodeId}: file.read_table could not write its audit record ({FailureType}); no rows are returned.", context.NodeId, ex.GetType().Name);
            return NodeResult.Failed(
                context.NodeId, NodeErrorCategory.Transient, $"{TableReadCodes.FileUnavailable}: {TableReadCodes.TextFor(TableReadCodes.FileUnavailable)}", FailureJson(TableReadCodes.FileUnavailable, null, null));
        }

        _logger.LogInformation(
            "Node {NodeId}: file.read_table read artifact {ArtifactId}: format {Format}, {RowCount} row(s), {ColumnCount} column(s), {SkippedCount} skipped, truncated={Truncated}, {OutputBytes} output byte(s), {ElapsedMs} ms.",
            context.NodeId, artifactId, facts.Format, facts.RowCount, facts.ColumnCount, facts.SkippedCount, facts.Truncated, outcome.OutputBytes, state.Clock.ElapsedMilliseconds);
        return NodeResult.Succeeded(
            context.NodeId, outcome.OutputJson, $"Read {facts.RowCount} row(s) and {facts.ColumnCount} column(s) from a {facts.Format} file{(facts.Truncated ? ", truncated" : string.Empty)}.");
    }

    /// <summary>Builds a coded failure result and writes its audit record (best effort).</summary>
    /// <param name="state">The read's state.</param>
    /// <param name="code">The stable code.</param>
    /// <param name="message">The fixed text (may hold a sanitised sheet or column name; never logged).</param>
    /// <param name="row">The source row, if any.</param>
    /// <param name="column">The column, if any.</param>
    /// <param name="cancellationToken">Cancellation of the caller.</param>
    /// <param name="categoryOverride">A category that replaces the one the code maps to.</param>
    /// <returns>The failed node result.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Log the code and duration only.
    /// 2. Write the Denied or Error audit record, best effort (a failed write is logged by type and the refusal is returned unchanged).
    /// 3. Return NodeResult.Failed with "CODE: text" and the {errorCode,row,column} output.
    /// </remarks>
    private async Task<NodeResult> FailAsync(ReadState state, string code, string message, int? row, int? column, CancellationToken cancellationToken, NodeErrorCategory? categoryOverride = null)
    {
        var context = state.Context;
        _logger.LogWarning("Node {NodeId}: file.read_table failed with {Code} after {ElapsedMs} ms.", context.NodeId, code, state.Clock.ElapsedMilliseconds);
        try
        {
            await _audit.RecordAsync(BuildRecord(state, code, null), required: false, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError("Node {NodeId}: file.read_table could not write its audit record ({FailureType}); the refusal stands.", context.NodeId, ex.GetType().Name);
        }

        return NodeResult.Failed(context.NodeId, categoryOverride ?? CategoryFor(code), $"{code}: {message}", FailureJson(code, row, column));
    }

    /// <summary>Maps a code to its failure category.</summary>
    /// <param name="code">The stable code.</param>
    /// <returns>Transient for FILE_UNAVAILABLE, ToolFailure for TABLE_READ_TIMEOUT, Validation for everything else.</returns>
    public static NodeErrorCategory CategoryFor(string code) => code switch
    {
        TableReadCodes.FileUnavailable => NodeErrorCategory.Transient,
        TableReadCodes.TableReadTimeout => NodeErrorCategory.ToolFailure,
        _ => NodeErrorCategory.Validation
    };

    /// <summary>Builds the audit record of a read.</summary>
    /// <param name="state">The read's state.</param>
    /// <param name="reasonCode">The failure code, or null for a success.</param>
    /// <param name="facts">The success facts, or null for a failure.</param>
    /// <returns>The record; a FILE_NOT_FOUND record carries only the requested artifact id (SE-T19).</returns>
    private static TableReadAuditRecord BuildRecord(ReadState state, string? reasonCode, TabularReadFacts? facts)
    {
        var context = state.Context;
        var duration = (int)Math.Min(state.Clock.ElapsedMilliseconds, int.MaxValue);
        if (reasonCode == TableReadCodes.FileNotFound || state.Metadata is not { } metadata)
        {
            return new TableReadAuditRecord(context.TenantId, context.RunId, context.NodeId, state.ProjectId, reasonCode, duration, state.ArtifactId);
        }

        return new TableReadAuditRecord(
            context.TenantId, context.RunId, context.NodeId, state.ProjectId, reasonCode, duration, state.ArtifactId,
            metadata.IntakeMessageId is null ? "Run" : "EmailAttachment", metadata.IntakeMessageId, facts?.Format, metadata.SizeBytes,
            facts?.RowCount, facts?.ColumnCount, facts?.SkippedCount, facts?.Truncated);
    }

    /// <summary>Builds the failure output {errorCode, row?, column?}.</summary>
    /// <param name="code">The stable code.</param>
    /// <param name="row">The source row, if any.</param>
    /// <param name="column">The column, if any.</param>
    /// <returns>The JSON text.</returns>
    private static string FailureJson(string code, int? row, int? column)
    {
        var json = new JsonObject { ["errorCode"] = code };
        if (row is { } r)
        {
            json["row"] = r;
        }

        if (column is { } c)
        {
            json["column"] = c;
        }

        return json.ToJsonString();
    }
}
