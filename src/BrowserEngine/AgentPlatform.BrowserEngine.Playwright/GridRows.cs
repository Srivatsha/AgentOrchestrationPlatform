// File: GridRows.cs
// The pure (no browser) logic of extract_table that was factored out so it can be unit tested: column naming and the column filter, and the row collection that de-duplicates the
// rows of successive snapshots of a virtualized grid and applies the row and cell caps.
//   * Values here are untrusted page data. Nothing in this file logs or throws with a value in its message.
//   * The page script runs in the page's main world, so everything it returns is untrusted: GridUntrusted re-cuts every value, and the row, column and cell caps are enforced here again.
//   * Row identity: a row key (aria-rowindex, else the row-index attribute) is the primary identity. Without keys the rows of a new snapshot are compared with the previous snapshot
//     (the longest run that ends the previous snapshot and starts the new one is the overlap; only the rest is new).
//     Known limit of the unkeyed mode: a legitimately repeated run of identical rows that straddles two snapshots of a virtualized grid is taken as overlap and collapsed (identical rows inside ONE snapshot are all kept).

using System.Globalization;
using System.Text.Json.Nodes;
using AgentPlatform.BrowserEngine.Domain;

namespace AgentPlatform.BrowserEngine.Playwright;

/// <summary>The fixed set of "source" facts extract_table reports.</summary>
internal static class GridSources
{
    /// <summary>A real HTML table.</summary>
    public const string Table = "table";

    /// <summary>An ARIA or div grid (including ag-Grid and Kendo markup) read from the DOM as it stands.</summary>
    public const string AriaGrid = "aria-grid";

    /// <summary>A grid in an open shadow root.</summary>
    public const string Shadow = "shadow";

    /// <summary>A virtualized grid: rows were collected over several scroll steps.</summary>
    public const string VirtualGrid = "virtual-grid";

    /// <summary>Picks the more specific of two sources (virtual-grid, then shadow, then aria-grid, then table).</summary>
    /// <param name="left">One source.</param>
    /// <param name="right">The other source.</param>
    /// <returns>The more specific one.</returns>
    public static string Stronger(string left, string right) => Rank(left) >= Rank(right) ? left : right;

    private static int Rank(string source) => source switch { VirtualGrid => 3, Shadow => 2, AriaGrid => 1, _ => 0 };
}

/// <summary>The fixed set of "truncatedReason" facts extract_table reports.</summary>
internal static class GridTruncation
{
    /// <summary>More rows existed than the row cap.</summary>
    public const string Rows = "rows";

    /// <summary>More cells existed than the per-call cell cap.</summary>
    public const string Cells = "cells";

    /// <summary>The time budget of the command ran out.</summary>
    public const string Time = "time";

    /// <summary>The scroll step cap was reached while the grid could still scroll.</summary>
    public const string Scrolls = "scrolls";

    /// <summary>The page cap was reached while a next page existed.</summary>
    public const string Pages = "pages";

    /// <summary>The grid was wider than the column cap; the columns beyond it were dropped.</summary>
    public const string Columns = "columns";

    /// <summary>A virtualized read stopped before the end of the scroll (rows were still arriving or the grid stopped answering).</summary>
    public const string Stalled = "stalled";

    /// <summary>Maps a word from the page script to a fixed reason; an unknown word gives null (never copied through).</summary>
    /// <param name="word">The word the script answered.</param>
    /// <returns>The fixed reason, or null.</returns>
    public static string? Known(string? word) => word switch { Rows => Rows, Cells => Cells, _ => null };
}

/// <summary>The row count a grid declares (aria-rowcount): an untrusted number used only to notice a read that ended before the grid's own total; it is never copied to the output.</summary>
internal static class GridDeclaredCount
{
    /// <summary>The largest declared count that is believed; a larger one is clamped to it.</summary>
    public const int Max = 10_000_000;

    /// <summary>Bounds a declared count read from the page.</summary>
    /// <param name="raw">The number the script answered (null, NaN, negative and -1 mean unknown).</param>
    /// <returns>The count clamped to 0..Max, or -1 when unknown.</returns>
    public static int Clamp(double? raw)
    {
        if (raw is not { } value || double.IsNaN(value) || value < 0)
        {
            return -1;
        }

        return value > Max ? Max : (int)value;
    }

    /// <summary>Tells whether the grid declares more rows than were collected.</summary>
    /// <param name="declared">The clamped declared count (-1 unknown).</param>
    /// <param name="headerRows">The header rows seen in the DOM (ARIA counts header rows in aria-rowcount).</param>
    /// <param name="collected">The body rows collected.</param>
    /// <returns>True when the declared total minus the header rows is greater than the rows collected.</returns>
    /// <remarks>
    /// Steps:
    /// 1. An unknown or zero count never says more.
    /// 2. Take the header rows off the declared total (a grid that declares body rows only is then simply never behind).
    /// 3. More declared than collected means the read ended early.
    /// </remarks>
    public static bool ExpectsMore(int declared, int headerRows, int collected)
    {
        if (declared <= 0)
        {
            return false;
        }

        var body = declared - Math.Max(0, headerRows);
        return body > collected;
    }
}

