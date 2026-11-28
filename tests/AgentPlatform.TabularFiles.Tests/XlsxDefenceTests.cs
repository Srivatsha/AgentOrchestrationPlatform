// File: XlsxDefenceTests.cs
// Purpose: package, refusal, XML hardening, shared string, style and cell-cap tests for the xlsx reader (TF-C06, TF-C07, TF-C08, TF-C09, TF-C10, TF-C11):
// relationship resolution, never-opened parts, macro/binary/strict/encrypted/legacy refusals, DTD and entity attacks in every part, string and style caps.
using System.Text;
using System.Xml;
using AgentPlatform.TabularFiles.Domain;
using static AgentPlatform.TabularFiles.Tests.TestXlsxBuilder;

namespace AgentPlatform.TabularFiles.Tests;

public class XlsxDefenceTests
{
    private static byte[] Good(Action<TestXlsxBuilder>? tweak = null)
    {
        var b = new TestXlsxBuilder();
        b.AddSheet("S", TextSheet(new[] { new[] { "a", "b" }, new[] { "1", "2" } }));
        tweak?.Invoke(b);
        return b.Build();
    }

    private static string Rels(string sheetTarget, string extra = "", bool external = false) =>
        "<?xml version=\"1.0\"?><Relationships xmlns=\"" + PkgRelNs + "\"><Relationship Id=\"rId1\" Type=\"" + RelNs + "/worksheet\" Target=\"" + sheetTarget + "\"" +
        (external ? " TargetMode=\"External\"" : "") + "/>" + extra + "</Relationships>";

    // ---- TF-C06 relationships and parts ----

    [Fact]
    public void ExternalTargetOnFollowedRel_Unsafe()
    {
        var bytes = Good(b => b.WorkbookRelsOverride = Rels("http://evil.example/sheet.xml", external: true));
        Assert.Equal(TableReadCodes.FileUnsafe, T.Read(bytes).Failure!.Code);
    }

    [Theory]
    [InlineData("../../../etc/passwd")]
    [InlineData("../../x.xml")]
    [InlineData("%2e%2e/%2e%2e/x.xml")]
    [InlineData("file:///c:/x.xml")]
    [InlineData("http://evil/x.xml")]
    [InlineData("worksheets/sheet1.xml?x=1")]
    [InlineData("worksheets/sheet1.xml#frag")]
    [InlineData("worksheets\\sheet1.xml")]
    [InlineData("%5Cworksheets%5Csheet1.xml")]
    [InlineData("C:/x.xml")]
    public void TargetEscapesPackage_SchemeQueryFragmentBackslash_Unsafe(string target)
    {
        var bytes = Good(b => b.WorkbookRelsOverride = Rels(target));
        Assert.Equal(TableReadCodes.FileUnsafe, T.Read(bytes).Failure!.Code);
    }

    [Fact]
    public void PackageAbsoluteTarget_IsResolvedFromRoot()
    {
        var bytes = Good(b => b.WorkbookRelsOverride = Rels("/xl/worksheets/sheet1.xml"));
        Assert.Equal("1", T.Grid(T.Domain(bytes))[0][0]);
    }

    [Fact]
    public void RelativeTargetWithDotSegments_InsidePackage_Works()
    {
        var bytes = Good(b => b.WorkbookRelsOverride = Rels("./worksheets/../worksheets/sheet1.xml"));
        Assert.Equal("1", T.Grid(T.Domain(bytes))[0][0]);
    }

    [Fact]
    public void ExternalRelationshipsOfOtherTypes_AreIgnored_NotRefused()
    {
        var extra = "<Relationship Id=\"rId9\" Type=\"" + RelNs + "/externalLink\" Target=\"file:///c:/secret.xlsx\" TargetMode=\"External\"/>";
        var bytes = Good(b => b.WorkbookRelsOverride = Rels("worksheets/sheet1.xml", extra));
        Assert.Equal("1", T.Grid(T.Domain(bytes))[0][0]);
    }

