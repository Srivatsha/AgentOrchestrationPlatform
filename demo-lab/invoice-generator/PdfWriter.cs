// File: PdfWriter.cs. A tiny dependency-free PDF 1.4 writer: A4 pages, text in the standard Helvetica, Helvetica-Bold and
// Courier fonts (WinAnsi, not embedded), lines and rectangles, plus full-page 1-bit images (used for the scanned, image-only
// invoice). Enough for fake invoices; text stays extractable except on image pages, which carry no text operators at all.
using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace AgentPlatform.DemoLab.InvoiceGenerator;

/// <summary>The three standard fonts available to the writer.</summary>
public enum PdfFont { Regular = 1, Bold = 2, Mono = 3 }

/// <summary>Horizontal anchor of drawn text.</summary>
public enum Align { Left, Right, Center }

/// <summary>Approximate Helvetica metrics used for right and centre alignment.</summary>
public static class PdfMetrics
{
    // Advance widths (1/1000 em) for ASCII 32..126, Helvetica and Helvetica-Bold.
    private static readonly int[] Regular =
    {
        278, 278, 355, 556, 556, 889, 667, 191, 333, 333, 389, 584, 278, 333, 278, 278, 556, 556, 556, 556, 556, 556, 556, 556, 556, 556, 278, 278, 584, 584, 584, 556,
        1015, 667, 667, 722, 722, 667, 611, 778, 722, 278, 500, 667, 556, 833, 722, 778, 667, 778, 722, 667, 611, 722, 667, 944, 667, 667, 611, 278, 278, 278, 469, 556,
        333, 556, 556, 500, 556, 556, 278, 556, 556, 222, 222, 500, 222, 833, 556, 556, 556, 556, 333, 500, 278, 556, 500, 722, 500, 500, 500, 334, 260, 334, 584,
    };
    private static readonly int[] Bold =
    {
        278, 333, 474, 556, 556, 889, 722, 238, 333, 333, 389, 584, 278, 333, 278, 278, 556, 556, 556, 556, 556, 556, 556, 556, 556, 556, 333, 333, 584, 584, 584, 611,
        975, 722, 722, 722, 722, 667, 611, 778, 722, 278, 556, 722, 611, 833, 722, 778, 667, 778, 722, 667, 611, 722, 667, 944, 667, 667, 611, 333, 278, 333, 584, 556,
        333, 556, 611, 556, 611, 556, 333, 611, 611, 278, 278, 556, 278, 889, 611, 611, 611, 611, 389, 556, 333, 611, 556, 778, 556, 556, 500, 389, 280, 389, 584,
    };

    /// <summary>Width in points of a string at a font size.</summary>
    public static double Width(PdfFont font, string text, double size)
    {
        double units = 0;
        foreach (var ch in text)
            units += font == PdfFont.Mono ? 600 : ch is >= ' ' and <= '~' ? (font == PdfFont.Bold ? Bold : Regular)[ch - ' '] : 556;
        return units * size / 1000.0;
    }
}

/// <summary>One A4 page; coordinates are points measured from the top-left corner.</summary>
public sealed class PdfPage
{
    /// <summary>Page width in points.</summary>
    public const double Width = 595;
    /// <summary>Page height in points.</summary>
    public const double Height = 842;
    // Graphics (fills, rules, boxes) in call order. Drawn first so text always sits on top of fills.
    internal StringBuilder Content { get; } = new();
    // Text operations, collected and written in visual reading order by RenderContent.
    private readonly List<(double Y, double X, int Seq, string Op)> _texts = new();

    private static string F(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);

    /// <summary>
    /// Draws one string with its baseline at y, as a single text operation (one Tj per cell or phrase).
    /// Steps: shrink the font size when maxWidth is given and the text would be wider (never clip or change the text),
    /// compute the left x from the alignment and approximate width, build a BT/ET block with the font, size and grey
    /// level and the string escaped for a PDF literal, and queue it. Queued text is emitted later, sorted top to bottom
    /// then left to right, so the extraction order equals the visual reading order whatever order the template calls in.
    /// </summary>
    public void Text(double x, double y, double size, PdfFont font, string text, Align align = Align.Left, double gray = 0, double maxWidth = 0)
    {
        var w = PdfMetrics.Width(font, text, size);
        if (maxWidth > 0 && w > maxWidth) { size = Math.Round(size * maxWidth / w, 2); w = PdfMetrics.Width(font, text, size); }
        var left = align == Align.Left ? x : align == Align.Right ? x - w : x - w / 2;
        var op = new StringBuilder().Append(F(gray)).Append(" g BT /F").Append((int)font).Append(' ').Append(F(size)).Append(" Tf ")
               .Append(F(left)).Append(' ').Append(F(Height - y)).Append(" Td (").Append(Escape(text)).Append(") Tj ET\n").ToString();
        _texts.Add((Math.Round(y, 1), left, _texts.Count, op));
    }

    /// <summary>
    /// Returns the page content stream: graphics first, then every text operation in reading order.
    /// Steps: order the queued text by baseline (top first), then left x, then call order, and append it to the graphics.
    /// </summary>
    internal string RenderContent()
    {
        var sb = new StringBuilder(Content.ToString());
        foreach (var t in _texts.OrderBy(t => t.Y).ThenBy(t => t.X).ThenBy(t => t.Seq)) sb.Append(t.Op);
        return sb.ToString();
    }

    /// <summary>The full-page image on this page (1 bit per pixel, 1 = white, rows padded to whole bytes), or null.</summary>
    internal (int Width, int Height, byte[] Bits)? PageImage { get; private set; }

