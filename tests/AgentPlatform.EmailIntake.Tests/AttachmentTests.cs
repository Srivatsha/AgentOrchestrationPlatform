// File: AttachmentTests.cs
// Tests of the attachment allow-list (EI-C22, EI-C23, EI-C25) and the XLSX central-directory inspector (EI-C24). Archives are built in memory with the BCL; the
// encrypted-entry case flips the general purpose bit in the archive bytes because the BCL cannot write encrypted entries.

using System.IO.Compression;
using System.Text;
using AgentPlatform.EmailIntake.Domain;
using Xunit;

namespace AgentPlatform.EmailIntake.Tests;

/// <summary>EI-C22, EI-C23, EI-C25: classification.</summary>
public sealed class AttachmentClassifierTests
{
    /// <summary>A minimal PDF.</summary>
    internal static readonly byte[] Pdf = Encoding.ASCII.GetBytes("%PDF-1.4\n1 0 obj<<>>endobj\ntrailer<<>>\n%%EOF\n");

    /// <summary>A PNG header.</summary>
    internal static readonly byte[] Png = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13 };

    /// <summary>A Windows executable header.</summary>
    internal static readonly byte[] Exe = Encoding.ASCII.GetBytes("MZ\u0090\0\u0003\0\0\0This program cannot be run in DOS mode.");

    /// <summary>EI-C22: the matrix of the threat model.</summary>
    [Fact]
    public void Matrix()
    {
        var classifier = new AttachmentClassifier();
        Assert.Equal(AttachmentRefusalCodes.TypeNotAllowed, classifier.Classify(Exe, "invoice.pdf", "application/pdf").RefusalCode); // exe renamed .pdf
        Assert.Equal(AttachmentRefusalCodes.TypeMismatch, classifier.Classify(Pdf, "scan.png", "image/png").RefusalCode); // PDF named .png
        Assert.Equal(AttachmentRefusalCodes.TypeMismatch, classifier.Classify(Pdf, "scan.pdf", "image/png").RefusalCode); // PDF declared image/png
        var octet = classifier.Classify(Pdf, "scan.pdf", "application/octet-stream"); // undeclared PDF accepted
        Assert.True(octet.Accepted);
        Assert.Equal("application/pdf", octet.CanonicalContentType);
        var polyglot = new byte[] { 0x50, 0x4B, 0x03, 0x04 }.Concat(Pdf).ToArray(); // ZIP header with a PDF header inside
        Assert.Equal(AttachmentRefusalCodes.TypeMismatch, classifier.Classify(polyglot, "x.pdf", null).RefusalCode);
        Assert.True(classifier.Classify(Encoding.UTF8.GetBytes("a,b\n1,2\n"), "lines.csv", "text/csv").Accepted);
        Assert.Equal("image/png", classifier.Classify(Png, "logo.PNG", null).CanonicalContentType);
    }

    /// <summary>EI-C23: each magic-byte rule.</summary>
    [Fact]
    public void MagicBytes()
    {
        Assert.Equal(AttachmentKind.Pdf, AttachmentClassifier.Sniff(new byte[500].Concat(Pdf).ToArray()).Kind); // %PDF- within 1,024 bytes
        Assert.Equal(AttachmentKind.Unknown, AttachmentClassifier.Sniff(new byte[2000].Concat(Pdf).ToArray()).Kind); // too far in (NUL bytes: not CSV)
        Assert.Equal(AttachmentKind.Png, AttachmentClassifier.Sniff(Png).Kind);
        Assert.Equal(AttachmentKind.Jpeg, AttachmentClassifier.Sniff(new byte[] { 0xFF, 0xD8, 0xFF, 0xE0 }).Kind);
        Assert.Equal(AttachmentKind.Tiff, AttachmentClassifier.Sniff(new byte[] { 0x49, 0x49, 0x2A, 0x00 }).Kind);
        Assert.Equal(AttachmentKind.Tiff, AttachmentClassifier.Sniff(new byte[] { 0x4D, 0x4D, 0x00, 0x2A }).Kind);
        Assert.Equal(AttachmentKind.Csv, AttachmentClassifier.Sniff(new byte[] { 0xEF, 0xBB, 0xBF, (byte)'a', (byte)',', (byte)'b' }).Kind);
        Assert.Equal(AttachmentKind.Unknown, AttachmentClassifier.Sniff(new byte[] { (byte)'a', 0, (byte)'b' }).Kind); // NUL: not CSV
        Assert.Equal(AttachmentKind.Unknown, AttachmentClassifier.Sniff(new byte[] { 0xC3, 0x28 }).Kind); // invalid UTF-8: not CSV
        Assert.Equal(AttachmentKind.Xlsx, AttachmentClassifier.Sniff(XlsxInspectorTests.Workbook()).Kind);
    }

    /// <summary>EI-C25: an attachment over the per-attachment cap is refused before sniffing; the cap never exceeds 15 MiB.</summary>
    [Fact]
    public void Oversize_Refused()
    {
        var classifier = new AttachmentClassifier(maxBytes: long.MaxValue);
        var big = new byte[IntakeLimits.MaxAttachmentBytes + 1];
        Pdf.CopyTo(big, 0);
        Assert.Equal(AttachmentRefusalCodes.AttachmentTooLarge, classifier.Classify(big, "big.pdf", null).RefusalCode);
    }

    /// <summary>The allow-list text: unknown names ignored, empty means the defaults.</summary>
    [Fact]
    public void AllowList()
    {
        Assert.Equal(new HashSet<AttachmentKind> { AttachmentKind.Pdf }, AttachmentClassifier.ParseAllowList("pdf, nonsense"));
        Assert.Same(AttachmentClassifier.DefaultAllowed, AttachmentClassifier.ParseAllowList(" "));
        Assert.Equal(AttachmentRefusalCodes.TypeNotAllowed, new AttachmentClassifier(AttachmentClassifier.ParseAllowList("pdf")).Classify(Png, "a.png", null).RefusalCode);
    }
}