    [Fact]
    public void UnlistedPartsNeverOpened()
    {
        var bytes = Good(b =>
        {
            b.ExtraParts["xl/externalLinks/externalLink1.xml"] = Encoding.UTF8.GetBytes("<x/>");
            b.ExtraParts["xl/drawings/drawing1.xml"] = Encoding.UTF8.GetBytes("<x/>");
            b.ExtraParts["xl/worksheets/_rels/sheet1.xml.rels"] = Encoding.UTF8.GetBytes("<x/>");
            b.ExtraParts["xl/media/image1.png"] = new byte[] { 1, 2, 3 };
            b.ExtraParts["docProps/app.xml"] = Encoding.UTF8.GetBytes("<x/>");
            b.ExtraParts["xl/embeddings/oleObject1.bin"] = new byte[] { 1 };
        });
        var src = XlsxTableSource.Open(bytes, new TableReadOptions(), CancellationToken.None);
        var result = TableAssembler.Assemble(src, new TableReadOptions());
        Assert.True(result.Succeeded);
        var allowed = new[] { "[Content_Types].xml", "_rels/.rels", "xl/workbook.xml", "xl/_rels/workbook.xml.rels", "xl/styles.xml", "xl/worksheets/sheet1.xml" };
        Assert.All(src.Package.OpenedParts, p => Assert.Contains(p, allowed));
        Assert.Contains("xl/worksheets/sheet1.xml", src.Package.OpenedParts);
    }

    [Fact]
    public void MissingParts_AreFileInvalid()
    {
        Assert.Equal(TableReadCodes.FileInvalid, T.Read(Good(b => b.OmitParts.Add("[Content_Types].xml"))).Failure!.Code);
        Assert.Equal(TableReadCodes.FileInvalid, T.Read(Good(b => b.OmitParts.Add("_rels/.rels"))).Failure!.Code);
        Assert.Equal(TableReadCodes.FileInvalid, T.Read(Good(b => b.OmitParts.Add("xl/workbook.xml"))).Failure!.Code);
        Assert.Equal(TableReadCodes.FileInvalid, T.Read(Good(b => b.OmitParts.Add("xl/worksheets/sheet1.xml"))).Failure!.Code);
    }

    [Fact]
    public void NotAWorkbook_ZipWithoutOfficeDocument_IsInvalid()
    {
        var zip = new RawZipBuilder().AddDeflated("word/document.xml", Encoding.UTF8.GetBytes("<d/>")).AddDeflated("[Content_Types].xml", Encoding.UTF8.GetBytes("<Types xmlns=\"x\"/>")).Build();
        Assert.Equal(TableReadCodes.FileInvalid, T.Read(zip).Failure!.Code);
    }

    // ---- TF-C07 refusals ----

    [Fact]
    public void Xlsm_ByPart_ByContentType_AndSignature_AndMacroSheet()
    {
        Assert.Equal(TableReadCodes.FileMacros, T.Read(Good(b => b.ExtraParts["xl/vbaProject.bin"] = new byte[] { 1 })).Failure!.Code);
        Assert.Equal(TableReadCodes.FileMacros, T.Read(Good(b => b.ExtraParts["xl/vbaProjectSignature.bin"] = new byte[] { 1 })).Failure!.Code);
        Assert.Equal(TableReadCodes.FileMacros, T.Read(Good(b => b.ExtraParts["xl/macrosheets/sheet1.xml"] = Encoding.UTF8.GetBytes("<x/>"))).Failure!.Code);
        Assert.Equal(TableReadCodes.FileMacros, T.Read(Good(b => b.ExtraParts["xl/intlMacrosheets/sheet1.xml"] = Encoding.UTF8.GetBytes("<x/>"))).Failure!.Code);
        var xlsm = Good(b => b.ContentTypeOfMain = "application/vnd.ms-excel.sheet.macroEnabled.main+xml");
        var msg = T.Fails(T.Read(xlsm), TableReadCodes.FileMacros);
        Assert.Equal("This workbook contains macros (.xlsm). Save it as .xlsx (Excel Workbook) without macros.", msg);
    }

