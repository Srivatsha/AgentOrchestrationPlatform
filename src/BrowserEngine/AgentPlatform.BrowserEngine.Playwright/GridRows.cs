// File: GridRows.cs
// The pure (no browser) logic of extract_table that was factored out so it can be unit tested: column naming and the column filter, and the row collection that de-duplicates the
// rows of successive snapshots of a virtualized grid and applies the row and cell caps.
//   * Values here are untrusted page data. Nothing in this file logs or throws with a value in its message.
//   * Row identity: a row key (aria-rowindex, else the row-index attribute) is the primary identity. Without keys the rows of a new snapshot are compared with the previous snapshot
//     (the longest run that ends the previous snapshot and starts the new one is the overlap; only the rest is new).

using System.Globalization;
using System.Text.Json.Nodes;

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
    /// 2. While the name is taken, append "_2", "_3" and so on.
    /// </remarks>
    public static List<string> Names(IReadOnlyList<string> headers, int width)
    {
        var names = new List<string>();
        for (var i = 0; i < width; i++)
        {
            var name = i < headers.Count && headers[i].Length > 0 ? headers[i] : "column" + (i + 1);
            var unique = name;
            var suffix = 2;
            while (names.Contains(unique, StringComparer.Ordinal))
            {
                unique = name + "_" + suffix++;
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
    private readonly List<GridRow> _rows = new();
    private readonly HashSet<string> _keys = new(StringComparer.Ordinal);
    private bool? _keyed;
    private List<string> _previous = new();

    /// <summary>Creates a set with its caps.</summary>
    /// <param name="rowLimit">The most rows to hold (the caller passes the sentinel count, one more than the rows it will return).</param>
    /// <param name="cellLimit">The most cells to hold before a further new row is refused.</param>
    public GridRowSet(int rowLimit, int cellLimit)
    {
        _rowLimit = Math.Max(1, rowLimit);
        _cellLimit = Math.Max(1, cellLimit);
    }

    /// <summary>The rows held.</summary>
    public int Count => _rows.Count;

    /// <summary>The cells held.</summary>
    public int Cells { get; private set; }

    /// <summary>The reason a cap stopped the collection ("rows" or "cells"), or null.</summary>
    public string? Capped { get; private set; }

    /// <summary>Adds the rows of one snapshot that are new.</summary>
    /// <param name="snapshot">The rows now in the DOM, in order.</param>
    /// <returns>How many rows were added.</returns>
    /// <remarks>
    /// Steps:
    /// 1. The first snapshot decides the mode: keyed when every row has a key, else unkeyed.
    /// 2. Keyed: a row is new when its key (or, for a keyless row, its content) was not seen. Unkeyed: drop the longest overlap between the end of the previous snapshot and the start of this one.
    /// 3. Add the new rows while under the row and cell caps; remember which cap stopped it. Reaching the row cap counts as capped (the cap includes the sentinel row).
    /// </remarks>
    public int Add(IReadOnlyList<GridRow> snapshot)
    {
        if (snapshot.Count == 0)
        {
            return 0;
        }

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

            if (Cells >= _cellLimit)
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
