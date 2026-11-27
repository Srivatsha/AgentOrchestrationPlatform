// File: XlsxPackage.cs
// Component: TabularFiles.Domain (build-tabular-file-reading, slice T1).
// Purpose: the OPC package layer of an xlsx file (TF-C04..C08): runs the central-directory pre-scan, refuses macro, binary, strict and encrypted workbooks,
// reads [Content_Types].xml, _rels/.rels, the workbook part and its relationships, and opens only the allow-listed parts (the workbook, the one selected
// worksheet, sharedStrings and styles) through counting streams. Relationships are followed only for the officeDocument, worksheet, sharedStrings and
// styles types; an External target on a followed relationship is FILE_UNSAFE; other relationship types (external links, drawings, embeddings, ...) are
// never opened. Part lookup is by exact normalised name, OrdinalIgnoreCase (duplicates were refused by the pre-scan).
// Rules: nothing is extracted to disk; every XmlReader comes from SafeXml; OpenedParts lets a test prove which parts were touched.
using System.Xml;

namespace AgentPlatform.TabularFiles.Domain;

/// <summary>A relationship of a part.</summary>
/// <param name="Id">The relationship id.</param>
/// <param name="Type">The relationship type URI.</param>
/// <param name="Target">The Target attribute.</param>
/// <param name="External">True when TargetMode is External.</param>
internal sealed record PackageRel(string Id, string Type, string Target, bool External);

/// <summary>A sheet of the workbook with its relationship.</summary>
/// <param name="Name">The sheet name as written (sanitise before showing).</param>
/// <param name="Hidden">True when state is hidden or veryHidden.</param>
/// <param name="Rel">The relationship from the workbook, or null.</param>
internal sealed record WorkbookSheet(string Name, bool Hidden, PackageRel? Rel);

/// <summary>An opened xlsx package.</summary>
internal sealed class XlsxPackage
{
    /// <summary>The transitional relationship type prefix.</summary>
    public const string RelBase = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/";
    private const string StrictRelBase = "http://purl.oclc.org/ooxml/officeDocument/relationships/";
    private const string MainNs = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private const string StrictMainNs = "http://purl.oclc.org/ooxml/spreadsheetml/main";

    private readonly ReadOnlyMemory<byte> _data;
    private readonly Dictionary<string, ZipEntryInfo> _entries = new(StringComparer.OrdinalIgnoreCase);
    private readonly ZipReadBudget _budget = new();
    private readonly CancellationToken _ct;
    private readonly List<PackageRel> _workbookRels = new();

    private XlsxPackage(ReadOnlyMemory<byte> data, CancellationToken ct) { _data = data; _ct = ct; }

    /// <summary>The names of the parts opened so far, in order.</summary>
    public List<string> OpenedParts { get; } = new();

    /// <summary>The counting streams of the opened parts (tests read ActualBytes to prove how far a part was read).</summary>
    public List<CountingEntryStream> Streams { get; } = new();

    /// <summary>The sheets in tab order.</summary>
    public List<WorkbookSheet> Sheets { get; } = new();

    /// <summary>The workbook's date system.</summary>
    public DateSystem DateSystem { get; private set; } = DateSystem.D1900;

    /// <summary>The workbook part name (for example xl/workbook.xml).</summary>
    public string WorkbookPart { get; private set; } = string.Empty;

    /// <summary>
    /// Opens the package.
    /// Steps: 1) pre-scan the central directory; 2) refuse binary and macro workbooks by part name; 3) read [Content_Types].xml and refuse binary or
    /// macro-enabled content types; 4) read _rels/.rels and find the officeDocument part (strict relationship type is FILE_STRICT_XML); 5) read the
    /// workbook part (date system, sheets) and its relationships.
    /// </summary>
    /// <param name="data">The whole file.</param>
    /// <param name="ct">The deadline token.</param>
    /// <returns>The package.</returns>
    public static XlsxPackage Open(ReadOnlyMemory<byte> data, CancellationToken ct)
    {
        var entries = ZipPreScan.Scan(data.Span);
        var pkg = new XlsxPackage(data, ct);
        foreach (var e in entries) pkg._entries[e.Name.TrimEnd('/')] = e;
        pkg.RefuseByName(entries);
        pkg.CheckContentTypes();
        pkg.ReadWorkbook();
        return pkg;
    }