    [Fact]
    public void Xlsb_ByPart_AndByContentType()
    {
        Assert.Equal(TableReadCodes.FileBinaryWorkbook, T.Read(Good(b => b.ExtraParts["xl/workbook.bin"] = new byte[] { 1 })).Failure!.Code);
        var msg = T.Fails(T.Read(Good(b => b.ContentTypeOfMain = "application/vnd.ms-excel.sheet.binary.macroEnabled.main")), TableReadCodes.FileBinaryWorkbook);
        Assert.Equal("This is a binary Excel workbook (.xlsb). Save it as .xlsx or CSV.", msg);
    }

    [Fact]
    public void Strict_ByNamespace_AndByRelationshipType()
    {
        var strictWorkbook = "<?xml version=\"1.0\"?><workbook xmlns=\"http://purl.oclc.org/ooxml/spreadsheetml/main\"><sheets/></workbook>";
        Assert.Equal(TableReadCodes.FileStrictXml, T.Read(Good(b => b.WorkbookXmlOverride = strictWorkbook)).Failure!.Code);
        var strictRels = "<?xml version=\"1.0\"?><Relationships xmlns=\"" + PkgRelNs + "\"><Relationship Id=\"rId1\" Type=\"http://purl.oclc.org/ooxml/officeDocument/relationships/officeDocument\" Target=\"xl/workbook.xml\"/></Relationships>";
        var msg = T.Fails(T.Read(Good(b => b.RootRelsOverride = strictRels)), TableReadCodes.FileStrictXml);
        Assert.Equal("This workbook is saved as Strict Open XML. Save it as a standard Excel Workbook (.xlsx).", msg);
    }

    [Fact]
    public void Ole2Xls_AndOle2Encrypted()
    {
        var ole = new byte[] { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1 }.Concat(new byte[4096]).ToArray();
        var xls = T.Fails(T.Read(ole), TableReadCodes.FileLegacyXls);
        Assert.Equal("This is an old Excel file (.xls). Save it as .xlsx or CSV and try again.", xls);
        var enc = ole.Concat(Encoding.Unicode.GetBytes("EncryptedPackage")).Concat(new byte[100]).ToArray();
        var msg = T.Fails(T.Read(enc), TableReadCodes.FileEncrypted);
        Assert.Equal("This workbook is password-protected. Remove the password, save it and try again.", msg);
    }

    [Fact]
    public void ZipEntryEncryptedFlag_InAWorkbook_IsEncrypted()
    {
        var z = RawZipBuilder.FromValidXlsx(Good());
        z.Entries.First(e => e.Name == "xl/worksheets/sheet1.xml").Flags = 0x0001;
        Assert.Equal(TableReadCodes.FileEncrypted, T.Read(z.Build()).Failure!.Code);
    }

