// File: ITabularFileReader.cs
// Component: TabularFiles.Application (build-tabular-file-reading, slice T1).
// Purpose: the one port T2 (the Runner's ReadTableNodeExecutor) and T3b (the Studio preview route) call to read a table.
// API for T2:
//   1. Build options: TableReadOptionsParser.Parse(propertyBag) (Domain) returns TableReadOptions plus plain Validation messages; fail the node with those
//      messages when IsValid is false. Properties are the node's: Format, Sheet, HeaderRow, Delimiter, Encoding, ColumnTypes, DecimalSeparator, DateFormat,
//      Columns, MaxRows, IfMoreRows, OnBadRow, SkipEmptyRows (ArtifactId stays with the executor).
//   2. Read: ITabularFileReader.Read(content, storedContentType, options, ct) never throws for file content: it returns a TabularReadOutcome with either
//      the shaped output JSON (brief D1 shape, at most 256 KiB, `untrusted: true`) and the audit facts, or a failure {Code, Message, Row?, Column?}.
//      The executor owns the 30 second CancellationTokenSource and the concurrency gate (SE-T14); a cancelled token is TABLE_READ_TIMEOUT.
//   3. Map failures: FILE_UNAVAILABLE is the only Transient code (the executor raises it for store, scoping or audit outages, never this reader);
//      every code of TableReadCodes is Validation or ToolFailure. Never log Failure.Message when it can hold a sheet or column name; log the Code.
// Rules: the Application layer has no logging; an unexpected exception type name is exposed (UnexpectedExceptionType) so the host can log it, never its text.
using AgentPlatform.TabularFiles.Domain;

namespace AgentPlatform.TabularFiles.Application;

/// <summary>Reads a CSV or xlsx file held in memory into the shaped step output.</summary>
public interface ITabularFileReader
{
    /// <summary>
    /// Reads a table.
    /// Steps: 1) validate the options (an invalid option set is a programming error and throws ArgumentException); 2) parse inside one guarded call;
    /// 3) shape the table into the D1 output JSON with the incremental size cap; 4) return the outcome.
    /// </summary>
    /// <param name="content">The plaintext file bytes (at most 16 MiB; held once, never copied).</param>
    /// <param name="storedContentType">The artifact's stored content type, or null.</param>
    /// <param name="options">The options (from TableReadOptionsParser or constructed directly).</param>
    /// <param name="ct">The deadline token owned by the caller.</param>
    /// <returns>The outcome: output JSON and facts, or a coded failure.</returns>
    TabularReadOutcome Read(ReadOnlyMemory<byte> content, string? storedContentType, TableReadOptions options, CancellationToken ct);
}
