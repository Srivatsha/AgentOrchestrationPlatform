// File: GridRowsUnitTests.cs
// Unit tests (no browser) of the pure logic behind extract_table: column naming and the column filter, the de-duplication of virtualized grid snapshots by row key and by overlap,
// reading order, the row and cell caps and the fixed source precedence.

using AgentPlatform.BrowserEngine.Playwright;
using Xunit;

namespace AgentPlatform.BrowserEngine.Tests.Unit;

/// <summary>Column naming, the column filter and the row collection of extract_table.</summary>
public sealed class GridRowsUnitTests
{
    private static GridRow Row(string? key, params string[] cells) => new(key, cells);

    /// <summary>Empty headings get a positional name and duplicates a numeric suffix.</summary>
    [Fact]
    public void ColumnNamesAreUnique()
    {
        var names = GridColumns.Names(new[] { "A", "", "A", "A" }, 5);
        Assert.Equal(new[] { "A", "column2", "A_2", "A_3", "column5" }, names);
    }

    /// <summary>The filter keeps columns by heading (any case) or 1-based position, in the order asked, and ignores unknown ones.</summary>
    [Fact]
    public void ColumnFilterByNameAndPosition()
    {
        var names = new List<string> { "Id", "Name", "Value" };
        Assert.Equal(new[] { 0, 1, 2 }, GridColumns.Keep(names, Array.Empty<string>(), 3));
        Assert.Equal(new[] { 2, 0 }, GridColumns.Keep(names, new[] { "value", "1" }, 3));
        Assert.Empty(GridColumns.Keep(names, new[] { "nope", "9", "0" }, 3));
    }

    /// <summary>A record has one entry per kept column; a short row gets empty values.</summary>
    [Fact]
    public void RecordPadsShortRows()
    {
        var record = GridColumns.Record(new[] { "a", "b" }, new[] { 0, 1 }, new[] { "x" });
        Assert.Equal("x", record["a"]!.GetValue<string>());
        Assert.Equal(string.Empty, record["b"]!.GetValue<string>());
    }

    /// <summary>Keyed rows seen again in a later snapshot are not added twice, and the result is ordered by numeric key even when the DOM order is recycled.</summary>
    [Fact]
    public void KeyedSnapshotsAreDeduplicatedAndOrdered()
    {
        var set = new GridRowSet(100, 1000);
        Assert.Equal(3, set.Add(new[] { Row("2", "c"), Row("0", "a"), Row("1", "b") }));
        Assert.Equal(2, set.Add(new[] { Row("1", "b"), Row("3", "d"), Row("2", "c"), Row("4", "e") }));
        Assert.Equal(0, set.Add(new[] { Row("4", "e") }));
        Assert.Equal(new[] { "a", "b", "c", "d", "e" }, set.Ordered().Select(r => r.Cells[0]).ToArray());
        Assert.Null(set.Capped);
    }

    /// <summary>Without keys the overlap between the end of the previous snapshot and the start of the next one is dropped.</summary>
    [Fact]
    public void UnkeyedSnapshotsAreDeduplicatedByOverlap()
    {
        var set = new GridRowSet(100, 1000);
        set.Add(new[] { Row(null, "a"), Row(null, "b"), Row(null, "c") });
        Assert.Equal(2, set.Add(new[] { Row(null, "b"), Row(null, "c"), Row(null, "d"), Row(null, "e") }));
        Assert.Equal(0, set.Add(new[] { Row(null, "b"), Row(null, "c"), Row(null, "d"), Row(null, "e") }));
        Assert.Equal(1, set.Add(new[] { Row(null, "e"), Row(null, "f") }));
        Assert.Equal(new[] { "a", "b", "c", "d", "e", "f" }, set.Ordered().Select(r => r.Cells[0]).ToArray());
    }

    /// <summary>Rows with identical content inside ONE snapshot are all kept (an unkeyed first snapshot is taken as it stands).</summary>
    [Fact]
    public void RepeatedContentInOneSnapshotIsKept()
    {
        var set = new GridRowSet(100, 1000);
        Assert.Equal(3, set.Add(new[] { Row(null, "x"), Row(null, "x"), Row(null, "x") }));
    }

    /// <summary>The row cap holds the sentinel: reaching it is reported as capped with the reason rows, and no more rows are taken.</summary>
    [Fact]
    public void RowCapIsReported()
    {
        var set = new GridRowSet(3, 1000);
        Assert.Equal(3, set.Add(Enumerable.Range(0, 10).Select(i => Row(i.ToString(), "v" + i)).ToArray()));
        Assert.Equal("rows", set.Capped);
        Assert.Equal(0, set.Add(new[] { Row("99", "z") }));
        Assert.Equal(3, set.Count);
    }

    /// <summary>The cell cap stops before a further row once the cells held reach it; no cap is reported when everything fits.</summary>
    [Fact]
    public void CellCapIsReported()
    {
        var set = new GridRowSet(100, 4);
        Assert.Equal(2, set.Add(new[] { Row("0", "a", "b"), Row("1", "c", "d"), Row("2", "e", "f") }));
        Assert.Equal("cells", set.Capped);
        Assert.Equal(4, set.Cells);

        var fits = new GridRowSet(100, 4);
        Assert.Equal(2, fits.Add(new[] { Row("0", "a", "b"), Row("1", "c", "d") }));
        Assert.Null(fits.Capped);
    }

    /// <summary>The source facts rank virtual-grid above shadow above aria-grid above table.</summary>
    [Fact]
    public void SourcePrecedence()
    {
        Assert.Equal(GridSources.VirtualGrid, GridSources.Stronger(GridSources.Shadow, GridSources.VirtualGrid));
        Assert.Equal(GridSources.Shadow, GridSources.Stronger(GridSources.AriaGrid, GridSources.Shadow));
        Assert.Equal(GridSources.AriaGrid, GridSources.Stronger(GridSources.Table, GridSources.AriaGrid));
        Assert.Equal(GridSources.Table, GridSources.Stronger(GridSources.Table, GridSources.Table));
    }
}