    [Fact]
    public void EmptyZip_IsInvalid_AndPdfPngJpeg_AreNotATable()
    {
        var emptyZip = new byte[22];
        emptyZip[0] = 0x50; emptyZip[1] = 0x4B; emptyZip[2] = 5; emptyZip[3] = 6;
        Assert.Equal(TableReadCodes.FileInvalid, T.Read(emptyZip).Failure!.Code);
        var pdf = T.Fails(T.Read(Encoding.ASCII.GetBytes("%PDF-1.7\n1 0 obj")), TableReadCodes.FileNotATable);
        Assert.Equal("This file is not a CSV or Excel file (it is a PDF/image/JSON result).", pdf);
        Assert.Equal(TableReadCodes.FileNotATable, T.Read(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0 }).Failure!.Code);
        Assert.Equal(TableReadCodes.FileNotATable, T.Read(new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0 }).Failure!.Code);
    }

    [Fact]
    public void FileTooLarge_IsRefusedBeforeParsing_WithSizeInMb()
    {
        var big = new byte[17 * 1024 * 1024 + 1];
        var msg = T.Fails(T.Read(big), TableReadCodes.FileTooLarge);
        Assert.Equal("The file is 17.0 MB; this step reads files up to 16 MB.", msg);
    }

    // ---- TF-C08 XML hardening ----

    [Fact]
    public void BillionLaughs_Unsafe_NoExpansion()
    {
        long before = GC.GetAllocatedBytesForCurrentThread();
        var outcome = T.Read(HostileFixtures.Get("BillionLaughs"));
        long delta = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(TableReadCodes.FileUnsafe, outcome.Failure!.Code);
        Assert.True(delta < 16 * 1024 * 1024, "allocated " + delta);
    }

    [Fact]
    public void ExternalEntity_And_ExternalDtd_AreUnsafe()
    {
        string sheetBody = "<worksheet xmlns=\"" + Main + "\"><sheetData><row r=\"1\"><c r=\"A1\" t=\"inlineStr\"><is><t>&xxe;</t></is></c></row></sheetData></worksheet>";
        var xxe = "<?xml version=\"1.0\"?><!DOCTYPE d [<!ENTITY xxe SYSTEM \"file:///c:/windows/win.ini\">]>" + sheetBody;
        var dtd = "<?xml version=\"1.0\"?><!DOCTYPE d SYSTEM \"http://127.0.0.1:9/evil.dtd\">" + sheetBody.Replace("&xxe;", "x");
        Assert.Equal(TableReadCodes.FileUnsafe, T.Read(new TestXlsxBuilder().AddSheet("S", xxe).Build()).Failure!.Code);
        Assert.Equal(TableReadCodes.FileUnsafe, T.Read(new TestXlsxBuilder().AddSheet("S", dtd).Build()).Failure!.Code);
    }

    [Fact]
    public void XmlSettings_AreHardened()
    {
        var s = SafeXml.Settings(1000);
        Assert.Equal(DtdProcessing.Prohibit, s.DtdProcessing);
        Assert.Equal(1024, s.MaxCharactersFromEntities);
        Assert.Equal(1000, s.MaxCharactersInDocument);
        Assert.True(s.CheckCharacters);
        Assert.True(s.IgnoreProcessingInstructions);
        Assert.True(s.IgnoreComments);
        Assert.True(s.CloseInput);
    }

    [Theory]
    [InlineData("content-types")]
    [InlineData("workbook")]
    [InlineData("root-rels")]
    [InlineData("workbook-rels")]
    [InlineData("styles")]
    [InlineData("shared-strings")]
    [InlineData("sheet")]
    public void DoctypeInEveryPart_IsUnsafe(string part)
    {
        const string dt = "<!DOCTYPE x [<!ENTITY e \"v\">]>";
        string Inject(string xml) => xml.Replace("?>", "?>" + dt);
        var b = new TestXlsxBuilder();
        b.SharedStrings.Add("s");
        b.AddSheet("S", Inject(TextSheet(new[] { new[] { "a" }, new[] { "1" } })));
        if (part == "sheet") { }
        else
        {
            b.Sheets.Clear();
            b.AddSheet("S", TextSheet(new[] { new[] { "a" }, new[] { "1" } }));
        }
        var built = b.Build();
        var z = RawZipBuilder.FromValidXlsx(built);
        string target = part switch
        {
            "content-types" => "[Content_Types].xml", "workbook" => "xl/workbook.xml", "root-rels" => "_rels/.rels", "workbook-rels" => "xl/_rels/workbook.xml.rels",
            "styles" => "xl/styles.xml", "shared-strings" => "xl/sharedStrings.xml", _ => "xl/worksheets/sheet1.xml"
        };
        if (part != "sheet")
        {
            var e = z.Entries.First(x => x.Name == target);
            string xml = DecodeEntry(e);
            if (!xml.Contains("?>")) xml = "<?xml version=\"1.0\"?>" + xml;
            var patched = Encoding.UTF8.GetBytes(Inject(xml));
            var d = RawZipBuilder.Deflate(patched);
            e.Data = d; e.CentralCompressed = e.LocalCompressed = (ulong)d.Length; e.CentralUncompressed = e.LocalUncompressed = (ulong)patched.Length;
        }
        var outcome = T.Read(z.Build());
        Assert.Equal(TableReadCodes.FileUnsafe, outcome.Failure!.Code);
    }

    private static string DecodeEntry(RawZipBuilder.Entry e)
    {
        using var ms = new MemoryStream(e.Data);
        using var d = new System.IO.Compression.DeflateStream(ms, System.IO.Compression.CompressionMode.Decompress);
        using var o = new MemoryStream();
        d.CopyTo(o);
        return Encoding.UTF8.GetString(o.ToArray());
    }

    [Fact]
    public void ProcessingInstructionAndComment_AreIgnored()
    {
        var sheet = "<?xml version=\"1.0\"?><?pi data?><worksheet xmlns=\"" + Main + "\"><!-- note --><sheetData><?pi2 x?>" +
            Row(1, Inline("A1", "a")) + Row(2, Inline("A2", "v")) + "</sheetData></worksheet>";
        Assert.Equal("v", T.Grid(T.Domain(new TestXlsxBuilder().AddSheet("S", sheet).Build()))[0][0]);
    }

    [Fact]
    public void InvalidXmlCharacters_AreInvalid_NotCrashes()
    {
        var sheet = "<?xml version=\"1.0\"?><worksheet xmlns=\"" + Main + "\"><sheetData>" + Row(1, C("A1", "inlineStr", inner: "<is><t>a&#x1;b</t></is>")) + "</sheetData></worksheet>";
        Assert.Equal(TableReadCodes.FileInvalid, T.Read(new TestXlsxBuilder().AddSheet("S", sheet).Build()).Failure!.Code);
        var broken = "<?xml version=\"1.0\"?><worksheet xmlns=\"" + Main + "\"><sheetData><row r=\"1\">";
        Assert.Equal(TableReadCodes.FileInvalid, T.Read(new TestXlsxBuilder().AddSheet("S", broken).Build()).Failure!.Code);
    }

    // ---- TF-C09 shared strings ----

    [Fact]
    public void SharedStrings_Over200000_Unsafe()
    {
        Assert.Equal(TableReadCodes.FileUnsafe, T.Read(HostileFixtures.Get("SharedStrings200001")).Failure!.Code);
    }

    [Fact]
    public void SharedStrings_Over8MChars_Unsafe()
    {
        Assert.Equal(TableReadCodes.FileUnsafe, T.Read(HostileFixtures.Get("SharedStrings8MChars")).Failure!.Code);
    }

    [Fact]
    public void SharedStrings_UniqueCountMaxInt_NoPreallocation()
    {
        string xml = "<?xml version=\"1.0\"?><sst xmlns=\"" + Main + "\" count=\"2147483647\" uniqueCount=\"2147483647\"><si><t>a</t></si><si><t>b</t></si></sst>";
        using var xr = SafeXml.Create(new MemoryStream(Encoding.UTF8.GetBytes(xml)), 1 << 20);
        long before = GC.GetAllocatedBytesForCurrentThread();
        var table = SharedStringTable.Parse(xr);
        long delta = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(2, table.Count);
        Assert.True(delta < 4 * 1024 * 1024, "allocated " + delta);
    }

    [Fact]
    public void SharedString_LongString_MakesTheCellTooLong_AndBoundaryIsAllowed()
    {
        string Build(int len)
        {
            var b = new TestXlsxBuilder();
            b.Shared("h"); b.Shared(HostileFixtures.Random(len, 5));
            b.AddSheet("S", SheetXml(Row(1, C("A1", "s", "0")), Row(2, C("A2", "s", "1"))));
            return Convert.ToBase64String(b.Build());
        }
        var ok = T.Domain(Convert.FromBase64String(Build(32767)));
        Assert.Equal(32767, T.Grid(ok)[0][0]!.Length);
        var bad = T.Fails(T.Domain(Convert.FromBase64String(Build(32768))), TableReadCodes.CellTooLong);
        Assert.Equal("Cell A2 is longer than 32,767 characters.", bad);
    }

    [Fact]
    public void SharedString_IndexOutOfRange_IsInvalid()
    {
        var b = new TestXlsxBuilder();
        b.Shared("h");
        b.AddSheet("S", SheetXml(Row(1, C("A1", "s", "0")), Row(2, C("A2", "s", "5"))));
        Assert.Equal(TableReadCodes.FileInvalid, T.Read(b.Build()).Failure!.Code);
    }

    // ---- TF-C10 styles and number formats ----

    [Theory]
    [InlineData("yyyy-mm-dd", true)]
    [InlineData("dd/mm/yy", true)]
    [InlineData("m/d/yy", true)]
    [InlineData("h:mm AM/PM", true)]
    [InlineData("hh:mm:ss", true)]
    [InlineData("d [h]:mm", true)]
    [InlineData("[$-409]d-mmm-yy", true)]
    [InlineData("[h]:mm:ss", false)]
    [InlineData("[mm]:ss", false)]
    [InlineData("[h]:mm", false)]
    [InlineData("0.00 \"days\"", false)]
    [InlineData("0 \\d", false)]
    [InlineData("\"yy\"0", false)]
    [InlineData("[Red]0.00", false)]
    [InlineData("[$-409]0.00", false)]
    [InlineData("#,##0_);[Red](#,##0)", false)]
    [InlineData("0.00E+00", false)]
    [InlineData("General", false)]
    [InlineData("0%", false)]
    public void NumberFormat_BuiltInAndCustomDates_ElapsedQuotedEscaped(string code, bool expected)
    {
        Assert.Equal(expected, NumberFormatClassifier.IsDateFormatCode(code));
    }

    [Theory]
    [InlineData(14, true)]
    [InlineData(22, true)]
    [InlineData(45, true)]
    [InlineData(47, true)]
    [InlineData(0, false)]
    [InlineData(13, false)]
    [InlineData(23, false)]
    [InlineData(44, false)]
    public void NumberFormat_BuiltInIds(int id, bool expected) => Assert.Equal(expected, NumberFormatClassifier.IsBuiltInDate(id));

    [Fact]
    public void Styles_OverlongCode_Invalid()
    {
        string styles = "<?xml version=\"1.0\"?><styleSheet xmlns=\"" + Main + "\"><numFmts><numFmt numFmtId=\"164\" formatCode=\"" + new string('d', 256) + "\"/></numFmts><cellXfs><xf numFmtId=\"164\"/></cellXfs></styleSheet>";
        var bytes = Good(b => b.StylesXml = styles);
        Assert.Equal(TableReadCodes.FileInvalid, T.Read(bytes).Failure!.Code);
    }

    [Fact]
    public void Styles_CellXfsFlood_And_NumFmtsFlood_Unsafe()
    {
        var xfs = new StringBuilder("<?xml version=\"1.0\"?><styleSheet xmlns=\"" + Main + "\"><cellXfs>");
        for (int i = 0; i < 65_001; i++) xfs.Append("<xf numFmtId=\"").Append(i % 1000).Append("\"/>");
        xfs.Append("</cellXfs></styleSheet>");
        Assert.Equal(TableReadCodes.FileUnsafe, T.Read(Good(b => b.StylesXml = xfs.ToString())).Failure!.Code);

        var fmts = new StringBuilder("<?xml version=\"1.0\"?><styleSheet xmlns=\"" + Main + "\"><numFmts>");
        for (int i = 0; i < 1001; i++) fmts.Append("<numFmt numFmtId=\"").Append(164 + i).Append("\" formatCode=\"0\"/>");
        fmts.Append("</numFmts></styleSheet>");
        Assert.Equal(TableReadCodes.FileUnsafe, T.Read(Good(b => b.StylesXml = fmts.ToString())).Failure!.Code);
    }

    [Fact]
    public void Styles_Exactly65000Xfs_AreAccepted()
    {
        var xfs = new StringBuilder("<?xml version=\"1.0\"?><styleSheet xmlns=\"" + Main + "\"><cellXfs>");
        for (int i = 0; i < 65_000; i++) xfs.Append("<xf numFmtId=\"").Append(i % 1000).Append("\"/>");
        xfs.Append("</cellXfs></styleSheet>");
        Assert.True(T.Read(Good(b => b.StylesXml = xfs.ToString())).Succeeded);
    }

    [Fact]
    public void StyleIndexOutOfRange_IsInvalid()
    {
        var sheet = SheetXml(Row(1, Inline("A1", "a")), Row(2, N("A2", "1", 99)));
        Assert.Equal(TableReadCodes.FileInvalid, T.Read(new TestXlsxBuilder().AddSheet("S", sheet).Build()).Failure!.Code);
    }

    // ---- TF-C11 cells, rows, columns ----

    [Fact]
    public void Cell32768_TooLong_AndBoundary()
    {
        var bad = T.Fails(T.Read(HostileFixtures.Get("Cell32768")), TableReadCodes.CellTooLong);
        Assert.Equal("Cell A2 is longer than 32,767 characters.", bad);
        var ok = T.Read(T.Xlsx(new[] { "a" }, new[] { HostileFixtures.Random(32767, 2) }), new TableReadOptions { MaxRows = 5 });
        Assert.True(ok.Succeeded, ok.Failure?.Code);
    }

    [Fact]
    public void Column201_And_200Columns()
    {
        Assert.Equal(TableReadCodes.TableTooManyColumns, T.Read(HostileFixtures.Get("Columns201")).Failure!.Code);
        var ok = T.Domain(T.Xlsx(Enumerable.Range(0, 200).Select(i => "h" + i).ToArray(), Enumerable.Range(0, 200).Select(i => "v" + i).ToArray()));
        Assert.Equal(200, ok.Columns.Count);
        var dataWide = T.Xlsx(new[] { "a", "b" }, Enumerable.Range(0, 201).Select(i => "v" + i).ToArray());
        var msg = T.Fails(T.Domain(dataWide), TableReadCodes.RowColumnCount);
        Assert.Equal("Row 2 has more than 200 columns; the header has 2.", msg);
    }

    [Fact]
    public void CellBeyondXFD_And_RowBeyondLimit_Invalid()
    {
        Assert.Equal(TableReadCodes.FileInvalid, T.Read(new TestXlsxBuilder().AddSheet("S", SheetXml(Row(1, "<c r=\"XFE1\" t=\"inlineStr\"><is><t>x</t></is></c>"))).Build()).Failure!.Code);
        Assert.Equal(TableReadCodes.FileInvalid, T.Read(new TestXlsxBuilder().AddSheet("S", SheetXml("<row r=\"1048577\"><c r=\"A1048577\"/></row>")).Build()).Failure!.Code);
        Assert.Equal(TableReadCodes.FileInvalid, T.Read(new TestXlsxBuilder().AddSheet("S", SheetXml(Row(1, Inline("A1", "x")).Replace("A1", "A2"))).Build()).Failure!.Code);
    }

    [Fact]
    public void DuplicateOrDescendingRefs_Invalid()
    {
        Assert.Equal(TableReadCodes.FileInvalid, T.Read(new TestXlsxBuilder().AddSheet("S", SheetXml(Row(1, Inline("B1", "x"), Inline("A1", "y")))).Build()).Failure!.Code);
        Assert.Equal(TableReadCodes.FileInvalid, T.Read(new TestXlsxBuilder().AddSheet("S", SheetXml(Row(1, Inline("A1", "x"), Inline("A1", "y")))).Build()).Failure!.Code);
        Assert.Equal(TableReadCodes.FileInvalid, T.Read(new TestXlsxBuilder().AddSheet("S", SheetXml(Row(1, Inline("A1", "h")), Row(3, Inline("A3", "x")), Row(2, Inline("A2", "y")))).Build()).Failure!.Code);
        Assert.Equal(TableReadCodes.FileInvalid, T.Read(new TestXlsxBuilder().AddSheet("S", SheetXml(Row(1, Inline("A1", "h")), Row(2, Inline("A2", "x")), Row(2, Inline("A2", "y")))).Build()).Failure!.Code);
    }

    [Fact]
    public void RowJumpTo1048576_NoAllocation()
    {
        var bytes = new TestXlsxBuilder().AddSheet("S", SheetXml(Row(1, Inline("A1", "h")), Row(1048576, Inline("A1048576", "last")))).Build();
        long before = GC.GetAllocatedBytesForCurrentThread();
        var r = T.Domain(bytes);
        long delta = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(1048576, r.Rows[0].RowNumber);
        Assert.True(delta < 8 * 1024 * 1024, "allocated " + delta);
    }

    [Fact]
    public void RowJumpTo1048576_WithEmptyRowsKept_StopsAtTheScanCap()
    {
        var bytes = new TestXlsxBuilder().AddSheet("S", SheetXml(Row(1, Inline("A1", "h")), Row(1048576, Inline("A1048576", "last")))).Build();
        var o = new TableReadOptions { SkipEmptyRows = false, MaxRows = 500, IfMoreRows = TableIfMoreRows.TakeFirst };
        var r = T.Domain(bytes, o);
        Assert.True(r.Succeeded);
        Assert.True(r.Truncated);
        Assert.Equal(500, r.Rows.Count);
        var failing = T.Domain(bytes, new TableReadOptions { SkipEmptyRows = false });
        Assert.Equal(TableReadCodes.TableTooManyRows, failing.Failure!.Code);
    }

    [Fact]
    public void Rows100001Empty_TooManyRows()
    {
        Assert.Equal(TableReadCodes.TableTooManyRows, T.Read(HostileFixtures.Get("EmptyRows100001")).Failure!.Code);
    }

    [Fact]
    public void StopsAtMaxRowsPlusOne_SheetNotReadToTheEnd()
    {
        var sb = new StringBuilder();
        sb.Append(Row(1, Inline("A1", "h")));
        for (int i = 2; i <= 20_000; i++) sb.Append(Row(i, Inline("A" + i, HostileFixtures.Random(40, i))));
        var bytes = new TestXlsxBuilder().AddSheet("S", SheetXml(sb.ToString())).Build();
        var o = new TableReadOptions { MaxRows = 3, IfMoreRows = TableIfMoreRows.TakeFirst };
        var src = XlsxTableSource.Open(bytes, o, CancellationToken.None);
        var r = TableAssembler.Assemble(src, o);
        Assert.Equal(3, r.Rows.Count);
        Assert.True(r.Truncated);
        var sheet = src.Package.Streams.Last();
        Assert.True(sheet.ActualBytes < 200_000, "read " + sheet.ActualBytes);
    }

    [Fact]
    public void DimensionSpansAndCols_NeverSizeAnything()
    {
        var sheet = "<?xml version=\"1.0\"?><worksheet xmlns=\"" + Main + "\"><dimension ref=\"A1:XFD1048576\"/><cols><col min=\"1\" max=\"16384\" width=\"9\"/></cols><sheetData>" +
            "<row r=\"1\" spans=\"1:16384\">" + Inline("A1", "h") + "</row><row r=\"2\" spans=\"1:16384\">" + Inline("A2", "v") + "</row></sheetData></worksheet>";
        long before = GC.GetAllocatedBytesForCurrentThread();
        var r = T.Domain(new TestXlsxBuilder().AddSheet("S", sheet).Build());
        Assert.Equal("v", T.Grid(r)[0][0]);
        Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < 8 * 1024 * 1024);
    }

    [Fact]
    public void ExcelDeclaredNumberTypeUnknown_AndBadBoolean_AreHandled()
    {
        Assert.Equal(TableReadCodes.FileInvalid, T.Read(new TestXlsxBuilder().AddSheet("S", SheetXml(Row(1, Inline("A1", "h")), Row(2, C("A2", "zz", "1")))).Build()).Failure!.Code);
        var bad = T.Fails(T.Domain(new TestXlsxBuilder().AddSheet("S", SheetXml(Row(1, Inline("A1", "h")), Row(2, C("A2", "b", "maybe")))).Build()), TableReadCodes.CellTypeMismatch);
        Assert.Contains("'maybe'", bad);
    }
}
