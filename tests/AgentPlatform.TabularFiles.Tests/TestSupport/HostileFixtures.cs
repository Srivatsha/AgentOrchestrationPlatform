// File: HostileFixtures.cs
// Purpose: the hostile corpus of the tabular file tests (TF-C26, SE-T23), generated in code once per test run (large fixtures are cached) and shared by the
// individual defence tests and the allocation-bound corpus test (TF-C15). Every fixture is built with TestXlsxBuilder or RawZipBuilder; none is a committed file.
using System.Text;
using static AgentPlatform.TabularFiles.Tests.TestXlsxBuilder;

namespace AgentPlatform.TabularFiles.Tests;

/// <summary>Named hostile fixtures.</summary>
internal static class HostileFixtures
{
    private static readonly Dictionary<string, Lazy<byte[]>> Items = new();

    static HostileFixtures()
    {
        Items["EntryFlood250k"] = new Lazy<byte[]>(() => CentralFlood(250_000));
        Items["EntryFlood1001"] = new Lazy<byte[]>(() => EntryFlood(1001));
        Items["HonestBomb"] = new Lazy<byte[]>(() => Bomb(honest: true));
        Items["LyingBomb"] = new Lazy<byte[]>(() => Bomb(honest: false));
        Items["SharedStrings200001"] = new Lazy<byte[]>(SharedStrings200001);
        Items["SharedStrings8MChars"] = new Lazy<byte[]>(SharedStrings8MChars);
        Items["Cell32768"] = new Lazy<byte[]>(() => T.Xlsx(new[] { "a" }, new[] { Random(32768, 1) }));
        Items["Columns201"] = new Lazy<byte[]>(() => T.Xlsx(Enumerable.Range(0, 201).Select(i => "h" + i).ToArray(), Enumerable.Range(0, 201).Select(i => "v" + i).ToArray()));
        Items["EmptyRows100001"] = new Lazy<byte[]>(EmptyRows);
        Items["BillionLaughs"] = new Lazy<byte[]>(BillionLaughs);
        Items["CsvUnterminatedQuote"] = new Lazy<byte[]>(() => T.Utf8("a,b\n1,2\n\"" + new string('x', 2_000_000)));
        Items["CsvMillionDelimiters"] = new Lazy<byte[]>(() => T.Utf8(string.Concat(Enumerable.Repeat("a,", 400_000)) + "\n1\n"));
        Items["CsvRecord1MiB"] = new Lazy<byte[]>(() => T.Utf8("a\n" + new string('x', 1024 * 1024 + 10) + "\n"));
        Items["CsvEmptyRows100001"] = new Lazy<byte[]>(() => T.Utf8("a\n" + new string('\n', 100_001)));
        Items["Utf16NoBomNul"] = new Lazy<byte[]>(() => Encoding.Unicode.GetBytes("a,b\n1,2\n"));
    }

    /// <summary>The fixture names.</summary>
    public static IEnumerable<string> Names => Items.Keys;

    /// <summary>The theory data of the corpus.</summary>
    public static IEnumerable<object[]> Corpus => Items.Keys.Select(k => new object[] { k });

    /// <summary>Gets a fixture by name (generated once).</summary>
    public static byte[] Get(string name) => Items[name].Value;

    /// <summary>Pseudo-random printable text (incompressible enough to stay under the ratio cap).</summary>
    public static string Random(int length, int seed)
    {
        var rnd = new System.Random(seed);
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789";
        var sb = new StringBuilder(length);
        for (int i = 0; i < length; i++) sb.Append(alphabet[rnd.Next(alphabet.Length)]);
        return sb.ToString();
    }

    /// <summary>A zip with many tiny stored entries (the central-directory flood).</summary>
    public static byte[] EntryFlood(int count)
    {
        var z = new RawZipBuilder();
        for (int i = 0; i < count; i++) z.AddStored("p" + i, Array.Empty<byte>());
        return z.Build();
    }

    /// <summary>A zip of about 13 MB made of one local entry and a flood of central headers that all point at it (the end record count wraps).</summary>
    public static byte[] CentralFlood(int count)
    {
        using var ms = new MemoryStream();
        var local = new byte[30];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(local, 0x04034B50);
        ms.Write(local);
        long cdStart = ms.Position;
        for (int i = 0; i < count; i++)
        {
            byte[] name = Encoding.ASCII.GetBytes(i.ToString("x"));
            var h = new byte[46];
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(h, 0x02014B50);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(h.AsSpan(28), (ushort)name.Length);
            ms.Write(h); ms.Write(name);
        }
        long cdSize = ms.Position - cdStart;
        var eocd = new byte[22];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(eocd, 0x06054B50);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(eocd.AsSpan(8), (ushort)(count & 0xFFFF));
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(eocd.AsSpan(10), (ushort)(count & 0xFFFF));
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(eocd.AsSpan(12), (uint)cdSize);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(eocd.AsSpan(16), (uint)cdStart);
        ms.Write(eocd);
        return ms.ToArray();
    }