/// <summary>Treats what the page script returned as untrusted: bounded value length and bounded width.</summary>
internal static class GridUntrusted
{
    /// <summary>Cuts a value to the per-value cap without splitting a surrogate pair.</summary>
    /// <param name="value">The value (null reads as empty).</param>
    /// <returns>The value, at most the cap long.</returns>
    public static string Cut(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        var max = BrowserLimits.MaxGridCellCharacters;
        if (value.Length <= max)
        {
            return value;
        }

        return char.IsHighSurrogate(value[max - 1]) ? value[..(max - 1)] : value[..max];
    }

    /// <summary>Bounds a row: at most the column cap of cells, each cut to the value cap.</summary>
    /// <param name="row">The row as returned.</param>
    /// <param name="columnLimit">The column cap.</param>
    /// <param name="dropped">Set to true when cells beyond the column cap were dropped (never reset to false).</param>
    /// <returns>The bounded row (the same instance when nothing needed cutting).</returns>
    public static GridRow Clamp(GridRow row, int columnLimit, ref bool dropped)
    {
        var cells = row.Cells;
        var width = cells.Length;
        if (width > columnLimit)
        {
            dropped = true;
            width = columnLimit;
        }

        var key = row.Key is { Length: > 64 } k ? k[..64] : row.Key;
        var copy = new string[width];
        for (var i = 0; i < width; i++)
        {
            copy[i] = Cut(cells[i]);
        }

        return new GridRow(key, copy);
    }
}

/// <summary>One row of a snapshot: its identity key (or null) and its cell values.</summary>
/// <param name="Key">The row key (aria-rowindex or row-index), or null when the row has none.</param>
/// <param name="Cells">The cell values (already expanded for merged cells, secrets read as empty).</param>
internal readonly record struct GridRow(string? Key, string[] Cells);

/// <summary>Column naming and the column filter of extract_table.</summary>
internal static class GridColumns
{
    /// <summary>Names the columns from the header cells: a fallback name for an empty heading and a numeric suffix for a duplicate.</summary>
    /// <param name="headers">The header texts (may be shorter than the width).</param>
    /// <param name="width">The number of columns.</param>
    /// <returns>One unique name per column.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Use the heading, or "column" plus the 1-based position when it is empty or missing.
    /// 2. When the name is taken, append "_2", "_3" and so on; a per-name counter and a hash set keep this linear however many duplicates there are.
    /// </remarks>
    public static List<string> Names(IReadOnlyList<string> headers, int width)
    {
        var names = new List<string>(Math.Max(0, Math.Min(width, 1 << 16)));
        var used = new HashSet<string>(StringComparer.Ordinal);
        var next = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < width; i++)
        {
            var name = i < headers.Count && headers[i].Length > 0 ? headers[i] : "column" + (i + 1);
            var unique = name;
            if (!used.Add(unique))
            {
                var suffix = next.TryGetValue(name, out var start) ? start : 2;
                unique = name + "_" + suffix;
                while (!used.Add(unique))
                {
                    unique = name + "_" + ++suffix;
                }

                next[name] = suffix + 1;
            }

            names.Add(unique);
        }

        return names;
    }

    /// <summary>Chooses the kept columns: all of them without a filter, else the wanted ones by heading (case-insensitive) or 1-based position, in the order asked.</summary>
    /// <param name="names">The unique column names.</param>
    /// <param name="columns">The wanted columns (empty keeps all).</param>
    /// <param name="width">The number of columns.</param>
    /// <returns>The kept column indexes.</returns>
    public static List<int> Keep(IReadOnlyList<string> names, IReadOnlyList<string> columns, int width)
    {
        var keep = new List<int>();
        if (columns.Count == 0)
        {
            keep.AddRange(Enumerable.Range(0, width));
            return keep;
        }

        foreach (var wanted in columns)
        {
            var byName = names.ToList().FindIndex(n => n.Equals(wanted, StringComparison.OrdinalIgnoreCase));
            if (byName >= 0)
            {
                keep.Add(byName);
            }
            else if (int.TryParse(wanted, NumberStyles.None, CultureInfo.InvariantCulture, out var position) && position >= 1 && position <= width)
            {
                keep.Add(position - 1);
            }
        }

        return keep;
    }

    /// <summary>Builds one record (an object keyed by column name) from a row.</summary>
    /// <param name="names">The unique column names.</param>
    /// <param name="keep">The kept column indexes.</param>
    /// <param name="cells">The row's cell values.</param>
    /// <returns>The record.</returns>
    public static JsonObject Record(IReadOnlyList<string> names, IEnumerable<int> keep, IReadOnlyList<string> cells)
    {
        var record = new JsonObject();
        foreach (var index in keep.Distinct())
        {
            record[names[index]] = index < cells.Count ? cells[index] : string.Empty;
        }

        return record;
    }
}

