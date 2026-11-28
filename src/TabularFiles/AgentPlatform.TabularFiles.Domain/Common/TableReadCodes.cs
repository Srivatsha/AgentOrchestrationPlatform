// File: TableReadCodes.cs
// Component: TabularFiles.Domain (build-tabular-file-reading, slice T1).
// Purpose: the stable error codes of brief D4 with their fixed wording, plus TableReadException (the one internal exception that carries a code).
// Rules: texts are fixed; the only file-derived parts are sheet names, column names and the 40-character excerpt, and those pass TableTextSanitizer
// first (TF-C17). A message never holds a file name, path, artifact key or library exception text.
using System.Globalization;
using System.Text;

namespace AgentPlatform.TabularFiles.Domain;

/// <summary>The internal exception that aborts a read with a coded failure. Its message is always one of the fixed texts below.</summary>
public sealed class TableReadException : Exception
{
    /// <summary>The stable code.</summary>
    public string Code { get; }
    /// <summary>The source row, if the failure is about a row.</summary>
    public int? Row { get; }
    /// <summary>The 1-based column, if the failure is about a column.</summary>
    public int? Column { get; }

    /// <summary>Creates the exception.</summary>
    /// <param name="code">The code.</param>
    /// <param name="message">The fixed text.</param>
    /// <param name="row">The row.</param>
    /// <param name="column">The column.</param>
    public TableReadException(string code, string message, int? row = null, int? column = null) : base(message)
    {
        Code = code; Row = row; Column = column;
    }

    /// <summary>Converts to the result form.</summary>
    /// <returns>The failure record.</returns>
    public TableFailure ToFailure() => new(Code, Message, Row, Column);
}

/// <summary>Codes and fixed texts (brief D4).</summary>
public static class TableReadCodes
{
    /// <summary>No readable file with this id.</summary>
    public const string FileNotFound = "FILE_NOT_FOUND";
    /// <summary>Not a CSV or Excel file.</summary>
    public const string FileNotATable = "FILE_NOT_A_TABLE";
    /// <summary>Over 16 MB.</summary>
    public const string FileTooLarge = "FILE_TOO_LARGE";
    /// <summary>Old .xls.</summary>
    public const string FileLegacyXls = "FILE_LEGACY_XLS";
    /// <summary>Password-protected.</summary>
    public const string FileEncrypted = "FILE_ENCRYPTED";
    /// <summary>Macros.</summary>
    public const string FileMacros = "FILE_MACROS";
    /// <summary>.xlsb.</summary>
    public const string FileBinaryWorkbook = "FILE_BINARY_WORKBOOK";
    /// <summary>Strict Open XML.</summary>
    public const string FileStrictXml = "FILE_STRICT_XML";
    /// <summary>Unsafe structure.</summary>
    public const string FileUnsafe = "FILE_UNSAFE";
    /// <summary>Unreadable.</summary>
    public const string FileInvalid = "FILE_INVALID";
    /// <summary>Not UTF-8 text.</summary>
    public const string FileEncodingUnknown = "FILE_ENCODING_UNKNOWN";
    /// <summary>No such sheet.</summary>
    public const string SheetNotFound = "SHEET_NOT_FOUND";
    /// <summary>The sheet has no rows.</summary>
    public const string SheetEmpty = "SHEET_EMPTY";
    /// <summary>An empty header cell between named ones.</summary>
    public const string HeaderEmpty = "HEADER_EMPTY";
    /// <summary>The header row is missing.</summary>
    public const string HeaderRowMissing = "HEADER_ROW_MISSING";
    /// <summary>More than 200 columns.</summary>
    public const string TableTooManyColumns = "TABLE_TOO_MANY_COLUMNS";
    /// <summary>ColumnTypes or Columns names a column that does not exist.</summary>
    public const string ColumnUnknown = "COLUMN_UNKNOWN";
    /// <summary>More rows than allowed.</summary>
    public const string TableTooManyRows = "TABLE_TOO_MANY_ROWS";
    /// <summary>The output is over 256 KB.</summary>
    public const string TableTooLarge = "TABLE_TOO_LARGE";
    /// <summary>The read exceeded its time budget.</summary>
    public const string TableReadTimeout = "TABLE_READ_TIMEOUT";
    /// <summary>The file cannot be read right now (transient).</summary>
    public const string FileUnavailable = "FILE_UNAVAILABLE";
    /// <summary>A row has more columns than the header.</summary>
    public const string RowColumnCount = "ROW_COLUMN_COUNT";
    /// <summary>A cell is too long.</summary>
    public const string CellTooLong = "CELL_TOO_LONG";
    /// <summary>A value does not fit its type.</summary>
    public const string CellTypeMismatch = "CELL_TYPE_MISMATCH";
    /// <summary>A spreadsheet error value.</summary>
    public const string CellErrorValue = "CELL_ERROR_VALUE";
    /// <summary>A formula without a saved value.</summary>
    public const string CellFormulaNoValue = "CELL_FORMULA_NO_VALUE";
    /// <summary>A date serial that is not valid.</summary>
    public const string CellDateInvalid = "CELL_DATE_INVALID";