    /// <summary>
    /// Fills the whole page with a 1-bit grey image (a "scan"). The page then holds no text operators.
    /// Steps: remember the bitmap (it is written as a Flate-compressed image XObject when the document is saved) and append a
    /// graphics command that scales the unit image to the page size.
    /// </summary>
    public void Image(int widthPx, int heightPx, byte[] bits)
    {
        PageImage = (widthPx, heightPx, bits);
        Content.Append("q ").Append(F(Width)).Append(" 0 0 ").Append(F(Height)).Append(" 0 0 cm /Im1 Do Q\n");
    }

    /// <summary>Draws a straight line with the given width and grey level.</summary>
    public void Line(double x1, double y1, double x2, double y2, double width = 0.5, double gray = 0, bool dashed = false)
    {
        Content.Append(F(gray)).Append(" G ").Append(F(width)).Append(" w ").Append(dashed ? "[3 3] 0 d " : "[] 0 d ")
               .Append(F(x1)).Append(' ').Append(F(Height - y1)).Append(" m ").Append(F(x2)).Append(' ').Append(F(Height - y2)).Append(" l S\n");
    }

    /// <summary>Draws a rectangle outline with its top-left corner at (x, y).</summary>
    public void Rect(double x, double y, double w, double h, double lineWidth = 0.5, double gray = 0)
    {
        Content.Append(F(gray)).Append(" G ").Append(F(lineWidth)).Append(" w ").Append(F(x)).Append(' ').Append(F(Height - y - h)).Append(' ')
               .Append(F(w)).Append(' ').Append(F(h)).Append(" re S\n");
    }

    /// <summary>Fills a rectangle with a grey level (0 black .. 1 white).</summary>
    public void FillRect(double x, double y, double w, double h, double gray)
    {
        Content.Append(F(gray)).Append(" g ").Append(F(x)).Append(' ').Append(F(Height - y - h)).Append(' ').Append(F(w)).Append(' ').Append(F(h)).Append(" re f\n");
    }

    /// <summary>Escapes a string for a PDF literal: backslash, parentheses and non-ASCII bytes (Latin-1 octal).</summary>
    private static string Escape(string s)
    {
        var sb = new StringBuilder();
        foreach (var ch in s)
        {
            if (ch is '\\' or '(' or ')') sb.Append('\\').Append(ch);
            else if (ch is < ' ' or > '~') sb.Append('\\').Append(Convert.ToString((int)(ch > 255 ? '?' : ch), 8).PadLeft(3, '0'));
            else sb.Append(ch);
        }
        return sb.ToString();
    }
}

/// <summary>A PDF document made of A4 pages.</summary>
public sealed class PdfDocument
{
    private readonly List<PdfPage> _pages = new();

    /// <summary>Adds and returns a new blank page.</summary>
    public PdfPage AddPage() { var p = new PdfPage(); _pages.Add(p); return p; }

    /// <summary>
    /// Serialises the document.
    /// Steps: object 1 catalog, 2 page tree, 3-5 the fonts, then a page and content-stream object per page, then one image
    /// object per image page (numbered after all pages); record each object's byte offset; write the cross-reference table and
    /// trailer. The file is written as Latin-1 (pure ASCII except the compressed image data).
    /// </summary>
    public byte[] Save()
    {
        var latin1 = Encoding.Latin1;
        using var ms = new MemoryStream();
        var offsets = new List<long>();
        void Write(string s) { var b = latin1.GetBytes(s); ms.Write(b, 0, b.Length); }
        void Obj(string body) { offsets.Add(ms.Position); Write($"{offsets.Count} 0 obj\n{body}\nendobj\n"); }

        Write("%PDF-1.4\n");
        var kids = string.Join(" ", _pages.Select((_, i) => $"{6 + i * 2} 0 R"));
        Obj("<< /Type /Catalog /Pages 2 0 R >>");
        Obj($"<< /Type /Pages /Kids [{kids}] /Count {_pages.Count} >>");
        Obj("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>");
        Obj("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold /Encoding /WinAnsiEncoding >>");
        Obj("<< /Type /Font /Subtype /Type1 /BaseFont /Courier /Encoding /WinAnsiEncoding >>");
        var nextImage = 6 + _pages.Count * 2;
        var images = new List<(int Width, int Height, byte[] Bits)>();
        for (var i = 0; i < _pages.Count; i++)
        {
            var xobject = "";
            if (_pages[i].PageImage is { } img) { xobject = $" /XObject << /Im1 {nextImage + images.Count} 0 R >>"; images.Add(img); }
            Obj($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << /Font << /F1 3 0 R /F2 4 0 R /F3 5 0 R >>{xobject} >> /Contents {7 + i * 2} 0 R >>");
            var content = _pages[i].RenderContent();
            Obj($"<< /Length {latin1.GetByteCount(content)} >>\nstream\n{content}endstream");
        }
        foreach (var (w, h, bits) in images)
        {
            using var packed = new MemoryStream();
            using (var z = new ZLibStream(packed, CompressionLevel.Optimal, leaveOpen: true)) z.Write(bits, 0, bits.Length);
            var data = latin1.GetString(packed.ToArray());
            Obj($"<< /Type /XObject /Subtype /Image /Width {w} /Height {h} /ColorSpace /DeviceGray /BitsPerComponent 1 /Filter /FlateDecode /Length {packed.Length} >>\nstream\n{data}\nendstream");
        }
        var xref = ms.Position;
        Write($"xref\n0 {offsets.Count + 1}\n0000000000 65535 f \n");
        foreach (var o in offsets) Write($"{o:D10} 00000 n \n");
        Write($"trailer\n<< /Size {offsets.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return ms.ToArray();
    }
}
