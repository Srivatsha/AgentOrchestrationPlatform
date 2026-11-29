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

    /// <summary>The declared row count: unknown or absurd values are bounded, and the header rows are taken off before the comparison, so a correct grid is never stalled.</summary>
    [Fact]
    public void DeclaredRowCountComparison()
    {
        Assert.Equal(-1, GridDeclaredCount.Clamp(null));
        Assert.Equal(-1, GridDeclaredCount.Clamp(-1));
        Assert.Equal(-1, GridDeclaredCount.Clamp(double.NaN));
        Assert.Equal(GridDeclaredCount.Max, GridDeclaredCount.Clamp(1e18));
        Assert.Equal(300, GridDeclaredCount.Clamp(300));

        Assert.False(GridDeclaredCount.ExpectsMore(-1, 1, 0));
        Assert.False(GridDeclaredCount.ExpectsMore(0, 0, 0));
        Assert.False(GridDeclaredCount.ExpectsMore(301, 1, 300)); // header counted: complete
        Assert.False(GridDeclaredCount.ExpectsMore(300, 1, 300)); // body-only declaration: never behind
        Assert.False(GridDeclaredCount.ExpectsMore(302, 2, 300)); // two header rows
        Assert.True(GridDeclaredCount.ExpectsMore(500, 1, 300));
        Assert.True(GridDeclaredCount.ExpectsMore(302, 1, 300));
        Assert.True(GridDeclaredCount.ExpectsMore(GridDeclaredCount.Max, 1, 300));
    }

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

    /// <summary>A very wide header of identical names (100,000 duplicates) is named in linear time, every name unique under ordinal comparison.</summary>
    [Fact]
    public void ColumnNamesOfAHugeDuplicateHeaderAreFastAndUnique()
    {
        var headers = Enumerable.Repeat("dup", 100_000).ToList();
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var names = GridColumns.Names(headers, 100_000);
        watch.Stop();
        Assert.True(watch.ElapsedMilliseconds < 2_000, "naming took " + watch.ElapsedMilliseconds + " ms");
        Assert.Equal(100_000, names.Count);
        Assert.Equal(100_000, names.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal("dup", names[0]);
        Assert.Equal("dup_2", names[1]);
        Assert.Equal("dup_3", names[2]);
    }

    /// <summary>A literal heading that looks like a generated suffix does not break uniqueness.</summary>
    [Fact]
    public void ColumnNamesStayUniqueWhenAHeadingLooksLikeASuffix()
    {
        var names = GridColumns.Names(new[] { "A", "A_2", "A", "A" }, 4);
        Assert.Equal(4, names.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(new[] { "A", "A_2", "A_3", "A_4" }, names);
    }

    /// <summary>The cell cap is checked BEFORE a row is added, counting that row's width: a row that would pass the cap is refused, so the cells held never exceed it.</summary>
    [Fact]
    public void CellCapCountsTheWidthOfTheRowBeforeAddingIt()
    {
        var set = new GridRowSet(100, 5, 200);
        Assert.Equal(1, set.Add(new[] { Row("0", "a", "b", "c"), Row("1", "d", "e", "f") }));
        Assert.Equal("cells", set.Capped);
        Assert.Equal(3, set.Cells);

        var huge = new GridRowSet(100, 10, 200);
        Assert.Equal(0, huge.Add(new[] { Row("0", Enumerable.Repeat("x", 50).ToArray()) }));
        Assert.Equal("cells", huge.Capped);
        Assert.Equal(0, huge.Cells);
    }

    /// <summary>Rows wider than the column cap are cut to it and the set says columns were dropped (the script's answer is not trusted).</summary>
    [Fact]
    public void ColumnCapIsEnforcedAgainInCSharp()
    {
        var set = new GridRowSet(100, 100_000, 200);
        Assert.Equal(1, set.Add(new[] { Row("0", Enumerable.Repeat("x", 5_000).ToArray()) }));
        Assert.True(set.ColumnsDropped);
        Assert.Equal(200, set.Ordered()[0].Cells.Length);
        Assert.Equal(200, set.Cells);

        var narrow = new GridRowSet(100, 1000, 200);
        narrow.Add(new[] { Row("0", "a", "b") });
        Assert.False(narrow.ColumnsDropped);
    }

    /// <summary>Every cell is cut to 1,000 characters again in C#, without splitting a surrogate pair, and the row limit also holds for a snapshot longer than asked.</summary>
    [Fact]
    public void ValuesAndRowCountAreRecutInCSharp()
    {
        Assert.Equal(1000, GridUntrusted.Cut(new string('a', 50_000)).Length);
        var pair = new string('a', 999) + "😀" + "tail";
        var cut = GridUntrusted.Cut(pair);
        Assert.Equal(999, cut.Length);
        Assert.Equal(string.Empty, GridUntrusted.Cut(null));

        var set = new GridRowSet(3, 100_000, 200);
        var rows = Enumerable.Range(0, 50).Select(i => Row(i.ToString(), new string('z', 5_000))).ToArray();
        Assert.Equal(3, set.Add(rows));
        Assert.All(set.Ordered(), r => Assert.Equal(1000, r.Cells[0].Length));
        Assert.Equal("rows", set.Capped);
    }

    /// <summary>The script's stop word is mapped to the fixed set: an unknown word gives no reason and is never copied through.</summary>
    [Fact]
    public void UnknownStopWordsAreNotCopiedThrough()
    {
        Assert.Equal("rows", GridTruncation.Known("rows"));
        Assert.Equal("cells", GridTruncation.Known("cells"));
        Assert.Null(GridTruncation.Known("<script>alert(1)</script>"));
        Assert.Null(GridTruncation.Known(""));
        Assert.Null(GridTruncation.Known(null));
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