    /// <summary>
    /// Opens an allow-listed part as a hardened XmlReader over a counting stream.
    /// Steps: 1) look the name up (a missing part is FILE_INVALID); 2) record it in OpenedParts; 3) wrap the entry stream with the cap; 4) create the reader.
    /// </summary>
    /// <param name="partName">The normalised part name.</param>
    /// <param name="cap">The cap on the part's actual bytes.</param>
    /// <returns>The reader (it owns and closes the stream).</returns>
    public XmlReader OpenPart(string partName, long cap)
    {
        if (!_entries.TryGetValue(partName, out var entry) || entry.IsDirectory) throw TableReadCodes.Invalid("a required part is missing");
        OpenedParts.Add(partName);
        var stream = CountingEntryStream.Open(_data, entry, cap, _budget, _ct);
        Streams.Add(stream);
        return SafeXml.Create(stream, cap);
    }

    /// <summary>
    /// Resolves a followed relationship to a part name.
    /// Steps: 1) an External target is FILE_UNSAFE; 2) resolve against the workbook folder (see XlsxXml.ResolveTarget).
    /// </summary>
    /// <param name="rel">The relationship.</param>
    /// <returns>The part name.</returns>
    public string ResolveFollowed(PackageRel rel)
    {
        if (rel.External) throw TableReadCodes.Fail(TableReadCodes.FileUnsafe);
        return XlsxXml.ResolveTarget(WorkbookPart, rel.Target);
    }

    /// <summary>The first workbook relationship of a type (transitional), or null.</summary>
    /// <param name="relType">The type suffix such as "sharedStrings".</param>
    /// <returns>The relationship or null.</returns>
    public PackageRel? FindWorkbookRel(string relType) => _workbookRels.FirstOrDefault(r => r.Type == RelBase + relType);

    /// <summary>Refuses binary workbooks and macro parts by name (TF-C07, SE-T12).</summary>
    private void RefuseByName(IReadOnlyList<ZipEntryInfo> entries)
    {
        foreach (var e in entries)
        {
            string n = e.Name.ToLowerInvariant();
            if (n == "xl/workbook.bin") throw TableReadCodes.Fail(TableReadCodes.FileBinaryWorkbook);
        }
        foreach (var e in entries)
        {
            string n = e.Name.ToLowerInvariant();
            if (n.EndsWith("vbaproject.bin", StringComparison.Ordinal) || n.StartsWith("xl/vbaprojectsignature", StringComparison.Ordinal)
                || n.StartsWith("xl/macrosheets/", StringComparison.Ordinal) || n.StartsWith("xl/intlmacrosheets/", StringComparison.Ordinal))
                throw TableReadCodes.Fail(TableReadCodes.FileMacros);
        }
    }

    /// <summary>Reads [Content_Types].xml and refuses binary or macro-enabled content types.</summary>
    private void CheckContentTypes()
    {
        using var xr = OpenPart("[Content_Types].xml", TableReadLimits.MaxContentTypesPartBytes);
        bool binary = false, macro = false;
        while (xr.Read())
        {
            if (xr.NodeType != XmlNodeType.Element || (xr.LocalName != "Default" && xr.LocalName != "Override")) continue;
            string ct = xr.GetAttribute("ContentType") ?? string.Empty;
            if (ct.Contains("sheet.binary", StringComparison.OrdinalIgnoreCase)) binary = true;
            if (ct.Contains("macroEnabled", StringComparison.OrdinalIgnoreCase)) macro = true;
        }
        if (binary) throw TableReadCodes.Fail(TableReadCodes.FileBinaryWorkbook);
        if (macro) throw TableReadCodes.Fail(TableReadCodes.FileMacros);
    }

