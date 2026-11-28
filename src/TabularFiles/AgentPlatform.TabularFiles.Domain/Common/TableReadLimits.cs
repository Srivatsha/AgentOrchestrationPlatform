// File: TableReadLimits.cs
// Component: TabularFiles.Domain (build-tabular-file-reading, slice T1).
// Purpose: the platform maxima of brief D6 and the security amendments SE-T01..SE-T25. Configuration (T2) may only lower the few it exposes
// (row ceiling, output cap, gate); nothing here can be raised at run time.
// Rules: constants only.

namespace AgentPlatform.TabularFiles.Domain;

/// <summary>Platform maxima. Every cap of the hostile-file defences is named here once.</summary>
public static class TableReadLimits
{
    /// <summary>The stored file at most 16 MiB (artifact cap).</summary>
    public const long MaxFileBytes = 16L * 1024 * 1024;
    /// <summary>The row ceiling (equal to the For Each ceiling).</summary>
    public const int MaxRowsCeiling = 500;
    /// <summary>The output JSON cap: 256 KiB, equal to BindingResolver.MaxRetainedOutputBytes (SE-T01).</summary>
    public const int MaxOutputBytes = 256 * 1024;
    /// <summary>Highest header row.</summary>
    public const int MaxHeaderRow = 100;
    /// <summary>Columns used at most.</summary>
    public const int MaxColumns = 200;
    /// <summary>A cell at most 32,767 characters (Excel's limit).</summary>
    public const int MaxCellChars = 32767;
    /// <summary>A CSV record at most 1 MiB of characters.</summary>
    public const int MaxCsvRecordChars = 1024 * 1024;
    /// <summary>Rows or records scanned at most (empty and skipped ones count).</summary>
    public const int MaxScannedRows = 100_000;
    /// <summary>Skipped entries listed at most.</summary>
    public const int MaxSkippedListed = 100;
    /// <summary>Lines of ColumnTypes or Columns at most.</summary>
    public const int MaxOptionLines = 200;
    /// <summary>DateFormat at most 40 characters.</summary>
    public const int MaxDateFormatLength = 40;
    /// <summary>Field name at most 64 characters.</summary>
    public const int MaxFieldNameLength = 64;
    /// <summary>Bytes the delimiter detector reads.</summary>
    public const int DelimiterSampleBytes = 64 * 1024;

    /// <summary>Zip entries at most.</summary>
    public const int MaxZipEntries = 1000;
    /// <summary>Central directory at most 1 MiB.</summary>
    public const long MaxCentralDirectoryBytes = 1024 * 1024;
    /// <summary>Total uncompressed bytes at most 64 MiB (declared, and again as actual).</summary>
    public const long MaxTotalUncompressed = 64L * 1024 * 1024;
    /// <summary>Ratio cap: uncompressed at most 100 times compressed.</summary>
    public const int MaxRatio = 100;
    /// <summary>The ratio applies only after this many bytes (tiny repetitive parts must not misfire; absolute caps still bound them).</summary>
    public const long RatioFloorBytes = 1024 * 1024;
    /// <summary>Entry name at most 260 characters.</summary>
    public const int MaxEntryNameChars = 260;

    /// <summary>The sheet part at most 48 MiB.</summary>
    public const long MaxSheetPartBytes = 48L * 1024 * 1024;
    /// <summary>sharedStrings.xml at most 24 MiB.</summary>
    public const long MaxSharedStringsPartBytes = 24L * 1024 * 1024;
    /// <summary>styles.xml at most 4 MiB.</summary>
    public const long MaxStylesPartBytes = 4L * 1024 * 1024;
    /// <summary>workbook.xml and each rels part at most 1 MiB.</summary>
    public const long MaxSmallPartBytes = 1024 * 1024;
    /// <summary>[Content_Types].xml at most 256 KiB.</summary>
    public const long MaxContentTypesPartBytes = 256 * 1024;

    /// <summary>Shared strings at most 200,000 entries.</summary>
    public const int MaxSharedStrings = 200_000;
    /// <summary>Shared strings at most 8,000,000 characters in total.</summary>
    public const long MaxSharedStringChars = 8_000_000;
    /// <summary>cellXfs at most 65,000.</summary>
    public const int MaxCellXfs = 65_000;
    /// <summary>numFmts at most 1,000.</summary>
    public const int MaxNumFmts = 1_000;
    /// <summary>A number format code at most 255 characters.</summary>
    public const int MaxFormatCodeChars = 255;
    /// <summary>Sheets listed at most.</summary>
    public const int MaxSheets = 1_000;
    /// <summary>Excel's last column (XFD).</summary>
    public const int MaxExcelColumn = 16_384;
    /// <summary>Excel's last row.</summary>
    public const int MaxExcelRow = 1_048_576;

    /// <summary>Lowers a requested value to the platform maximum; configuration can never raise it and the minimum is 1.</summary>
    /// <param name="requested">The configured value.</param>
    /// <param name="platformMax">The platform maximum.</param>
    /// <returns>A value from 1 to platformMax.</returns>
    public static int ClampLower(int requested, int platformMax) => Math.Max(1, Math.Min(requested, platformMax));
}
