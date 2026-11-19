// File: TestPdfBuilder.cs
// A small, hand-written, library-independent PDF writer for the document-reading tests (build-pdf-document-reading). The PdfPig adapter is therefore tested
// against bytes it did not produce. It writes classic PDF 1.4 files: a catalog, a page tree, a standard Helvetica font, positioned text per page, an
// optional image-only page (a 1x1 image, so the page has no text layer), an optional Info dictionary, optional Flate compression of content streams, an
// optional RC4 128-bit encryption (standard security handler, revision 3, written from the PDF 1.7 specification: algorithms 2, 3 and 5), and extra raw
// objects and catalog/page entries so hostile content (JavaScript actions, embedded files, link and launch actions) can be placed in a document.
// No fixture file is committed: every document the tests use is generated in memory by this class.

using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace AgentPlatform.AgentRunner.Tests.Documents;

/// <summary>One positioned run of text.</summary>
/// <param name="X">Left position in points.</param>
/// <param name="Y">Baseline position in points (larger is higher).</param>
/// <param name="Text">The text: ASCII, plus Latin-1 letters and the euro sign (written as WinAnsi bytes, so a Helvetica font shows them).</param>
/// <param name="Size">Font size in points.</param>
internal sealed record TextItem(double X, double Y, string Text, double Size = 12);

/// <summary>One page: positioned text, or an image-only page.</summary>
/// <param name="Items">The text runs (ignored for an image-only page).</param>
/// <param name="ImageOnly">True for a page that shows a picture and has no text.</param>
/// <param name="RawContent">When set, these bytes are the page content stream as is, already Flate-compressed (used for a decompression bomb).</param>
internal sealed record PageSpec(IReadOnlyList<TextItem> Items, bool ImageOnly = false, byte[]? RawContent = null);

/// <summary>Options of a generated document.</summary>
internal sealed class PdfBuildOptions
{
    /// <summary>Compress content streams with Flate.</summary>
    public bool Compress { get; init; }

    /// <summary>Info title, or null.</summary>
    public string? Title { get; init; }

    /// <summary>Info author, or null.</summary>
    public string? Author { get; init; }

    /// <summary>Info producer, or null.</summary>
    public string? Producer { get; init; }

    /// <summary>Info creation date text, or null.</summary>
    public string? Created { get; init; }

    /// <summary>When set, the document is RC4-128 encrypted with this user password (an empty string is a document anyone can open).</summary>
    public string? UserPassword { get; init; }

    /// <summary>Owner password used for encryption.</summary>
    public string OwnerPassword { get; init; } = "owner-secret";

    /// <summary>Raw entries added to the catalog dictionary (for example an OpenAction).</summary>
    public string CatalogExtra { get; init; } = string.Empty;

    /// <summary>Raw entries added to the first page dictionary (for example /Annots or /AA).</summary>
    public string FirstPageExtra { get; init; } = string.Empty;

    /// <summary>Extra objects with explicit numbers (100 or more): the dictionary text and an optional stream.</summary>
    public IReadOnlyDictionary<int, (string Dictionary, byte[]? Stream)> ExtraObjects { get; init; } = new Dictionary<int, (string, byte[]?)>();
}

/// <summary>Writes minimal PDF files.</summary>
internal static class TestPdfBuilder
{
    private static readonly byte[] Padding =
    {
        0x28, 0xBF, 0x4E, 0x5E, 0x4E, 0x75, 0x8A, 0x41, 0x64, 0x00, 0x4E, 0x56, 0xFF, 0xFA, 0x01, 0x08,
        0x2E, 0x2E, 0x00, 0xB6, 0xD0, 0x68, 0x3E, 0x80, 0x2F, 0x0C, 0xA9, 0xFE, 0x64, 0x53, 0x69, 0x7A
    };

    private static readonly byte[] FileId = Enumerable.Range(1, 16).Select(i => (byte)(i * 7)).ToArray();

    /// <summary>A one-page invoice-like document: a title, a table of three line items and a total.</summary>
    /// <param name="options">Build options.</param>
    /// <returns>The PDF bytes.</returns>
    public static byte[] Invoice(PdfBuildOptions? options = null) => Build(new[] { InvoicePage() }, options);

