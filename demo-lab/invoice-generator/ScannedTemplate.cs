// File: ScannedTemplate.cs. The "scanned invoice" layout: the invoice is rasterised in-process with a tiny built-in 5x7 bitmap
// font (upper case only) onto a 1-bit canvas and embedded in the PDF as a single image. The page has no text layer at all (no
// text operators in the content stream), so a text extractor must report that the document needs OCR. No imaging library is used.
using System.Globalization;

namespace AgentPlatform.DemoLab.InvoiceGenerator;

/// <summary>A 5x7 bitmap font for the characters an invoice needs (upper case letters, digits and common punctuation).</summary>
internal static class BitmapFont
{
    /// <summary>Glyph rows: the first character is the key, then a space, then seven 5-character rows separated by '/'.</summary>
    private static readonly string[] Table =
    {
        "A .###./#...#/#...#/#####/#...#/#...#/#...#", "B ####./#...#/#...#/####./#...#/#...#/####.",
        "C .###./#...#/#..../#..../#..../#...#/.###.", "D ####./#...#/#...#/#...#/#...#/#...#/####.",
        "E #####/#..../#..../####./#..../#..../#####", "F #####/#..../#..../####./#..../#..../#....",
        "G .###./#...#/#..../#.###/#...#/#...#/.####", "H #...#/#...#/#...#/#####/#...#/#...#/#...#",
        "I .###./..#../..#../..#../..#../..#../.###.", "J ..###/...#./...#./...#./...#./#..#./.##..",
        "K #...#/#..#./#.#../##.../#.#../#..#./#...#", "L #..../#..../#..../#..../#..../#..../#####",
        "M #...#/##.##/#.#.#/#.#.#/#...#/#...#/#...#", "N #...#/##..#/#.#.#/#..##/#...#/#...#/#...#",
        "O .###./#...#/#...#/#...#/#...#/#...#/.###.", "P ####./#...#/#...#/####./#..../#..../#....",
        "Q .###./#...#/#...#/#...#/#.#.#/#..#./.##.#", "R ####./#...#/#...#/####./#.#../#..#./#...#",
        "S .####/#..../#..../.###./....#/....#/####.", "T #####/..#../..#../..#../..#../..#../..#..",
        "U #...#/#...#/#...#/#...#/#...#/#...#/.###.", "V #...#/#...#/#...#/#...#/#...#/.#.#./..#..",
        "W #...#/#...#/#...#/#.#.#/#.#.#/##.##/#...#", "X #...#/#...#/.#.#./..#../.#.#./#...#/#...#",
        "Y #...#/#...#/.#.#./..#../..#../..#../..#..", "Z #####/....#/...#./..#../.#.../#..../#####",
        "0 .###./#...#/#..##/#.#.#/##..#/#...#/.###.", "1 ..#../.##../..#../..#../..#../..#../.###.",
        "2 .###./#...#/....#/...#./..#../.#.../#####", "3 ####./....#/....#/.###./....#/....#/####.",
        "4 ...#./..##./.#.#./#..#./#####/...#./...#.", "5 #####/#..../####./....#/....#/#...#/.###.",
        "6 ..##./.#.../#..../####./#...#/#...#/.###.", "7 #####/....#/...#./..#../.#.../.#.../.#...",
        "8 .###./#...#/#...#/.###./#...#/#...#/.###.", "9 .###./#...#/#...#/.####/....#/...#./.##..",
        "  ...../...../...../...../...../...../.....", ". ...../...../...../...../...../.##../.##..",
        ", ...../...../...../...../.##../..#../.#...", "- ...../...../...../#####/...../...../.....",
        ": ...../.##../.##../...../.##../.##../.....", "/ ....#/....#/...#./..#../.#.../#..../#....",
        "# .#.#./.#.#./#####/.#.#./#####/.#.#./.#.#.", "( ...#./..#../.#.../.#.../.#.../..#../...#.",
        ") .#.../..#../...#./...#./...#./..#../.#...", "+ ...../..#../..#../#####/..#../..#../.....",
        "% ##..#/##..#/...#./..#../.#.../#..##/#..##", "& .##../#..#./#.#../.#.../#.#.#/#..#./.##.#",
        "@ .###./#...#/#.###/#.#.#/#.##./#..../.####", "_ ...../...../...../...../...../...../#####",
        "? .###./#...#/....#/...#./..#../...../..#..", "' ..#../..#../.#.../...../...../...../.....",
        "= ...../...../#####/...../#####/...../.....",
    };

