// File: TestXlsxBuilder.cs
// Purpose: generates xlsx workbooks in code with System.IO.Compression for the tabular file tests (TF-C26: no binary fixture is committed). The builder writes the
// OPC parts of a minimal valid workbook (content types, package rels, workbook, workbook rels, styles, shared strings, worksheets) and lets a test replace or add any
// part, so hostile and unusual workbooks are small variations of a good one. Cell helpers build the sheet XML.
using System.IO.Compression;
using System.Text;

namespace AgentPlatform.TabularFiles.Tests;

/// <summary>Builds xlsx files for tests.</summary>
internal sealed class TestXlsxBuilder
{
    public const string Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    public const string RelNs = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    public const string PkgRelNs = "http://schemas.openxmlformats.org/package/2006/relationships";

    /// <summary>Styles: 0 general, 1 date (14), 2 datetime (22), 3 custom date-time code, 4 elapsed [h]:mm:ss, 5 0.00, 6 general. cellStyleXfs holds a decoy date xf.</summary>
    public const string DefaultStyles =
        "<?xml version=\"1.0\" encoding=\"UTF-8\"?><styleSheet xmlns=\"" + Main + "\">" +
        "<numFmts count=\"3\"><numFmt numFmtId=\"164\" formatCode=\"yyyy\\-mm\\-dd\\ hh:mm\"/><numFmt numFmtId=\"165\" formatCode=\"[h]:mm:ss\"/><numFmt numFmtId=\"166\" formatCode=\"0.00\"/></numFmts>" +
        "<fonts count=\"1\"><font><sz val=\"11\"/></font></fonts>" +
        "<cellStyleXfs count=\"1\"><xf numFmtId=\"14\"/></cellStyleXfs>" +
        "<cellXfs count=\"7\"><xf numFmtId=\"0\"/><xf numFmtId=\"14\"/><xf numFmtId=\"22\"/><xf numFmtId=\"164\"/><xf numFmtId=\"165\"/><xf numFmtId=\"166\"/><xf numFmtId=\"0\"/></cellXfs>" +
        "</styleSheet>";

