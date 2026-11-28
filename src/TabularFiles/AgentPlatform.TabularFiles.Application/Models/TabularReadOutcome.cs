// File: TabularReadOutcome.cs
// Component: TabularFiles.Application (build-tabular-file-reading, slice T1).
// Purpose: what ITabularFileReader returns: the shaped output JSON with the facts for the audit record (format, sizeBytes, rowCount, columnCount,
// skippedCount, truncated), or a coded failure. Facts never hold a file name, sheet name, header or value (TF-C19).
using AgentPlatform.TabularFiles.Domain;

namespace AgentPlatform.TabularFiles.Application;

/// <summary>The facts of a successful read, for the audit record and the logs (counts only).</summary>
/// <param name="Format">csv or xlsx.</param>
/// <param name="SizeBytes">The file size.</param>
/// <param name="RowCount">Rows in the output.</param>
/// <param name="ColumnCount">Columns in the output.</param>
/// <param name="SkippedCount">Rows skipped.</param>
/// <param name="Truncated">True when the table was cut at MaxRows.</param>
public sealed record TabularReadFacts(string Format, long SizeBytes, int RowCount, int ColumnCount, int SkippedCount, bool Truncated);

/// <summary>The outcome of one read.</summary>
public sealed class TabularReadOutcome
{
    /// <summary>True when a table was read and shaped.</summary>
    public bool Succeeded => Failure is null;

    /// <summary>The D1 output JSON (null on failure).</summary>
    public string? OutputJson { get; private init; }

    /// <summary>The UTF-8 size of <see cref="OutputJson"/> (at most 256 KiB).</summary>
    public int OutputBytes { get; private init; }

    /// <summary>The audit facts (null on failure).</summary>
    public TabularReadFacts? Facts { get; private init; }

    /// <summary>The failure (null on success).</summary>
    public TableFailure? Failure { get; private init; }

    /// <summary>When an unexpected exception was mapped to FILE_INVALID, its type name (never its text), so the host can log it.</summary>
    public string? UnexpectedExceptionType { get; private init; }

    /// <summary>Builds a success outcome.</summary>
    /// <param name="json">The output JSON.</param>
    /// <param name="bytes">Its UTF-8 size.</param>
    /// <param name="facts">The facts.</param>
    /// <returns>The outcome.</returns>
    public static TabularReadOutcome Ok(string json, int bytes, TabularReadFacts facts) => new() { OutputJson = json, OutputBytes = bytes, Facts = facts };

    /// <summary>Builds a failure outcome.</summary>
    /// <param name="failure">The failure.</param>
    /// <param name="unexpectedExceptionType">The type name of an unexpected exception, if any.</param>
    /// <returns>The outcome.</returns>
    public static TabularReadOutcome Fail(TableFailure failure, string? unexpectedExceptionType = null) =>
        new() { Failure = failure, UnexpectedExceptionType = unexpectedExceptionType };
}