    private static readonly Dictionary<char, string[]> Glyphs = Table.ToDictionary(t => t[0], t => t[2..].Split('/'));

    /// <summary>Width of one character cell in font pixels (5 wide plus 1 spacing).</summary>
    public const int Advance = 6;

    /// <summary>Height of a glyph in font pixels.</summary>
    public const int Height = 7;

    /// <summary>Returns the seven rows of a character (lower case is shown as upper case, unknown characters as '?').</summary>
    public static string[] Rows(char c) =>
        Glyphs.TryGetValue(char.ToUpperInvariant(c), out var g) ? g : Glyphs['?'];
}

/// <summary>A 1-bit drawing surface (white background, black ink) that packs to the PDF image layout.</summary>
internal sealed class BitmapCanvas
{
    private readonly bool[] _ink;

    /// <summary>Width in pixels.</summary>
    public int Width { get; }
    /// <summary>Height in pixels.</summary>
    public int Height { get; }

    /// <summary>Creates a blank white canvas.</summary>
    public BitmapCanvas(int width, int height) { Width = width; Height = height; _ink = new bool[width * height]; }

    /// <summary>Sets one pixel black when it lies on the canvas.</summary>
    public void Dot(int x, int y) { if (x >= 0 && y >= 0 && x < Width && y < Height) _ink[y * Width + x] = true; }

    /// <summary>Draws a filled rectangle of ink.</summary>
    public void Fill(int x, int y, int w, int h)
    {
        for (var j = y; j < y + h; j++) for (var i = x; i < x + w; i++) Dot(i, j);
    }

    /// <summary>
    /// Draws text with its top-left at (x, y), each font pixel drawn as a scale-by-scale block.
    /// Steps: for every character copy its glyph rows, advance one cell per character (6 font pixels).
    /// </summary>
    public void Text(int x, int y, int scale, string text, bool bold = false)
    {
        foreach (var ch in text)
        {
            var rows = BitmapFont.Rows(ch);
            for (var r = 0; r < rows.Length; r++)
                for (var c = 0; c < rows[r].Length; c++)
                    if (rows[r][c] == '#') { Fill(x + c * scale, y + r * scale, scale + (bold ? 1 : 0), scale); }
            x += BitmapFont.Advance * scale;
        }
    }

    /// <summary>Pixel width of a string at a scale.</summary>
    public static int WidthOf(string text, int scale) => text.Length * BitmapFont.Advance * scale;

    /// <summary>
    /// Packs the canvas to 1 bit per pixel, rows padded to whole bytes, with 1 meaning white (PDF DeviceGray).
    /// Steps: start every byte as all white (0xFF), clear the bit of every inked pixel.
    /// </summary>
    public byte[] ToBits()
    {
        var stride = (Width + 7) / 8;
        var bytes = new byte[stride * Height];
        Array.Fill(bytes, (byte)0xFF);
        for (var y = 0; y < Height; y++)
            for (var x = 0; x < Width; x++)
                if (_ink[y * Width + x]) bytes[y * stride + x / 8] &= (byte)~(0x80 >> (x % 8));
        return bytes;
    }
}

/// <summary>Template 4: a scanned, image-only invoice (no text layer). Used only for the scanned case type.</summary>
public sealed class ScannedTemplate : IInvoiceTemplate
{
    /// <summary>Pixels per PDF point (the scan is 2x the page size, about 144 dpi).</summary>
    private const int Dpi = 2;

    /// <inheritdoc />
    public string Name => "scanned";

