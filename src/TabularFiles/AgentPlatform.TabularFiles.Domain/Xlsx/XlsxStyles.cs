// File: XlsxStyles.cs
// Component: TabularFiles.Domain (build-tabular-file-reading, slice T1).
// Purpose: reads xl/styles.xml just far enough to know which cell styles (cellXfs index) are date formats (TF-C10, SE-T08, SE-T07).
// Rules: cellXfs at most 65,000, numFmts at most 1,000 (FILE_UNSAFE beyond), a format code at most 255 characters (FILE_INVALID beyond); counts declared in
// the file never size a collection; a style index out of range is FILE_INVALID (checked by the sheet reader through IsDate).
using System.Globalization;
using System.Xml;

namespace AgentPlatform.TabularFiles.Domain;

/// <summary>The date-style table of a workbook.</summary>
internal sealed class XlsxStyles
{
    private readonly bool[] _isDate;

    private XlsxStyles(bool[] isDate) { _isDate = isDate; }

    /// <summary>A workbook without a styles part: every style is general.</summary>
    public static XlsxStyles Empty { get; } = new(Array.Empty<bool>());

    /// <summary>The number of cell styles.</summary>
    public int Count => _isDate.Length;

    /// <summary>
    /// Whether a style index is a date format.
    /// Steps: 1) an index outside 0..Count-1 is FILE_INVALID (an empty table accepts only 0, general); 2) return the flag.
    /// </summary>
    /// <param name="index">The cellXfs index of a cell's `s` attribute.</param>
    /// <returns>True for a date style.</returns>
    public bool IsDate(int index)
    {
        if (_isDate.Length == 0 && index == 0) return false;
        if (index < 0 || index >= _isDate.Length) throw TableReadCodes.Invalid("a cell uses a style that does not exist");
        return _isDate[index];
    }

    /// <summary>
    /// Parses styles.xml.
    /// Steps: 1) walk the top-level elements; 2) numFmts: collect id to code (at most 1,000, each at most 255 characters); 3) cellXfs: collect each xf's
    /// numFmtId (at most 65,000); other elements (fonts, fills, dxfs, extLst) are skipped; 4) classify each xf: a custom code decides, else the built-in
    /// date ids.
    /// </summary>
    /// <param name="xr">A hardened reader over styles.xml.</param>
    /// <returns>The style table.</returns>
    public static XlsxStyles Parse(XmlReader xr)
    {
        var codes = new Dictionary<int, string>();
        var xfs = new List<int>();
        while (xr.Read() && xr.NodeType != XmlNodeType.Element) { }
        if (!xr.EOF && xr.NodeType == XmlNodeType.Element && !xr.IsEmptyElement)
        {
            int rootDepth = xr.Depth;
            xr.Read();
            while (!xr.EOF && !(xr.NodeType == XmlNodeType.EndElement && xr.Depth == rootDepth))
            {
                if (xr.NodeType != XmlNodeType.Element) xr.Read();
                else if (xr.LocalName == "numFmts") { ReadNumFmts(xr, codes); xr.Read(); }
                else if (xr.LocalName == "cellXfs") { ReadCellXfs(xr, xfs); xr.Read(); }
                else xr.Skip();
            }
        }
        var flags = new bool[xfs.Count];
        for (int i = 0; i < xfs.Count; i++)
        {
            int id = xfs[i];
            flags[i] = codes.TryGetValue(id, out var code) ? NumberFormatClassifier.IsDateFormatCode(code) : NumberFormatClassifier.IsBuiltInDate(id);
        }
        return new XlsxStyles(flags);
    }

    /// <summary>Reads the numFmts element: counts bounded, codes bounded, the declared `count` attribute never used.</summary>
    private static void ReadNumFmts(XmlReader xr, Dictionary<int, string> codes)
    {
        if (xr.IsEmptyElement) return;
        int depth = xr.Depth;
        while (xr.Read() && !(xr.NodeType == XmlNodeType.EndElement && xr.Depth == depth))
        {
            if (xr.NodeType != XmlNodeType.Element || xr.LocalName != "numFmt") continue;
            if (codes.Count >= TableReadLimits.MaxNumFmts) throw TableReadCodes.Fail(TableReadCodes.FileUnsafe);
            string? code = xr.GetAttribute("formatCode");
            if (code is null || code.Length > TableReadLimits.MaxFormatCodeChars) throw TableReadCodes.Invalid("a number format is too long");
            if (!int.TryParse(xr.GetAttribute("numFmtId"), NumberStyles.None, CultureInfo.InvariantCulture, out int id)) throw TableReadCodes.Invalid("a number format has no id");
            codes[id] = code;
        }
    }

    /// <summary>Reads the cellXfs element: each xf's numFmtId, at most 65,000 entries, the declared `count` attribute never used.</summary>
    private static void ReadCellXfs(XmlReader xr, List<int> xfs)
    {
        if (xr.IsEmptyElement) return;
        int depth = xr.Depth;
        while (xr.Read() && !(xr.NodeType == XmlNodeType.EndElement && xr.Depth == depth))
        {
            if (xr.NodeType != XmlNodeType.Element || xr.LocalName != "xf") continue;
            if (xfs.Count >= TableReadLimits.MaxCellXfs) throw TableReadCodes.Fail(TableReadCodes.FileUnsafe);
            string? idText = xr.GetAttribute("numFmtId");
            int id = 0;
            if (idText is not null && !int.TryParse(idText, NumberStyles.None, CultureInfo.InvariantCulture, out id)) throw TableReadCodes.Invalid("a style has no number format");
            xfs.Add(id);
        }
    }
}