/// <summary>Collects the rows of one table page or grid over several snapshots, once each, in order, within the row and cell caps.</summary>
internal sealed class GridRowSet
{
    private readonly int _rowLimit;
    private readonly int _cellLimit;
    private readonly int _columnLimit;
    private readonly List<GridRow> _rows = new();
    private readonly HashSet<string> _keys = new(StringComparer.Ordinal);
    private bool? _keyed;
    private List<string> _previous = new();

    /// <summary>Creates a set with its caps.</summary>
    /// <param name="rowLimit">The most rows to hold (the caller passes the sentinel count, one more than the rows it will return).</param>
    /// <param name="cellLimit">The most cells to hold before a further new row is refused.</param>
    /// <param name="columnLimit">The most cells one row keeps (the rest are dropped and ColumnsDropped is set).</param>
    public GridRowSet(int rowLimit, int cellLimit, int columnLimit = BrowserLimits.MaxGridColumns)
    {
        _columnLimit = Math.Max(1, columnLimit);
        _rowLimit = Math.Max(1, rowLimit);
        _cellLimit = Math.Max(1, cellLimit);
    }

    /// <summary>The rows held.</summary>
    public int Count => _rows.Count;

    /// <summary>The cells held.</summary>
    public int Cells { get; private set; }

    /// <summary>True when a row was wider than the column cap and cells beyond it were dropped.</summary>
    public bool ColumnsDropped { get; private set; }

    /// <summary>The reason a cap stopped the collection ("rows" or "cells"), or null.</summary>
    public string? Capped { get; private set; }

    /// <summary>Adds the rows of one snapshot that are new.</summary>
    /// <param name="snapshot">The rows now in the DOM, in order.</param>
    /// <returns>How many rows were added.</returns>
    /// <remarks>
    /// Steps:
    /// 1. The first snapshot decides the mode: keyed when every row has a key, else unkeyed.
    /// 2. Keyed: a row is new when its key (or, for a keyless row, its content) was not seen. Unkeyed: drop the longest overlap between the end of the previous snapshot and the start of this one.
    /// 3. Add the new rows while under the row cap and while the row's width still fits under the cell cap (checked BEFORE the row is added); remember which cap stopped it. Reaching the row cap counts as capped (the cap includes the sentinel row).
    /// Every row is first bounded (column cap, value length) because the page script's answer is untrusted.
    /// </remarks>
    public int Add(IReadOnlyList<GridRow> input)
    {
        if (input.Count == 0)
        {
            return 0;
        }

        var dropped = false;
        var snapshot = new List<GridRow>(Math.Min(input.Count, _rowLimit));
        foreach (var raw in input.Take(_rowLimit))
        {
            snapshot.Add(GridUntrusted.Clamp(raw, _columnLimit, ref dropped));
        }

        ColumnsDropped |= dropped;

        _keyed ??= snapshot.All(r => r.Key is not null);
        var signatures = snapshot.Select(Signature).ToList();
        var fresh = new List<GridRow>();
        if (_keyed.Value)
        {
            for (var i = 0; i < snapshot.Count; i++)
            {
                var identity = snapshot[i].Key is { } key ? "k:" + key : "c:" + signatures[i];
                if (_keys.Add(identity))
                {
                    fresh.Add(snapshot[i]);
                }
            }
        }
        else
        {
            var overlap = 0;
            for (var k = Math.Min(_previous.Count, signatures.Count); k > 0 && overlap == 0; k--)
            {
                var match = true;
                for (var j = 0; j < k && match; j++)
                {
                    match = _previous[_previous.Count - k + j] == signatures[j];
                }

                overlap = match ? k : 0;
            }

            for (var i = overlap; i < snapshot.Count; i++)
            {
                fresh.Add(snapshot[i]);
            }

            _previous = signatures;
        }

        var added = 0;
        foreach (var row in fresh)
        {
            if (_rows.Count >= _rowLimit)
            {
                Capped = GridTruncation.Rows;
                break;
            }

            if ((long)Cells + row.Cells.Length > _cellLimit)
            {
                Capped = GridTruncation.Cells;
                break;
            }

            _rows.Add(row);
            Cells += row.Cells.Length;
            added++;
        }

        if (_rows.Count >= _rowLimit)
        {
            Capped = GridTruncation.Rows;
        }

        return added;
    }

    /// <summary>The rows in reading order: by numeric row key when every row has one (a recycled grid draws rows out of order), else in the order found.</summary>
    /// <returns>The ordered rows.</returns>
    public IReadOnlyList<GridRow> Ordered()
    {
        if (_rows.Count > 0 && _rows.All(r => r.Key is not null && double.TryParse(r.Key, NumberStyles.Float, CultureInfo.InvariantCulture, out _)))
        {
            return _rows.OrderBy(r => double.Parse(r.Key!, NumberStyles.Float, CultureInfo.InvariantCulture)).ToList();
        }

        return _rows;
    }

    private static string Signature(GridRow row) => string.Join('\u001f', row.Cells);
}