    /// <summary>The page of <see cref="Invoice"/>.</summary>
    /// <returns>The page.</returns>
    public static PageSpec InvoicePage() => new(new[]
    {
        new TextItem(72, 740, "Invoice INV-1001 from Acme Supplies Ltd"),
        new TextItem(72, 700, "Item"), new TextItem(300, 700, "Qty"), new TextItem(400, 700, "Price"),
        new TextItem(72, 680, "Widget"), new TextItem(300, 680, "10"), new TextItem(400, 680, "5.00"),
        new TextItem(72, 660, "Gadget"), new TextItem(300, 660, "2"), new TextItem(400, 660, "12.50"),
        new TextItem(72, 640, "Gizmo"), new TextItem(300, 640, "1"), new TextItem(400, 640, "99.99"),
        new TextItem(72, 600, "Total due: 174.99 USD")
    });

    /// <summary>A page with one line of text.</summary>
    /// <param name="text">The text.</param>
    /// <returns>The page.</returns>
    public static PageSpec TextPage(string text) => new(new[] { new TextItem(72, 700, text) });

    /// <summary>An image-only page (a scan).</summary>
    /// <returns>The page.</returns>
    public static PageSpec ScannedPage() => new(Array.Empty<TextItem>(), ImageOnly: true);

    /// <summary>Builds a document.</summary>
    /// <param name="pages">The pages.</param>
    /// <param name="options">Build options, or null for plain defaults.</param>
    /// <returns>The PDF bytes.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Number the objects: 1 catalog, 2 page tree, 3 font, 4 info, then three per page (page, content, image), then the caller's extras.
    /// 2. Render each object body; content streams are optionally Flate-compressed, and every stream is RC4-encrypted when encryption is on.
    /// 3. Write the header, the objects with their offsets, the cross-reference table and the trailer (with /Encrypt and /ID when encrypted).
    /// </remarks>
    public static byte[] Build(IReadOnlyList<PageSpec> pages, PdfBuildOptions? options = null)
    {
        options ??= new PdfBuildOptions();
        var bodies = new SortedDictionary<int, (string Dictionary, byte[]? Stream)>();
        var kids = new StringBuilder();
        for (var i = 0; i < pages.Count; i++)
        {
            var pageNumber = 5 + (i * 3);
            kids.Append(pageNumber).Append(" 0 R ");
            var content = ContentOf(pages[i]);
            var contentBytes = pages[i].RawContent ?? WinAnsi(content);
            var filter = pages[i].RawContent is null ? string.Empty : " /Filter /FlateDecode";
            if (options.Compress && pages[i].RawContent is null)
            {
                contentBytes = Deflate(contentBytes);
                filter = " /Filter /FlateDecode";
            }

            var extra = i == 0 ? options.FirstPageExtra : string.Empty;
            bodies[pageNumber] = ($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents {pageNumber + 1} 0 R /Resources << /Font << /F1 3 0 R >> /XObject << /Im0 {pageNumber + 2} 0 R >> >> {extra} >>", null);
            bodies[pageNumber + 1] = ($"<<{filter} >>", contentBytes);
            bodies[pageNumber + 2] = ("<< /Type /XObject /Subtype /Image /Width 1 /Height 1 /ColorSpace /DeviceGray /BitsPerComponent 8 >>", new byte[] { 0x80 });
        }

        var encrypt = options.UserPassword is not null;
        var infoRef = options.Title is not null || options.Author is not null || options.Producer is not null || options.Created is not null ? " /Info 4 0 R" : string.Empty;
        bodies[1] = ($"<< /Type /Catalog /Pages 2 0 R {options.CatalogExtra} >>", null);
        bodies[2] = ($"<< /Type /Pages /Kids [{kids}] /Count {pages.Count} >>", null);
        bodies[3] = ("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>", null);
        if (infoRef.Length > 0)
        {
            var info = new StringBuilder("<< ");
            AppendInfo(info, "Title", options.Title);
            AppendInfo(info, "Author", options.Author);
            AppendInfo(info, "Producer", options.Producer);
            AppendInfo(info, "CreationDate", options.Created);
            bodies[4] = (info.Append(">>").ToString(), null);
        }

        foreach (var (number, body) in options.ExtraObjects)
        {
            bodies[number] = body;
        }

        byte[]? key = null;
        var encryptDictionary = string.Empty;
        if (encrypt)
        {
            var owner = ComputeO(options.UserPassword!, options.OwnerPassword);
            key = ComputeKey(options.UserPassword!, owner, -4);
            var user = ComputeU(key);
            encryptDictionary = $"<< /Filter /Standard /V 2 /R 3 /Length 128 /P -4 /O <{Convert.ToHexString(owner)}> /U <{Convert.ToHexString(user)}> >>";
        }

        var max = bodies.Keys.Max();
        var encryptNumber = encrypt ? max + 1 : 0;
        using var output = new MemoryStream();
        Write(output, "%PDF-1.4\n%âãÏÓ\n");
        var offsets = new Dictionary<int, long>();
        foreach (var (number, body) in bodies)
        {
            offsets[number] = output.Length;
            var stream = body.Stream;
            if (stream is not null && key is not null)
            {
                stream = Rc4(ObjectKey(key, number), stream);
            }

            Write(output, $"{number} 0 obj\n");
            if (stream is null)
            {
                Write(output, body.Dictionary + "\n");
            }
            else
            {
                var dictionary = body.Dictionary.TrimEnd();
                dictionary = dictionary[..^2].TrimEnd() + $" /Length {stream.Length} >>";
                Write(output, dictionary + "\nstream\n");
                output.Write(stream);
                Write(output, "\nendstream\n");
            }

            Write(output, "endobj\n");
        }

        if (encrypt)
        {
            offsets[encryptNumber] = output.Length;
            Write(output, $"{encryptNumber} 0 obj\n{encryptDictionary}\nendobj\n");
        }

        var last = encrypt ? encryptNumber : max;
        var xref = output.Length;
        Write(output, $"xref\n0 {last + 1}\n0000000000 65535 f \n");
        for (var n = 1; n <= last; n++)
        {
            Write(output, offsets.TryGetValue(n, out var offset) ? $"{offset:D10} 00000 n \n" : "0000000000 65535 f \n");
        }

        var idHex = Convert.ToHexString(FileId);
        Write(output, $"trailer\n<< /Size {last + 1} /Root 1 0 R{infoRef}{(encrypt ? $" /Encrypt {encryptNumber} 0 R /ID [<{idHex}> <{idHex}>]" : string.Empty)} >>\nstartxref\n{xref}\n%%EOF\n");
        return output.ToArray();
    }

    /// <summary>Compresses bytes with zlib (the PDF FlateDecode format).</summary>
    /// <param name="data">The bytes.</param>
    /// <returns>The zlib stream.</returns>
    public static byte[] Deflate(byte[] data)
    {
        using var output = new MemoryStream();
        using (var zlib = new ZLibStream(output, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            zlib.Write(data);
        }

        return output.ToArray();
    }

    /// <summary>Builds a decompression bomb: a one-page document whose content stream is a small Flate stream that inflates to <paramref name="inflatedBytes"/> bytes of spaces.</summary>
    /// <param name="inflatedBytes">The inflated size.</param>
    /// <returns>The PDF bytes (small).</returns>
    public static byte[] Bomb(long inflatedBytes)
    {
        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            var chunk = Enumerable.Repeat((byte)' ', 1024 * 1024).ToArray();
            for (long written = 0; written < inflatedBytes; written += chunk.Length)
            {
                zlib.Write(chunk, 0, (int)Math.Min(chunk.Length, inflatedBytes - written));
            }
        }

        return Build(new[] { new PageSpec(Array.Empty<TextItem>(), RawContent: compressed.ToArray()) });
    }

    private static void AppendInfo(StringBuilder info, string key, string? value)
    {
        if (value is not null)
        {
            info.Append('/').Append(key).Append(" (").Append(value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("(", "\\(", StringComparison.Ordinal).Replace(")", "\\)", StringComparison.Ordinal)).Append(") ");
        }
    }

    private static string ContentOf(PageSpec page)
    {
        if (page.ImageOnly)
        {
            return "q 200 0 0 200 100 500 cm /Im0 Do Q\n";
        }

        var builder = new StringBuilder();
        foreach (var item in page.Items)
        {
            var escaped = item.Text.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("(", "\\(", StringComparison.Ordinal).Replace(")", "\\)", StringComparison.Ordinal);
            builder.Append(FormattableString.Invariant($"BT /F1 {item.Size} Tf {item.X} {item.Y} Td ({escaped}) Tj ET\n"));
        }

        return builder.ToString();
    }

    /// <summary>Encodes text as WinAnsi (Latin-1 plus the euro sign at 0x80); anything else becomes a question mark.</summary>
    /// <param name="text">The text.</param>
    /// <returns>The bytes.</returns>
    private static byte[] WinAnsi(string text) => text.Select(c => c == '€' ? (byte)0x80 : c < 256 ? (byte)c : (byte)'?').ToArray();

    private static void Write(Stream stream, string text) => stream.Write(Encoding.Latin1.GetBytes(text));

    // ---- RC4 128-bit, standard security handler revision 3 (PDF 1.7, 7.6.3) ----

    private static byte[] Pad(string password)
    {
        var bytes = Encoding.Latin1.GetBytes(password);
        var padded = new byte[32];
        Array.Copy(bytes, padded, Math.Min(32, bytes.Length));
        Array.Copy(Padding, 0, padded, Math.Min(32, bytes.Length), 32 - Math.Min(32, bytes.Length));
        return padded;
    }

    private static byte[] ComputeO(string user, string owner)
    {
        var hash = MD5.HashData(Pad(owner));
        for (var i = 0; i < 50; i++)
        {
            hash = MD5.HashData(hash);
        }

        var key = hash[..16];
        var value = Rc4(key, Pad(user));
        for (var i = 1; i <= 19; i++)
        {
            value = Rc4(key.Select(b => (byte)(b ^ i)).ToArray(), value);
        }

        return value;
    }

    private static byte[] ComputeKey(string user, byte[] owner, int permissions)
    {
        var input = Pad(user).Concat(owner).Concat(BitConverter.GetBytes(permissions)).Concat(FileId).ToArray();
        var hash = MD5.HashData(input);
        for (var i = 0; i < 50; i++)
        {
            hash = MD5.HashData(hash[..16]);
        }

        return hash[..16];
    }

    private static byte[] ComputeU(byte[] key)
    {
        var hash = MD5.HashData(Padding.Concat(FileId).ToArray());
        var value = Rc4(key, hash);
        for (var i = 1; i <= 19; i++)
        {
            value = Rc4(key.Select(b => (byte)(b ^ i)).ToArray(), value);
        }

        return value.Concat(new byte[16]).ToArray();
    }

    private static byte[] ObjectKey(byte[] key, int objectNumber)
    {
        var input = key.Concat(new[] { (byte)objectNumber, (byte)(objectNumber >> 8), (byte)(objectNumber >> 16), (byte)0, (byte)0 }).ToArray();
        return MD5.HashData(input)[..Math.Min(key.Length + 5, 16)];
    }

    private static byte[] Rc4(byte[] key, byte[] data)
    {
        var s = Enumerable.Range(0, 256).Select(i => (byte)i).ToArray();
        var j = 0;
        for (var i = 0; i < 256; i++)
        {
            j = (j + s[i] + key[i % key.Length]) & 255;
            (s[i], s[j]) = (s[j], s[i]);
        }

        var output = new byte[data.Length];
        int a = 0, b = 0;
        for (var n = 0; n < data.Length; n++)
        {
            a = (a + 1) & 255;
            b = (b + s[a]) & 255;
            (s[a], s[b]) = (s[b], s[a]);
            output[n] = (byte)(data[n] ^ s[(s[a] + s[b]) & 255]);
        }

        return output;
    }
}
