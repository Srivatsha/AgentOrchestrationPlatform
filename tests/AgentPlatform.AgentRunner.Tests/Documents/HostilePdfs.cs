// File: HostilePdfs.cs
// Generators of small hostile or oversized PDFs for the worker-process tests (build-pdf-document-reading). Ported from the Security review's throwaway
// harness: each case is a few KiB to a few MiB on disk and nothing is committed; every document is built in memory. The cases:
//   pagetree-deep n     a page tree n levels deep (n = 100000 overflows the parser's stack: the process dies, no exception can catch it);
//   ref-chain n         /Contents is a chain of n indirect references (same effect);
//   huge-string n       one text string of n MiB of letters in a Flate content stream (the parser builds a letter object per character: gigabytes);
//   runlength-bomb n    an n MiB RunLengthDecode stream that decodes 64 times larger;
//   many-tj n           n MiB (decoded) of many tiny BT..Tj..ET operations: pins a core for a minute or more;
//   form-exponential n  forms that call the next form twice, n levels deep (2^n draws);
//   flate-below n       100 content streams that each inflate to n MiB of zeros (each under a 64 MiB cap, together enormous);
//   normal              a one-line valid document.

using System.IO.Compression;
using System.Text;

namespace AgentPlatform.AgentRunner.Tests.Documents;

/// <summary>Builds hostile PDFs in memory.</summary>
internal static class HostilePdfs
{
    /// <summary>Builds one of the cases (see the file header).</summary>
    /// <param name="name">The case name.</param>
    /// <param name="n">The case size parameter.</param>
    /// <returns>The PDF bytes.</returns>
    public static byte[] Build(string name, long n)
    {
        switch (name)
        {
            case "normal":
                return Pdf(Basic(StreamObject(string.Empty, S("BT /F1 12 Tf 72 700 Td (Hello world) Tj ET"))));
            case "pagetree-deep":
            {
                var o = Basic(StreamObject(string.Empty, S("BT /F1 12 Tf (x) Tj ET")));
                o[1] = S("<< /Type /Pages /Kids [6 0 R] /Count 1 >>");
                for (long i = 0; i < n; i++)
                {
                    long id = 6 + i;
                    var kid = i == n - 1 ? "3 0 R" : $"{id + 1} 0 R";
                    o.Add(S($"<< /Type /Pages /Parent {(i == 0 ? 2 : id - 1)} 0 R /Kids [{kid}] /Count 1 >>"));
                }

                return Pdf(o);
            }

            case "ref-chain":
            {
                var o = Basic(S("7 0 R"));
                for (long i = 0; i < n; i++)
                {
                    o.Add(S($"{8 + i} 0 R"));
                }

                o.Insert(5, S("<< >>"));
                return Pdf(o);
            }

            case "huge-string":
            {
                var text = new StringBuilder("BT /F1 12 Tf 72 700 Td (");
                text.Append('a', (int)(n * 1024 * 1024)).Append(") Tj ET");
                return Pdf(Basic(StreamObject("/Filter /FlateDecode", Flate(z => z.Write(S(text.ToString()))))));
            }

            case "runlength-bomb":
            {
                var ms = new MemoryStream();
                for (long i = 0; i < n * 1024 * 1024 / 2; i++)
                {
                    ms.WriteByte(129);
                    ms.WriteByte(0x20);
                }

                ms.WriteByte(128);
                return Pdf(Basic(StreamObject("/Filter /RunLengthDecode", ms.ToArray())));
            }

            case "many-tj":
            {
                var unit = S("BT /F1 1 Tf 1 0 0 1 10 10 Tm (a) Tj ET\n");
                var data = Flate(z =>
                {
                    var total = n * 1024L * 1024;
                    for (long w = 0; w < total; w += unit.Length)
                    {
                        z.Write(unit);
                    }
                });
                return Pdf(Basic(StreamObject("/Filter /FlateDecode", data)));
            }

            case "form-exponential":
            {
                var o = Basic(StreamObject(string.Empty, S("/X Do")), "/XObject << /X 6 0 R >>");
                for (var i = 0; i < n; i++)
                {
                    var next = i == n - 1 ? string.Empty : "/X Do /X Do";
                    o.Add(StreamObject($"/Type /XObject /Subtype /Form /BBox [0 0 100 100] /Resources << /XObject << /X {7 + i} 0 R >> /Font << /F1 5 0 R >> >>", S(next + " BT /F1 12 Tf (y) Tj ET")));
                }

                return Pdf(o);
            }

            case "flate-below":
            {
                var data = Flate(z => Zeros(z, n * 1024L * 1024));
                var o = Basic(StreamObject("/Filter /FlateDecode", data));
                var kids = new StringBuilder();
                for (var i = 0; i < 100; i++)
                {
                    o.Add(StreamObject("/Filter /FlateDecode", data));
                    kids.Append($"{6 + i} 0 R ");
                }

                o[2] = S($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents [{kids}] /Resources << /Font << /F1 5 0 R >> >> >>");
                return Pdf(o);
            }

            default:
                throw new ArgumentException("unknown hostile case " + name, nameof(name));
        }
    }

    private static byte[] Flate(Action<Stream> write)
    {
        var ms = new MemoryStream();
        using (var z = new ZLibStream(ms, CompressionLevel.SmallestSize, true))
        {
            write(z);
        }

        return ms.ToArray();
    }

    private static void Zeros(Stream s, long count)
    {
        var buffer = new byte[1 << 20];
        while (count > 0)
        {
            var k = (int)Math.Min(count, buffer.Length);
            s.Write(buffer, 0, k);
            count -= k;
        }
    }

    private static byte[] S(string text) => Encoding.Latin1.GetBytes(text);

    private static byte[] StreamObject(string dictionary, byte[] data)
    {
        var ms = new MemoryStream();
        ms.Write(S($"<< {dictionary} /Length {data.Length} >>\nstream\n"));
        ms.Write(data);
        ms.Write(S("\nendstream"));
        return ms.ToArray();
    }

    private static List<byte[]> Basic(byte[] contentObject, string pageExtra = "") => new()
    {
        S("<< /Type /Catalog /Pages 2 0 R >>"),
        S("<< /Type /Pages /Kids [3 0 R] /Count 1 >>"),
        S($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> {pageExtra} >> >>"),
        contentObject,
        S("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>"),
    };

    private static byte[] Pdf(List<byte[]> objects)
    {
        var ms = new MemoryStream();
        void Text(string t) => ms.Write(Encoding.Latin1.GetBytes(t));
        Text("%PDF-1.7\n");
        var offsets = new List<long>();
        for (var i = 0; i < objects.Count; i++)
        {
            offsets.Add(ms.Position);
            Text($"{i + 1} 0 obj\n");
            ms.Write(objects[i]);
            Text("\nendobj\n");
        }

        var xref = ms.Position;
        Text($"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets)
        {
            Text($"{offset:D10} 00000 n \n");
        }

        Text($"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return ms.ToArray();
    }
}
