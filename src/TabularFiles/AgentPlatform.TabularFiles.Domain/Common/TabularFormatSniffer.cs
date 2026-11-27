// File: TabularFormatSniffer.cs
// Component: TabularFiles.Domain (build-tabular-file-reading, slice T1).
// Purpose: decides what the bytes are (TF-C03, SE-T11): OLE2 first (a linear byte search for the UTF-16LE name "EncryptedPackage" separates a
// password-protected workbook from an old .xls; there is NO compound-file parser), then zip, then known non-table signatures, else CSV.
// Rules: pure, linear, looks at the bytes only.

namespace AgentPlatform.TabularFiles.Domain;

/// <summary>What the bytes of a file look like.</summary>
public enum SniffedKind
{
    /// <summary>Text, read as CSV.</summary>
    Csv,
    /// <summary>A zip: the xlsx path.</summary>
    Xlsx,
    /// <summary>An empty zip archive (PK 05 06): not readable.</summary>
    EmptyZip,
    /// <summary>OLE2 container without an encrypted package: an old .xls.</summary>
    LegacyXls,
    /// <summary>OLE2 container holding an EncryptedPackage stream: a password-protected workbook.</summary>
    EncryptedOle2,
    /// <summary>A PDF or image.</summary>
    NotATable
}

/// <summary>Format sniffing.</summary>
public static class TabularFormatSniffer
{
    private static readonly byte[] Ole2 = { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1 };
    private static readonly byte[] EncryptedPackageUtf16 = System.Text.Encoding.Unicode.GetBytes("EncryptedPackage");

    /// <summary>
    /// Classifies the content.
    /// Steps: 1) OLE2 signature, then a linear search for "EncryptedPackage" in UTF-16LE; 2) zip local header or empty-archive marker; 3) %PDF- within the
    /// first 1,024 bytes, PNG, JPEG, TIFF and GIF signatures; 4) everything else, including an empty file, is CSV.
    /// </summary>
    /// <param name="content">The file bytes.</param>
    /// <returns>The kind.</returns>
    public static SniffedKind Sniff(ReadOnlySpan<byte> content)
    {
        if (content.StartsWith(Ole2))
            return content.IndexOf(EncryptedPackageUtf16) >= 0 ? SniffedKind.EncryptedOle2 : SniffedKind.LegacyXls;
        if (content.Length >= 4 && content[0] == 0x50 && content[1] == 0x4B)
        {
            if (content[2] == 0x03 && content[3] == 0x04) return SniffedKind.Xlsx;
            if (content[2] == 0x05 && content[3] == 0x06) return SniffedKind.EmptyZip;
            if (content[2] == 0x07 && content[3] == 0x08) return SniffedKind.Xlsx;
        }
        var head = content.Length > 1024 ? content.Slice(0, 1024) : content;
        if (head.IndexOf("%PDF-"u8) >= 0) return SniffedKind.NotATable;
        if (content.StartsWith(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A })) return SniffedKind.NotATable;
        if (content.StartsWith(new byte[] { 0xFF, 0xD8, 0xFF })) return SniffedKind.NotATable;
        if (content.StartsWith(new byte[] { 0x49, 0x49, 0x2A, 0x00 }) || content.StartsWith(new byte[] { 0x4D, 0x4D, 0x00, 0x2A })) return SniffedKind.NotATable;
        if (content.StartsWith("GIF8"u8)) return SniffedKind.NotATable;
        return SniffedKind.Csv;
    }
}
