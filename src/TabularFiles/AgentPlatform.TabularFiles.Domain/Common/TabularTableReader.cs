// File: TabularTableReader.cs
// Component: TabularFiles.Domain (build-tabular-file-reading, slice T1).
// Purpose: the Domain entry point of one read: size gate, stored-type gate, format sniffing (TF-C02, TF-C03), CSV or xlsx source, assembly. Pure: bytes in,
// a TableReadResult out; the deadline is the caller's token. Callers normally use ITabularFileReader (Application), which adds exception mapping (TF-C24)
// and JSON shaping with the 256 KiB cap; this class is public so the Domain can be tested and reused on its own.
// Rules: a coded failure is returned, never thrown; other exceptions (cancellation, unexpected ones) propagate to the guarded caller.
using System.IO.Compression;
using System.Xml;

namespace AgentPlatform.TabularFiles.Domain;

/// <summary>Reads CSV and xlsx bytes into a table.</summary>
public static class TabularTableReader
{
    /// <summary>The stored content type of an xlsx artifact.</summary>
    public const string XlsxContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

    /// <summary>
    /// Reads a table from bytes.
    /// Steps: 1) a file over 16 MiB is FILE_TOO_LARGE (before anything is parsed); 2) a stored zip type is FILE_NOT_FOUND (a Playwright trace is never
    /// read) and pdf, image or json types are FILE_NOT_A_TABLE; 3) sniff the bytes: old .xls, password-protected, PDF/image and empty zips are refused with
    /// their own codes; 4) a stored text/csv or xlsx type that disagrees with the sniff, or a declared Format that disagrees, is FILE_INVALID; 5) open the
    /// CSV or xlsx source and assemble the table; 6) a TableReadException becomes a failure result.
    /// </summary>
    /// <param name="content">The file bytes (held once, never copied).</param>
    /// <param name="storedContentType">The artifact's stored content type, or null.</param>
    /// <param name="options">The validated options.</param>
    /// <param name="ct">The caller's deadline token.</param>
    /// <returns>The table, or a coded failure.</returns>
    public static TableReadResult Read(ReadOnlyMemory<byte> content, string? storedContentType, TableReadOptions options, CancellationToken ct)
    {
        try
        {
            ct.ThrowIfCancellationRequested();
            if (content.Length > TableReadLimits.MaxFileBytes) throw TableReadCodes.TooLarge(content.Length);

            string? stored = storedContentType?.Split(';')[0].Trim().ToLowerInvariant();
            if (stored == "application/zip") throw TableReadCodes.Fail(TableReadCodes.FileNotFound);
            if (stored is "application/pdf" or "image/png" or "image/jpeg" or "image/tiff" or "image/gif" or "application/json")
                throw TableReadCodes.Fail(TableReadCodes.FileNotATable);

            switch (TabularFormatSniffer.Sniff(content.Span))
            {
                case SniffedKind.LegacyXls: throw TableReadCodes.Fail(TableReadCodes.FileLegacyXls);
                case SniffedKind.EncryptedOle2: throw TableReadCodes.Fail(TableReadCodes.FileEncrypted);
                case SniffedKind.NotATable: throw TableReadCodes.Fail(TableReadCodes.FileNotATable);
                case SniffedKind.EmptyZip: throw TableReadCodes.Invalid("the zip archive is empty");
            }
            bool isXlsx = TabularFormatSniffer.Sniff(content.Span) == SniffedKind.Xlsx;
            if ((stored == "text/csv" && isXlsx) || (stored == XlsxContentType && !isXlsx))
                throw TableReadCodes.Invalid("the file does not match its stored type");
            if ((options.Format == TableFormat.Csv && isXlsx) || (options.Format == TableFormat.Xlsx && !isXlsx))
                throw TableReadCodes.Invalid("the file is not in the format chosen in the step");

            IRawTableSource source = isXlsx ? XlsxTableSource.Open(content, options, ct) : CsvTableSource.Open(content, options, ct);
            return TableAssembler.Assemble(source, options);
        }
        catch (TableReadException ex)
        {
            return TableReadResult.Fail(ex.ToFailure());
        }
        catch (XmlException)
        {
            return TableReadResult.Fail(TableReadCodes.Invalid("a part of the file is not valid XML").ToFailure());
        }
        catch (InvalidDataException)
        {
            return TableReadResult.Fail(TableReadCodes.Invalid("a part of the zip is damaged").ToFailure());
        }
    }
}