    /// <summary>Reads relationships from a rels part.</summary>
    private List<PackageRel> ReadRels(string relsPart)
    {
        var rels = new List<PackageRel>();
        using var xr = OpenPart(relsPart, TableReadLimits.MaxSmallPartBytes);
        while (xr.Read())
        {
            if (xr.NodeType != XmlNodeType.Element || xr.LocalName != "Relationship") continue;
            rels.Add(new PackageRel(
                xr.GetAttribute("Id") ?? string.Empty,
                xr.GetAttribute("Type") ?? string.Empty,
                xr.GetAttribute("Target") ?? string.Empty,
                string.Equals(xr.GetAttribute("TargetMode"), "External", StringComparison.OrdinalIgnoreCase)));
        }
        return rels;
    }

    /// <summary>
    /// Finds the workbook part and reads it.
    /// Steps: 1) read _rels/.rels; 2) the officeDocument relationship: strict type is FILE_STRICT_XML, none is FILE_INVALID; 3) resolve it from the package
    /// root; 4) read the workbook's own relationships (a missing rels part means none); 5) parse the workbook root namespace, date1904 and sheets in order.
    /// </summary>
    private void ReadWorkbook()
    {
        if (!_entries.ContainsKey("_rels/.rels")) throw TableReadCodes.Invalid("the package has no relationships");
        var rootRels = ReadRels("_rels/.rels");
        if (rootRels.Any(r => r.Type == StrictRelBase + "officeDocument")) throw TableReadCodes.Fail(TableReadCodes.FileStrictXml);
        var main = rootRels.FirstOrDefault(r => r.Type == RelBase + "officeDocument");
        if (main is null) throw TableReadCodes.Invalid("the workbook part is missing");
        if (main.External) throw TableReadCodes.Fail(TableReadCodes.FileUnsafe);
        WorkbookPart = XlsxXml.ResolveTarget(string.Empty, main.Target);

        int slash = WorkbookPart.LastIndexOf('/');
        string folder = slash >= 0 ? WorkbookPart.Substring(0, slash + 1) : string.Empty;
        string relsName = folder + "_rels/" + WorkbookPart.Substring(slash + 1) + ".rels";
        if (_entries.ContainsKey(relsName)) _workbookRels.AddRange(ReadRels(relsName));

        using var xr = OpenPart(WorkbookPart, TableReadLimits.MaxSmallPartBytes);
        bool sawRoot = false;
        while (xr.Read())
        {
            if (xr.NodeType != XmlNodeType.Element) continue;
            if (!sawRoot)
            {
                sawRoot = true;
                if (xr.NamespaceURI == StrictMainNs) throw TableReadCodes.Fail(TableReadCodes.FileStrictXml);
                if (xr.LocalName != "workbook" || xr.NamespaceURI != MainNs) throw TableReadCodes.Invalid("the workbook part is not a workbook");
                continue;
            }
            if (xr.LocalName == "workbookPr")
            {
                string? d = xr.GetAttribute("date1904");
                if (d == "1" || string.Equals(d, "true", StringComparison.OrdinalIgnoreCase)) DateSystem = DateSystem.D1904;
            }
            else if (xr.LocalName == "sheet")
            {
                if (Sheets.Count >= TableReadLimits.MaxSheets) throw TableReadCodes.Fail(TableReadCodes.FileUnsafe);
                string name = xr.GetAttribute("name") ?? string.Empty;
                string? state = xr.GetAttribute("state");
                string? rid = xr.GetAttribute("id", RelBase.TrimEnd('/'));
                PackageRel? rel = rid is null ? null : _workbookRels.FirstOrDefault(r => r.Id == rid);
                Sheets.Add(new WorkbookSheet(name, state is "hidden" or "veryHidden", rel));
            }
        }
        if (!sawRoot) throw TableReadCodes.Invalid("the workbook part is empty");
    }
}