    /// <summary>Every code, for the "every code has a fixed text" test and for T2's audit mapping.</summary>
    public static readonly IReadOnlyList<string> All = new[]
    {
        FileNotFound, FileNotATable, FileTooLarge, FileLegacyXls, FileEncrypted, FileMacros, FileBinaryWorkbook, FileStrictXml, FileUnsafe, FileInvalid,
        FileEncodingUnknown, SheetNotFound, SheetEmpty, HeaderEmpty, HeaderRowMissing, TableTooManyColumns, ColumnUnknown, TableTooManyRows, TableTooLarge,
        TableReadTimeout, FileUnavailable, RowColumnCount, CellTooLong, CellTypeMismatch, CellErrorValue, CellFormulaNoValue, CellDateInvalid
    };

    /// <summary>
    /// The fixed text of a code (parameter-free form; parameterised texts show a representative neutral wording).
    /// Steps: 1) switch on the code; 2) unknown codes get a generic text so a caller never shows an empty message.
    /// </summary>
    /// <param name="code">The code.</param>
    /// <returns>The fixed plain text.</returns>
    public static string TextFor(string code) => code switch
    {
        FileNotFound => "No file with this id is available to this run.",
        FileNotATable => "This file is not a CSV or Excel file (it is a PDF/image/JSON result).",
        FileTooLarge => "The file is too large; this step reads files up to 16 MB.",
        FileLegacyXls => "This is an old Excel file (.xls). Save it as .xlsx or CSV and try again.",
        FileEncrypted => "This workbook is password-protected. Remove the password, save it and try again.",
        FileMacros => "This workbook contains macros (.xlsm). Save it as .xlsx (Excel Workbook) without macros.",
        FileBinaryWorkbook => "This is a binary Excel workbook (.xlsb). Save it as .xlsx or CSV.",
        FileStrictXml => "This workbook is saved as Strict Open XML. Save it as a standard Excel Workbook (.xlsx).",
        FileUnsafe => "This file has a structure this step will not open (for example it expands to far more than its size). Save it again from Excel or export it as CSV.",
        FileInvalid => "This file could not be read as CSV/Excel.",
        FileEncodingUnknown => "This file is not UTF-8 text. Choose its encoding in the step (for example windows-1252).",
        SheetNotFound => "There is no such sheet in this file.",
        SheetEmpty => "The sheet has no rows.",
        HeaderEmpty => "A column has no name in the header row. Name it or set Header row to 0.",
        HeaderRowMissing => "The header row is missing.",
        TableTooManyColumns => "The table has more than 200 columns; this step reads at most 200.",
        ColumnUnknown => "A named column does not exist.",
        TableTooManyRows => "The table has more than 500 data rows; this step reads at most 500. Set If more rows to 'Take the first rows', or split the file.",
        TableTooLarge => "The rows are more than 256 KB as data; this step passes at most 256 KB to the next step. Keep fewer columns (Columns) or rows (Max rows).",
        TableReadTimeout => "Reading the file took longer than 30 seconds.",
        FileUnavailable => "The file cannot be read right now.",
        RowColumnCount => "A row has more columns than the header.",
        CellTooLong => "A cell is longer than 32,767 characters.",
        CellTypeMismatch => "A value does not match the column type.",
        CellErrorValue => "A cell holds a spreadsheet error.",
        CellFormulaNoValue => "A cell is a formula with no saved value. Open the file in Excel and save it again.",
        CellDateInvalid => "A cell holds a date that is not valid.",
        _ => "The file could not be read."
    };