    /// <summary>
    /// Renders the invoice as one image-only page.
    /// Steps: rasterise vendor block, title, invoice details, bill-to, the line table (up to 24 rows), totals and bank details onto a
    /// 1190x1684 canvas with the bitmap font; add a border and deterministic speckle (seeded from the invoice number) so it looks
    /// scanned; save as a PDF whose only content is the image. Throws when the invoice has more lines than fit on the page.
    /// </summary>
    public byte[] Render(InvoiceDoc d)
    {
        if (d.Lines.Count > 24) throw new ArgumentException("A scanned invoice supports at most 24 lines.");
        var w = (int)PdfPage.Width * Dpi; var h = (int)PdfPage.Height * Dpi;
        var c = new BitmapCanvas(w, h);
        c.Fill(24, 24, w - 48, 2); c.Fill(24, h - 26, w - 48, 2); c.Fill(24, 24, 2, h - 48); c.Fill(w - 26, 24, 2, h - 48);

        c.Text(80, 90, 4, d.VendorName, bold: true);
        c.Text(80, 150, 2, d.Address1);
        c.Text(80, 178, 2, d.CityLine + ", " + d.Country);
        c.Text(80, 206, 2, "Tax ID: " + d.TaxId);
        var title = d.Title;
        c.Text(w - 80 - BitmapCanvas.WidthOf(title, 4), 90, 4, title, bold: true);
        var meta = new[] { "Invoice No.: " + d.InvoiceNumber, "Date: " + d.InvoiceDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            "Due: " + d.DueDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), "PO Number: " + (d.PoNumber ?? "-") };
        for (var i = 0; i < meta.Length; i++) c.Text(w - 80 - BitmapCanvas.WidthOf(meta[i], 2), 150 + i * 28, 2, meta[i]);
        if (d.CreditsInvoice is not null) c.Text(80, 250, 2, Fmt.CreditLine(d)!, bold: true);

        c.Text(80, 330, 2, "BILL TO", bold: true);
        for (var i = 0; i < Fmt.BillTo.Length; i++) c.Text(80, 358 + i * 26, 2, Fmt.BillTo[i]);

        const int top = 520;
        c.Fill(80, top - 8, w - 160, 2);
        c.Text(80, top, 2, "ITEM"); c.Text(280, top, 2, "DESCRIPTION");
        foreach (var (label, right) in new[] { ("QTY", 800), ("UNIT PRICE", 960), ("TOTAL", w - 80) }) c.Text(right - BitmapCanvas.WidthOf(label, 2), top, 2, label);
        c.Fill(80, top + 22, w - 160, 2);
        for (var i = 0; i < d.Lines.Count; i++)
        {
            var y = top + 40 + i * 30; var l = d.Lines[i];
            c.Text(80, y, 2, l.ItemCode); c.Text(280, y, 2, Clip(l.Description, 28));
            var qty = Fmt.Q(l.Qty); var price = Fmt.M(l.UnitPrice); var total = Fmt.M(l.LineTotal);
            c.Text(800 - BitmapCanvas.WidthOf(qty, 2), y, 2, qty);
            c.Text(960 - BitmapCanvas.WidthOf(price, 2), y, 2, price);
            c.Text(w - 80 - BitmapCanvas.WidthOf(total, 2), y, 2, total);
        }
        var ty = top + 40 + d.Lines.Count * 30 + 10;
        c.Fill(80, ty - 10, w - 160, 2);
        foreach (var (label, value, scale, offset) in new[] { ("Subtotal", Fmt.M(d.Subtotal), 2, 0), ("Tax", Fmt.M(d.Tax), 2, 30), ("TOTAL " + d.Currency, Fmt.M(d.Total), 3, 66) })
        {
            c.Text((scale == 3 ? 860 : 960) - BitmapCanvas.WidthOf(label, scale), ty + offset, scale, label, bold: scale == 3);
            c.Text(w - 80 - BitmapCanvas.WidthOf(value, scale), ty + offset, scale, value, bold: scale == 3);
        }
        var by = ty + 140;
        c.Text(80, by, 2, "Payment Terms: " + d.PaymentTerms, bold: true);
        foreach (var line in Fmt.Bank(d)) { by += 28; c.Text(80, by, 2, line); }

        // Deterministic speckle so the page reads as a scan, never as clean vector output.
        uint state = 2166136261;
        foreach (var ch in d.InvoiceNumber) state = (state ^ ch) * 16777619;
        var noise = new Random(unchecked((int)state));
        for (var i = 0; i < 700; i++) c.Dot(noise.Next(30, w - 30), noise.Next(30, h - 30));

        var pdf = new PdfDocument();
        pdf.AddPage().Image(w, h, c.ToBits());
        return pdf.Save();
    }

    /// <summary>Cuts a description to a maximum number of characters.</summary>
    private static string Clip(string s, int max) => s.Length <= max ? s : s[..max];
}