/// <summary>EI-C24: XLSX inspection by central directory.</summary>
public sealed class XlsxInspectorTests
{
    /// <summary>Builds a minimal valid workbook archive, optionally with extra entries.</summary>
    /// <param name="extra">Extra entries (name, content).</param>
    /// <returns>The archive bytes.</returns>
    internal static byte[] Workbook(params (string Name, byte[] Content)[] extra)
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            Add(archive, "[Content_Types].xml", Encoding.UTF8.GetBytes("<Types/>"));
            Add(archive, "xl/workbook.xml", Encoding.UTF8.GetBytes("<workbook/>"));
            foreach (var (name, content) in extra)
            {
                Add(archive, name, content);
            }
        }

        return stream.ToArray();
    }

    /// <summary>EI-C24: a valid workbook passes.</summary>
    [Fact]
    public void ValidWorkbook_Accepted() => Assert.Null(XlsxInspector.Inspect(Workbook()));

    /// <summary>EI-C24: a highly compressed entry (zip bomb style) is refused by its declared ratio without inflating anything.</summary>
    [Fact]
    public void ZipBomb_RefusedWithoutInflating()
    {
        var bomb = Workbook(("xl/worksheets/sheet1.xml", new byte[8 * 1024 * 1024]));
        Assert.True(bomb.Length < 200_000);
        Assert.Equal(AttachmentRefusalCodes.ArchiveRefused, XlsxInspector.Inspect(bomb));
    }

    /// <summary>EI-C24: a VBA project is a macro workbook.</summary>
    [Fact]
    public void MacroWorkbook_Refused() => Assert.Equal(AttachmentRefusalCodes.MacroWorkbook, XlsxInspector.Inspect(Workbook(("xl/vbaProject.bin", new byte[] { 1, 2, 3 }))));

    /// <summary>EI-C24: traversal, absolute and backslash entry names are refused.</summary>
    [Fact]
    public void TraversalEntry_Refused()
    {
        Assert.Equal(AttachmentRefusalCodes.ArchiveRefused, XlsxInspector.Inspect(Workbook(("../evil.xml", new byte[] { 1 }))));
        Assert.Equal(AttachmentRefusalCodes.ArchiveRefused, XlsxInspector.Inspect(Workbook(("/abs.xml", new byte[] { 1 }))));
        Assert.Equal(AttachmentRefusalCodes.ArchiveRefused, XlsxInspector.Inspect(Workbook(("xl\\back.xml", new byte[] { 1 }))));
    }

    /// <summary>EI-C24: an entry flagged encrypted is refused.</summary>
    [Fact]
    public void EncryptedEntry_Refused()
    {
        var bytes = Workbook();
        var flipped = 0;
        for (var i = 0; i + 8 < bytes.Length; i++)
        {
            if (bytes[i] == 0x50 && bytes[i + 1] == 0x4B && bytes[i + 2] == 0x01 && bytes[i + 3] == 0x02)
            {
                bytes[i + 8] |= 0x01; // central directory general purpose flag, bit 0
                flipped++;
            }
            else if (bytes[i] == 0x50 && bytes[i + 1] == 0x4B && bytes[i + 2] == 0x03 && bytes[i + 3] == 0x04)
            {
                bytes[i + 6] |= 0x01; // local header general purpose flag, bit 0
            }
        }

        Assert.True(flipped > 0);
        Assert.Equal(AttachmentRefusalCodes.ArchiveRefused, XlsxInspector.Inspect(bytes));
    }

    /// <summary>Missing workbook parts and garbage are refused.</summary>
    [Fact]
    public void NotAWorkbook_Refused()
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            Add(archive, "readme.txt", new byte[] { 1 });
        }

        Assert.Equal(AttachmentRefusalCodes.ArchiveRefused, XlsxInspector.Inspect(stream.ToArray()));
        Assert.Equal(AttachmentRefusalCodes.ArchiveRefused, XlsxInspector.Inspect(new byte[] { 0x50, 0x4B, 0x03, 0x04, 9, 9, 9 }));
    }

    /// <summary>Adds one entry.</summary>
    private static void Add(ZipArchive archive, string name, byte[] content)
    {
        var entry = archive.CreateEntry(name, CompressionLevel.Optimal);
        using var s = entry.Open();
        s.Write(content);
    }
}