    public List<(string Name, string Xml, string? State)> Sheets { get; } = new();
    public List<string> SharedStrings { get; } = new();
    public string? StylesXml { get; set; } = DefaultStyles;
    public bool Date1904 { get; set; }
    public Dictionary<string, byte[]> ExtraParts { get; } = new();
    public string? ContentTypesOverride { get; set; }
    public string? RootRelsOverride { get; set; }
    public string? WorkbookXmlOverride { get; set; }
    public string? WorkbookRelsOverride { get; set; }
    public string? SharedStringsXmlOverride { get; set; }
    public string? ContentTypeOfMain { get; set; }
    public HashSet<string> OmitParts { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Adds a sheet with raw sheet XML.</summary>
    public TestXlsxBuilder AddSheet(string name, string sheetXml, string? state = null)
    {
        Sheets.Add((name, sheetXml, state));
        return this;
    }

    /// <summary>Adds a shared string and returns its index.</summary>
    public int Shared(string text)
    {
        SharedStrings.Add(text);
        return SharedStrings.Count - 1;
    }

    /// <summary>A worksheet document around rows.</summary>
    public static string SheetXml(params string[] rows) =>
        "<?xml version=\"1.0\" encoding=\"UTF-8\"?><worksheet xmlns=\"" + Main + "\"><sheetData>" + string.Concat(rows) + "</sheetData></worksheet>";

    /// <summary>A row element.</summary>
    public static string Row(int r, params string[] cells) => "<row r=\"" + r + "\">" + string.Concat(cells) + "</row>";

    /// <summary>A cell element with optional type, style, value, formula and inline XML.</summary>
    public static string C(string r, string? t = null, string? v = null, int? s = null, string? f = null, string? inner = null) =>
        "<c r=\"" + r + "\"" + (t is null ? "" : " t=\"" + t + "\"") + (s is null ? "" : " s=\"" + s + "\"") + ">" +
        (f is null ? "" : "<f>" + f + "</f>") + (v is null ? "" : "<v>" + v + "</v>") + (inner ?? "") + "</c>";

    /// <summary>An inline string cell.</summary>
    public static string Inline(string r, string text) => C(r, "inlineStr", inner: "<is><t xml:space=\"preserve\">" + Esc(text) + "</t></is>");

    /// <summary>A number cell.</summary>
    public static string N(string r, string v, int? s = null) => C(r, null, v, s);

    /// <summary>Escapes XML text.</summary>
    public static string Esc(string s) => s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");

    /// <summary>A simple sheet of inline strings: first row is the header, each following row is one record (no styles).</summary>
    public static string TextSheet(string[][] rows)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < rows.Length; i++)
        {
            var cells = new List<string>();
            for (int j = 0; j < rows[i].Length; j++)
                if (rows[i][j].Length > 0) cells.Add(Inline(Ref(j + 1, i + 1), rows[i][j]));
            sb.Append(Row(i + 1, cells.ToArray()));
        }
        return "<?xml version=\"1.0\" encoding=\"UTF-8\"?><worksheet xmlns=\"" + Main + "\"><sheetData>" + sb + "</sheetData></worksheet>";
    }

    /// <summary>A cell reference for a 1-based column and row.</summary>
    public static string Ref(int col, int row)
    {
        string letters = "";
        int n = col;
        while (n > 0) { n--; letters = (char)('A' + n % 26) + letters; n /= 26; }
        return letters + row;
    }

    /// <summary>Builds the workbook bytes.</summary>
    public byte[] Build()
    {
        if (Sheets.Count == 0) AddSheet("Sheet1", SheetXml());
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, true))
        {
            void Add(string name, string content) { if (!OmitParts.Contains(name)) AddBytes(zip, name, Encoding.UTF8.GetBytes(content)); }

            var ct = new StringBuilder("<?xml version=\"1.0\" encoding=\"UTF-8\"?><Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">");
            ct.Append("<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/><Default Extension=\"xml\" ContentType=\"application/xml\"/>");
            ct.Append("<Override PartName=\"/xl/workbook.xml\" ContentType=\"" + (ContentTypeOfMain ?? "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml") + "\"/>");
            for (int i = 0; i < Sheets.Count; i++)
                ct.Append("<Override PartName=\"/xl/worksheets/sheet" + (i + 1) + ".xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>");
            ct.Append("</Types>");
            Add("[Content_Types].xml", ContentTypesOverride ?? ct.ToString());

            Add("_rels/.rels", RootRelsOverride ??
                "<?xml version=\"1.0\" encoding=\"UTF-8\"?><Relationships xmlns=\"" + PkgRelNs + "\"><Relationship Id=\"rId1\" Type=\"" + RelNs + "/officeDocument\" Target=\"xl/workbook.xml\"/></Relationships>");

            var wb = new StringBuilder("<?xml version=\"1.0\" encoding=\"UTF-8\"?><workbook xmlns=\"" + Main + "\" xmlns:r=\"" + RelNs + "\">");
            wb.Append(Date1904 ? "<workbookPr date1904=\"1\"/>" : "<workbookPr/>");
            wb.Append("<sheets>");
            var rels = new StringBuilder("<?xml version=\"1.0\" encoding=\"UTF-8\"?><Relationships xmlns=\"" + PkgRelNs + "\">");
            for (int i = 0; i < Sheets.Count; i++)
            {
                wb.Append("<sheet name=\"" + Esc(Sheets[i].Name).Replace("\"", "&quot;") + "\" sheetId=\"" + (i + 1) + "\"" + (Sheets[i].State is null ? "" : " state=\"" + Sheets[i].State + "\"") + " r:id=\"rId" + (i + 1) + "\"/>");
                rels.Append("<Relationship Id=\"rId" + (i + 1) + "\" Type=\"" + RelNs + "/worksheet\" Target=\"worksheets/sheet" + (i + 1) + ".xml\"/>");
            }
            wb.Append("</sheets></workbook>");
            int n = Sheets.Count;
            if (StylesXml is not null) rels.Append("<Relationship Id=\"rId" + (n + 1) + "\" Type=\"" + RelNs + "/styles\" Target=\"styles.xml\"/>");
            if (SharedStrings.Count > 0 || SharedStringsXmlOverride is not null)
                rels.Append("<Relationship Id=\"rId" + (n + 2) + "\" Type=\"" + RelNs + "/sharedStrings\" Target=\"sharedStrings.xml\"/>");
            rels.Append("</Relationships>");
            Add("xl/workbook.xml", WorkbookXmlOverride ?? wb.ToString());
            Add("xl/_rels/workbook.xml.rels", WorkbookRelsOverride ?? rels.ToString());
            for (int i = 0; i < Sheets.Count; i++) Add("xl/worksheets/sheet" + (i + 1) + ".xml", Sheets[i].Xml);
            if (StylesXml is not null) Add("xl/styles.xml", StylesXml);
            if (SharedStrings.Count > 0 || SharedStringsXmlOverride is not null)
            {
                var sst = new StringBuilder("<?xml version=\"1.0\" encoding=\"UTF-8\"?><sst xmlns=\"" + Main + "\" count=\"" + SharedStrings.Count + "\" uniqueCount=\"" + SharedStrings.Count + "\">");
                foreach (var s in SharedStrings) sst.Append("<si><t xml:space=\"preserve\">" + Esc(s) + "</t></si>");
                sst.Append("</sst>");
                Add("xl/sharedStrings.xml", SharedStringsXmlOverride ?? sst.ToString());
            }
            foreach (var kv in ExtraParts) AddBytes(zip, kv.Key, kv.Value);
        }
        return ms.ToArray();
    }

    /// <summary>Writes one entry.</summary>
    public static void AddBytes(ZipArchive zip, string name, byte[] data, CompressionLevel level = CompressionLevel.Fastest)
    {
        var e = zip.CreateEntry(name, level);
        using var s = e.Open();
        s.Write(data, 0, data.Length);
    }
}