    /// <summary>Builds a coded exception with the fixed text of the code.</summary>
    /// <param name="code">The code.</param>
    /// <returns>The exception to throw.</returns>
    public static TableReadException Fail(string code) => new(code, TextFor(code));

    /// <summary>FILE_INVALID with one fixed reason, for example "a quoted value that starts on row 40 never ends".</summary>
    /// <param name="reason">A fixed reason (never file-derived text).</param>
    /// <returns>The exception to throw.</returns>
    public static TableReadException Invalid(string reason) => new(FileInvalid, "This file could not be read as CSV/Excel: " + reason + ".");

    /// <summary>FILE_TOO_LARGE with the size in MB.</summary>
    /// <param name="bytes">The stored size.</param>
    /// <returns>The exception to throw.</returns>
    public static TableReadException TooLarge(long bytes) =>
        new(FileTooLarge, string.Create(CultureInfo.InvariantCulture, $"The file is {bytes / 1048576.0:0.0} MB; this step reads files up to 16 MB."));

    /// <summary>SHEET_NOT_FOUND listing up to 20 sheet names, each cut at 31 characters.</summary>
    /// <param name="requested">The requested sheet name (sanitised here).</param>
    /// <param name="sheets">The workbook's sheet names.</param>
    /// <returns>The exception to throw.</returns>
    public static TableReadException SheetNotFoundFor(string requested, IReadOnlyList<SheetInfo> sheets)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < sheets.Count && i < 20; i++)
        {
            if (i > 0) sb.Append(", ");
            sb.Append(TableTextSanitizer.Clean(sheets[i].Name, 31));
        }
        return new TableReadException(SheetNotFound,
            $"There is no sheet named '{TableTextSanitizer.Clean(requested, 31)}'. Sheets in this file: {sb}.");
    }

    /// <summary>SHEET_EMPTY for a named sheet.</summary>
    /// <param name="sheet">The sheet name (sanitised here).</param>
    /// <returns>The exception to throw.</returns>
    public static TableReadException SheetEmptyFor(string sheet) => new(SheetEmpty, $"Sheet '{TableTextSanitizer.Clean(sheet, 31)}' has no rows.");

    /// <summary>TABLE_TOO_MANY_ROWS with the row limit in use.</summary>
    /// <param name="maxRows">The MaxRows value.</param>
    /// <returns>The exception to throw.</returns>
    public static TableReadException TooManyRows(int maxRows) =>
        new(TableTooManyRows, string.Create(CultureInfo.InvariantCulture,
            $"The table has more than {maxRows} data rows; this step reads at most {maxRows}. Set If more rows to 'Take the first rows', or split the file."));

    /// <summary>COLUMN_UNKNOWN naming the option, the unknown name and the available fields.</summary>
    /// <param name="option">ColumnTypes or Columns.</param>
    /// <param name="name">The unknown name (sanitised here).</param>
    /// <param name="fields">The field names of the table.</param>
    /// <returns>The exception to throw.</returns>
    public static TableReadException UnknownColumn(string option, string name, IReadOnlyList<string> fields)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < fields.Count && i < 20; i++)
        {
            if (i > 0) sb.Append(", ");
            sb.Append(fields[i]);
        }
        if (fields.Count > 20) sb.Append(", ...");
        return new TableReadException(ColumnUnknown, $"{option} names '{TableTextSanitizer.Clean(name, 40)}', which is not a column. Columns: {sb}.");
    }
}
