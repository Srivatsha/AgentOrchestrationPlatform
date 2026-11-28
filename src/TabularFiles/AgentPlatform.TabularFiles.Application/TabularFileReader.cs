// File: TabularFileReader.cs
// Component: TabularFiles.Application (build-tabular-file-reading, slice T1).
// Purpose: the implementation of ITabularFileReader: one guarded call over the Domain reader (TF-C24), then the JSON shaping with the output cap.
// Exception mapping (SE-T16): TableReadException keeps its code; OperationCanceledException (the caller's deadline) is TABLE_READ_TIMEOUT; every other
// non-fatal exception caused by file content is FILE_INVALID with a fixed text, its type name exposed for logging and its message NEVER used anywhere.
// Rules: out-of-memory is not caught; the activity never throws because of file content.
using AgentPlatform.TabularFiles.Domain;

namespace AgentPlatform.TabularFiles.Application;

/// <summary>The reader that T2 and T3b call.</summary>
public sealed class TabularFileReader : ITabularFileReader
{
    private readonly int _outputCap;
    private readonly Func<ReadOnlyMemory<byte>, string?, TableReadOptions, CancellationToken, TableReadResult> _read;

    /// <summary>Creates the reader with the platform output cap (256 KiB).</summary>
    public TabularFileReader() : this(TableReadLimits.MaxOutputBytes) { }

    /// <summary>Creates the reader with a configured output cap (may only lower the platform cap, minimum 1).</summary>
    /// <param name="outputCapBytes">The configured cap.</param>
    public TabularFileReader(int outputCapBytes) : this(outputCapBytes, TabularTableReader.Read) { }

    /// <summary>Creates the reader with an injectable Domain read (tests inject faults to prove TF-C24).</summary>
    /// <param name="outputCapBytes">The configured cap.</param>
    /// <param name="read">The Domain read function.</param>
    internal TabularFileReader(int outputCapBytes, Func<ReadOnlyMemory<byte>, string?, TableReadOptions, CancellationToken, TableReadResult> read)
    {
        _outputCap = TableReadLimits.ClampLower(outputCapBytes, TableReadLimits.MaxOutputBytes);
        _read = read;
    }

    /// <inheritdoc />
    public TabularReadOutcome Read(ReadOnlyMemory<byte> content, string? storedContentType, TableReadOptions options, CancellationToken ct)
    {
        var problems = options.Validate();
        if (problems.Count > 0) throw new ArgumentException("Invalid table read options: " + string.Join(" ", problems), nameof(options));
        try
        {
            TableReadResult result = _read(content, storedContentType, options, ct);
            if (!result.Succeeded) return TabularReadOutcome.Fail(result.Failure!);
            string json = TableJsonShaper.Shape(result, _outputCap, out int bytes);
            var facts = new TabularReadFacts(result.File!.Format, result.File.SizeBytes, result.Rows.Count, result.Columns.Count, result.SkippedCount, result.Truncated);
            return TabularReadOutcome.Ok(json, bytes, facts);
        }
        catch (TableReadException ex)
        {
            return TabularReadOutcome.Fail(ex.ToFailure());
        }
        catch (OperationCanceledException)
        {
            return TabularReadOutcome.Fail(TableReadCodes.Fail(TableReadCodes.TableReadTimeout).ToFailure());
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return TabularReadOutcome.Fail(TableReadCodes.Invalid("the file could not be processed").ToFailure(), ex.GetType().Name);
        }
    }
}