    /// <summary>A workbook whose sheet part inflates to far more than its size. honest: the central sizes tell the truth (the pre-scan refuses);
    /// lying: the central and local headers claim 1 KiB while the deflate stream really inflates to about 60 MiB.</summary>
    public static byte[] Bomb(bool honest)
    {
        var good = new TestXlsxBuilder().AddSheet("S", SheetXml(Row(1, Inline("A1", "a")))).Build();
        var z = RawZipBuilder.FromValidXlsx(good);
        var prefix = Encoding.UTF8.GetBytes("<?xml version=\"1.0\"?><worksheet xmlns=\"" + Main + "\"><extLst>");
        var sheet = z.Entries.First(e => e.Name == "xl/worksheets/sheet1.xml");
        var suffix = Encoding.UTF8.GetBytes("</extLst><sheetData><row r=\"1\"><c r=\"A1\" t=\"inlineStr\"><is><t>a</t></is></c></row></sheetData></worksheet>");
        var data = RawZipBuilder.DeflateRepeated(Encoding.ASCII.GetBytes("<a/>"), 60L * 1024 * 1024, prefix, suffix);
        sheet.Data = data;
        sheet.CentralCompressed = (ulong)data.Length;
        sheet.LocalCompressed = (ulong)data.Length;
        sheet.CentralUncompressed = honest ? 60UL * 1024 * 1024 : 1024;
        sheet.LocalUncompressed = honest ? 60UL * 1024 * 1024 : 1024;
        return z.Build();
    }

    /// <summary>A workbook with 200,001 shared strings.</summary>
    public static byte[] SharedStrings200001()
    {
        var sb = new StringBuilder("<?xml version=\"1.0\"?><sst xmlns=\"" + Main + "\">");
        for (int i = 0; i < 200_001; i++) sb.Append("<si><t>").Append(i).Append("</t></si>");
        sb.Append("</sst>");
        var b = new TestXlsxBuilder { SharedStringsXmlOverride = sb.ToString() };
        b.SharedStrings.Add("x");
        return b.AddSheet("S", SheetXml(Row(1, C("A1", "s", "0")))).Build();
    }

    /// <summary>A workbook whose shared strings total more than 8,000,000 characters (250 strings of 32,767 characters).</summary>
    public static byte[] SharedStrings8MChars()
    {
        var sb = new StringBuilder("<?xml version=\"1.0\"?><sst xmlns=\"" + Main + "\">");
        for (int i = 0; i < 250; i++) sb.Append("<si><t>").Append(Random(32767, i)).Append("</t></si>");
        sb.Append("</sst>");
        var b = new TestXlsxBuilder { SharedStringsXmlOverride = sb.ToString() };
        b.SharedStrings.Add("x");
        return b.AddSheet("S", SheetXml(Row(1, C("A1", "s", "0")))).Build();
    }

    /// <summary>A header row followed by 100,000 empty row elements.</summary>
    public static byte[] EmptyRows()
    {
        var sb = new StringBuilder("<?xml version=\"1.0\"?><worksheet xmlns=\"" + Main + "\"><sheetData>");
        sb.Append(Row(1, Inline("A1", "h")));
        for (int i = 2; i <= 100_001; i++) sb.Append("<row r=\"").Append(i).Append("\"/>");
        sb.Append("</sheetData></worksheet>");
        return new TestXlsxBuilder().AddSheet("S", sb.ToString()).Build();
    }

    /// <summary>A sheet with a billion-laughs DOCTYPE.</summary>
    public static byte[] BillionLaughs()
    {
        var sheet = "<?xml version=\"1.0\"?><!DOCTYPE lolz [<!ENTITY lol \"lol\"><!ENTITY lol2 \"&lol;&lol;&lol;&lol;&lol;&lol;&lol;&lol;&lol;&lol;\">" +
            "<!ENTITY lol3 \"&lol2;&lol2;&lol2;&lol2;&lol2;&lol2;&lol2;&lol2;&lol2;&lol2;\">]><worksheet xmlns=\"" + Main + "\"><sheetData><row r=\"1\"><c r=\"A1\" t=\"inlineStr\"><is><t>&lol3;</t></is></c></row></sheetData></worksheet>";
        return new TestXlsxBuilder().AddSheet("S", sheet).Build();
    }
}
