// File: CsvTableSource.cs
// Component: TabularFiles.Domain (build-tabular-file-reading, slice T1).
// Purpose: the CSV implementation of IRawTableSource (brief D1, D5; SE-T10, TF-C12). Decides the encoding (BOM, else strict UTF-8, or the declared one),
// decides the delimiter (declared, or detected from the first 64 KiB outside quotes), and exposes the records lazily.
// Delimiter detection: for each candidate in the order comma, semicolon, tab, pipe the sample is split into records; the candidate's score is the largest
// number of records sharing one field count above 1; the highest score wins, ties go to the earlier candidate, no score at all means comma. A sample that
// ends mid-record drops its last record. Only the first 64 KiB are ever examined for this.
using System.Text;

namespace AgentPlatform.TabularFiles.Domain;

/// <summary>A CSV file as a raw table source.</summary>
internal sealed class CsvTableSource : IRawTableSource
{
    private static readonly (string name, char ch)[] Candidates = { ("comma", ','), ("semicolon", ';'), ("tab", '\t'), ("pipe", '|') };

    private readonly ReadOnlyMemory<byte> _content;
    private readonly int _start;
    private readonly Encoding _encoding;
    private readonly bool _rejectNul;
    private readonly char _delimiter;
    private readonly int _maxRows;
    private readonly CancellationToken _ct;

    private CsvTableSource(ReadOnlyMemory<byte> content, int start, Encoding encoding, bool rejectNul, char delimiter, TableFileFacts facts, int maxRows, CancellationToken ct)
    {
        _content = content; _start = start; _encoding = encoding; _rejectNul = rejectNul; _delimiter = delimiter; Facts = facts; _maxRows = maxRows; _ct = ct;
    }

    /// <inheritdoc />
    public TableFileFacts Facts { get; }

    /// <inheritdoc />
    public DateSystem DateSystem => DateSystem.D1900;

    /// <inheritdoc />
    public bool IsXlsx => false;

    /// <summary>
    /// Opens the CSV.
    /// Steps: 1) choose the encoding (UTF-8 BOM, UTF-16 LE/BE BOM, else the declared encoding, else strict UTF-8); 2) choose the delimiter; 3) build facts.
    /// </summary>
    /// <param name="content">The file bytes.</param>
    /// <param name="o">The options (Encoding, Delimiter, MaxRows).</param>
    /// <param name="ct">The deadline token.</param>
    /// <returns>The source.</returns>
    public static CsvTableSource Open(ReadOnlyMemory<byte> content, TableReadOptions o, CancellationToken ct)
    {
        var span = content.Span;
        bool bomUtf8 = span.Length >= 3 && span[0] == 0xEF && span[1] == 0xBB && span[2] == 0xBF;
        bool bomLe = span.Length >= 2 && span[0] == 0xFF && span[1] == 0xFE;
        bool bomBe = span.Length >= 2 && span[0] == 0xFE && span[1] == 0xFF;

        string encName; string label; int start = 0; bool rejectNul = true;
        switch (o.Encoding)
        {
            case TableEncoding.Windows1252:
                encName = "windows-1252"; label = "windows-1252"; break;
            case TableEncoding.Utf8:
                encName = "utf-8"; label = "utf-8"; if (bomUtf8) start = 3; break;
            case TableEncoding.Utf16:
                label = "utf-16"; rejectNul = false;
                if (bomBe) { encName = "utf-16be"; start = 2; }
                else { encName = "utf-16le"; if (bomLe) start = 2; }
                break;
            default:
                if (bomUtf8) { encName = "utf-8"; label = "utf-8"; start = 3; }
                else if (bomLe) { encName = "utf-16le"; label = "utf-16"; start = 2; rejectNul = false; }
                else if (bomBe) { encName = "utf-16be"; label = "utf-16"; start = 2; rejectNul = false; }
                else { encName = "utf-8"; label = "utf-8"; }
                break;
        }
        Encoding encoding = CsvCharSource.CreateEncoding(encName);

        char delimiter; string delimName;
        if (o.Delimiter == TableDelimiter.Auto)
        {
            delimiter = Detect(content, start, encoding, rejectNul, ct);
            delimName = Candidates.First(c => c.ch == delimiter).name;
        }
        else
        {
            (delimName, delimiter) = o.Delimiter switch
            {
                TableDelimiter.Semicolon => ("semicolon", ';'),
                TableDelimiter.Tab => ("tab", '\t'),
                TableDelimiter.Pipe => ("pipe", '|'),
                _ => ("comma", ',')
            };
        }
        var facts = new TableFileFacts("csv", content.Length, null, Array.Empty<SheetInfo>(), delimName, label, null);
        return new CsvTableSource(content, start, encoding, rejectNul, delimiter, facts, o.MaxRows, ct);
    }

    /// <inheritdoc />
    public IEnumerable<RawRow> Rows(bool emitGapRows)
    {
        var src = new CsvCharSource(_content, _start, _content.Length, _encoding, _rejectNul, false, _ct);
        var tok = new CsvTokenizer(src, _delimiter, _maxRows, _ct);
        while (tok.TryReadRecord(out var row)) yield return row;
    }

    /// <summary>
    /// Detects the delimiter from the first 64 KiB.
    /// Steps: 1) for each candidate split the sample into records (an unterminated quote or a decoding problem simply ends the sample); 2) drop the last
    /// record when the sample was cut; 3) score = the most common field count above 1 (records sharing it); 4) highest score wins, ties by order, none = comma.
    /// </summary>
    private static char Detect(ReadOnlyMemory<byte> content, int start, Encoding encoding, bool rejectNul, CancellationToken ct)
    {
        int end = (int)Math.Min(content.Length, (long)start + TableReadLimits.DelimiterSampleBytes);
        bool cut = end < content.Length;
        char best = ',';
        int bestScore = 0;
        foreach (var (_, ch) in Candidates)
        {
            var counts = new List<int>();
            try
            {
                var src = new CsvCharSource(content, start, end, encoding, rejectNul, true, ct);
                var tok = new CsvTokenizer(src, ch, 1, ct);
                while (tok.TryReadRecord(out _)) counts.Add(tok.LastFieldCount);
            }
            catch (TableReadException) { /* the sample ended inside quotes or too long: score what was read */ }
            if (cut && counts.Count > 0) counts.RemoveAt(counts.Count - 1);
            int score = counts.Where(c => c > 1).GroupBy(c => c).Select(g => g.Count()).DefaultIfEmpty(0).Max();
            if (score > bestScore) { bestScore = score; best = ch; }
        }
        return best;
    }
}
