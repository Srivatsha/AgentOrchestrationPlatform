// File: XlsxTableSource.cs
// Component: TabularFiles.Domain (build-tabular-file-reading, slice T1).
// Purpose: the xlsx implementation of IRawTableSource: opens the package, chooses the sheet (brief D1: by exact name, a case-insensitive match only when
// exactly one sheet matches, else the first visible sheet in tab order), loads styles and shared strings within their caps, and exposes the sheet's rows.
// Rules: only the workbook, the one selected worksheet, sharedStrings and styles parts are opened (TF-C06); a requested hidden sheet may be read; sheet
// names shown in facts and messages are sanitised and cut.
using System.Xml;

namespace AgentPlatform.TabularFiles.Domain;

/// <summary>An opened workbook sheet as a raw table source.</summary>
internal sealed class XlsxTableSource : IRawTableSource
{
    private readonly XlsxPackage _package;
    private readonly string _sheetPart;
    private readonly XlsxStyles _styles;
    private readonly SharedStringTable _strings;
    private readonly int _maxRows;
    private readonly CancellationToken _ct;

    private XlsxTableSource(XlsxPackage package, string sheetPart, XlsxStyles styles, SharedStringTable strings, TableFileFacts facts, int maxRows, CancellationToken ct)
    {
        _package = package; _sheetPart = sheetPart; _styles = styles; _strings = strings; Facts = facts; _maxRows = maxRows; _ct = ct;
    }

    /// <inheritdoc />
    public TableFileFacts Facts { get; }

    /// <inheritdoc />
    public DateSystem DateSystem => _package.DateSystem;

    /// <inheritdoc />
    public bool IsXlsx => true;

    /// <summary>The package, so tests can see which parts were opened.</summary>
    public XlsxPackage Package => _package;

    /// <summary>
    /// Opens the workbook and selects the sheet.
    /// Steps: 1) open the package (all refusals happen here); 2) list the sheets (sanitised); 3) choose the sheet; 4) resolve and open styles and shared
    /// strings if the workbook has them; 5) build the facts.
    /// </summary>
    /// <param name="content">The file bytes.</param>
    /// <param name="o">The options (Sheet, MaxRows).</param>
    /// <param name="ct">The deadline token.</param>
    /// <returns>The source.</returns>
    public static XlsxTableSource Open(ReadOnlyMemory<byte> content, TableReadOptions o, CancellationToken ct)
    {
        var pkg = XlsxPackage.Open(content, ct);
        var infos = pkg.Sheets.Select(s => new SheetInfo(TableTextSanitizer.Clean(s.Name, 255), s.Hidden)).ToList();
        int chosen = ChooseSheet(pkg, o.Sheet, infos);
        string sheetPart = pkg.ResolveFollowed(pkg.Sheets[chosen].Rel!);

        XlsxStyles styles = XlsxStyles.Empty;
        var stylesRel = pkg.FindWorkbookRel("styles");
        if (stylesRel is not null)
        {
            using var xr = pkg.OpenPart(pkg.ResolveFollowed(stylesRel), TableReadLimits.MaxStylesPartBytes);
            styles = XlsxStyles.Parse(xr);
        }
        SharedStringTable strings = SharedStringTable.Empty;
        var sstRel = pkg.FindWorkbookRel("sharedStrings");
        if (sstRel is not null)
        {
            using var xr = pkg.OpenPart(pkg.ResolveFollowed(sstRel), TableReadLimits.MaxSharedStringsPartBytes);
            strings = SharedStringTable.Parse(xr);
        }

        var facts = new TableFileFacts("xlsx", content.Length, infos[chosen].Name, infos, null, null, pkg.DateSystem == DateSystem.D1904 ? "1904" : "1900");
        return new XlsxTableSource(pkg, sheetPart, styles, strings, facts, o.MaxRows, ct);
    }

    /// <inheritdoc />
    public IEnumerable<RawRow> Rows(bool emitGapRows)
    {
        var reader = new XlsxSheetReader(() => _package.OpenPart(_sheetPart, TableReadLimits.MaxSheetPartBytes), _styles, _strings, _maxRows, _ct);
        return reader.Rows(emitGapRows);
    }

    /// <summary>
    /// Chooses the sheet index.
    /// Steps: 1) only worksheets (relationship type worksheet) can be chosen; 2) no name: the first visible one, none is FILE_INVALID; 3) a name: exactly one
    /// exact match wins; with no exact match exactly one case-insensitive match wins; otherwise SHEET_NOT_FOUND listing the sheets.
    /// </summary>
    private static int ChooseSheet(XlsxPackage pkg, string? requested, List<SheetInfo> infos)
    {
        bool IsSheet(WorkbookSheet s) => s.Rel is not null && s.Rel.Type == XlsxPackage.RelBase + "worksheet";
        if (string.IsNullOrEmpty(requested))
        {
            for (int i = 0; i < pkg.Sheets.Count; i++)
                if (!pkg.Sheets[i].Hidden && IsSheet(pkg.Sheets[i])) return i;
            throw TableReadCodes.Invalid("the workbook has no visible sheet");
        }
        var exact = new List<int>();
        var folded = new List<int>();
        for (int i = 0; i < pkg.Sheets.Count; i++)
        {
            if (!IsSheet(pkg.Sheets[i])) continue;
            if (string.Equals(pkg.Sheets[i].Name, requested, StringComparison.Ordinal)) exact.Add(i);
            else if (string.Equals(pkg.Sheets[i].Name, requested, StringComparison.OrdinalIgnoreCase)) folded.Add(i);
        }
        if (exact.Count == 1) return exact[0];
        if (exact.Count == 0 && folded.Count == 1) return folded[0];
        throw TableReadCodes.SheetNotFoundFor(requested, infos);
    }
}
