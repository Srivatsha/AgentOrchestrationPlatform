// File: SharedStringTable.cs
// Component: TabularFiles.Domain (build-tabular-file-reading, slice T1).
// Purpose: reads xl/sharedStrings.xml once into memory within the caps (TF-C09, SE-T07): at most 200,000 entries and 8,000,000 characters in total
// (FILE_UNSAFE beyond), a single string over 32,767 characters is kept as a too-long marker (only counted, the cell that uses it is CELL_TOO_LONG),
// `rPh` phonetic runs are skipped, an index out of range is FILE_INVALID. NO collection is pre-sized from `count` or `uniqueCount` or any attribute.
using System.Xml;

namespace AgentPlatform.TabularFiles.Domain;

/// <summary>The shared string table of a workbook.</summary>
internal sealed class SharedStringTable
{
    /// <summary>The marker instance stored for a string over 32,767 characters (compared by reference).</summary>
    public static readonly string TooLongMarker = new string(new[] { (char)0xFFFF, (char)0x4C });

    private readonly List<string> _items;

    private SharedStringTable(List<string> items) { _items = items; }

    /// <summary>A workbook without shared strings.</summary>
    public static SharedStringTable Empty { get; } = new(new List<string>());

    /// <summary>Number of entries.</summary>
    public int Count => _items.Count;

    /// <summary>
    /// Returns an entry.
    /// Steps: 1) an index outside the table is FILE_INVALID; 2) return the string, or the too-long marker.
    /// </summary>
    /// <param name="index">The zero-based index.</param>
    /// <returns>The text, or <see cref="TooLongMarker"/>.</returns>
    public string Get(long index)
    {
        if (index < 0 || index >= _items.Count) throw TableReadCodes.Invalid("a cell points at a shared string that does not exist");
        return _items[(int)index];
    }

    /// <summary>
    /// Parses the table.
    /// Steps: 1) find the root; 2) for each `si` child read its rich string (bounded); 3) count entries and characters against the caps; 4) add the
    /// text, or the too-long marker; other children are skipped.
    /// </summary>
    /// <param name="xr">A hardened reader over sharedStrings.xml.</param>
    /// <returns>The table.</returns>
    public static SharedStringTable Parse(XmlReader xr)
    {
        var items = new List<string>();
        long chars = 0;
        while (xr.Read() && xr.NodeType != XmlNodeType.Element) { }
        if (xr.EOF || xr.NodeType != XmlNodeType.Element || xr.IsEmptyElement) return new SharedStringTable(items);
        int rootDepth = xr.Depth;
        xr.Read();
        while (!xr.EOF && !(xr.NodeType == XmlNodeType.EndElement && xr.Depth == rootDepth))
        {
            if (xr.NodeType == XmlNodeType.Element && xr.LocalName == "si")
            {
                if (items.Count >= TableReadLimits.MaxSharedStrings) throw TableReadCodes.Fail(TableReadCodes.FileUnsafe);
                string text = XlsxXml.ReadRichString(xr, out bool tooLong, out int counted);
                chars += counted;
                if (chars > TableReadLimits.MaxSharedStringChars) throw TableReadCodes.Fail(TableReadCodes.FileUnsafe);
                items.Add(tooLong ? TooLongMarker : text);
            }
            else if (xr.NodeType == XmlNodeType.Element) xr.Skip();
            else xr.Read();
        }
        return new SharedStringTable(items);
    }
}
