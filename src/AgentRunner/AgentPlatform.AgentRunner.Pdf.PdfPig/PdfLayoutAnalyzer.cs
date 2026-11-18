// File: PdfLayoutAnalyzer.cs
// Turns the positioned words of ONE page into reading-order text and simple tables. It works on plain geometry records (WordBox), not on library types, so
// the heuristic can be tested without a PDF and replaced without touching the extractor.
//
// LINES: words are ordered top to bottom by the vertical centre of their box. A word joins the current line when its centre is within half the height of the
// taller of the word and the line (so a long text shrunk to fit its column, with a tiny box, stays on its line) of the line's centre; otherwise it starts a new line. Inside a line, words are ordered left to right.
//
// CELLS: inside a line, two neighbouring words are in the SAME cell when the gap between them is at most one word-height (about one em, far more than a
// space); a wider gap starts a new cell. A line with two or more cells is a row candidate.
//
// TABLES (the heuristic): a table is a run of at least two row-candidate lines (two or more cells) whose cells line up in columns. The first row fixes the
// columns (the left and right edge of each of its cells); it is normally the header row, so a header is kept as row one when it lines up with the body
// (left-aligned text and right-aligned numbers both work, bold or not, because only the edges are compared, within one word-height). A later row continues the
// table when every cell lines up with a column (its left OR right edge within one word-height of the column's); a cell goes in the column it lines up with
// and columns the row skipped stay empty. A line that is not a row (fewer than two cells) or does not line up ends the table.
//
// VERTICAL CONTINUATION (revised): the old test compared the row jump with three BOX heights. A word box is only about 0.7 em high (a 9 pt line is a 6.5 pt
// box) and ordinary table rows are 14 to 20 pt apart, so any airy or ruled table ended after its header (measured on the demo lab invoices: header-to-row gap
// 20.1 pt against a limit of 19.5 pt). Now the limit comes from the table's OWN rhythm: (1) a loose absolute cap, five box heights of the taller of the two
// lines (never below 5 pt per height), always applies; (2) the first gap (header to first row) is only held to that cap; (3) the second gap may be at most
// 1.6 times the first; (4) from the third row on, a gap may be at most 1.35 times the median of the BODY gaps so far (plus half a point). A real paragraph
// break, a gap to another block (bill-to above, totals below) is larger than the table's own pitch and ends the table; a table never merges across a gap
// of more than 1.35 times its own row pitch.
//
// SIDE-BY-SIDE BLOCKS: a key/value box is often printed beside another block on shared baselines (the classic invoice's details box sits right of the vendor
// address, on baselines 4 pt different). A table start whose first row has extra LEADING cells is also tried with one or two of them dropped (the columns are
// then the remaining cells); in that mode a line whose cells all lie wholly left of the columns is an intruder from the neighbouring block and is skipped, and
// leading cells of a row left of the columns are ignored. Of the variants the one with the most rows wins (ties: the fewest dropped cells).
//
// LIMITS (honest ones): there is no ruling-line detection, so a table without aligned columns is not found; a cell that wraps over two lines becomes two
// rows; a column that appears only after the first row is dropped (the row then does not line up and the table ends there); a table of a single body row can
// merge with a totals line that sits one row-pitch below it (there is no pitch to compare with yet); a page set in two text columns can look like a
// two-column table; rotated pages and right-to-left text are not handled specially. The result is a hint for the model, never a guarantee.
// Everything is capped (tables per page, rows per table, cells per row, characters per cell) and the whole analysis never throws: on any error it returns
// the plain text with no tables.

using AgentPlatform.AgentRunner.Application.Documents;

namespace AgentPlatform.AgentRunner.Pdf.PdfPig;

/// <summary>One positioned word.</summary>
/// <param name="Text">The word text.</param>
/// <param name="Left">Left edge.</param>
/// <param name="Right">Right edge.</param>
/// <param name="CenterY">Vertical centre (larger is higher on the page).</param>
/// <param name="Height">Box height.</param>
internal readonly record struct WordBox(string Text, double Left, double Right, double CenterY, double Height);

/// <summary>One line: its cells (text and edges) and its vertical position.</summary>
/// <param name="Cells">The cells, left to right.</param>
/// <param name="CenterY">Vertical centre of the line.</param>
/// <param name="Height">Median word height of the line.</param>
internal sealed record PdfLine(IReadOnlyList<PdfCell> Cells, double CenterY, double Height);

/// <summary>One cell of a line.</summary>
/// <param name="Text">The cell text.</param>
/// <param name="Left">Left edge.</param>
/// <param name="Right">Right edge.</param>
internal sealed record PdfCell(string Text, double Left, double Right);

/// <summary>Builds lines, text and tables from positioned words.</summary>
internal static class PdfLayoutAnalyzer
{
    /// <summary>Groups words into lines of cells, in reading order.</summary>
    /// <param name="words">The page's words, in any order.</param>
    /// <returns>The lines, top to bottom.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Strip invisible, control and invalid characters from every word (TextSanitizer), so page text and table cells are covered; drop words with no
    ///    text left or a non-finite box; order the rest by centre height (descending) then left edge.
    /// 2. Start a new line when a word's centre is more than half the height of the taller of the word and the current line away from the line's centre.
    /// 3. Order each line left to right and split it into cells at gaps wider than the line's median word height.
    /// </remarks>
    public static IReadOnlyList<PdfLine> BuildLines(IEnumerable<WordBox> words)
    {
        var usable = words
            .Select(w => w with { Text = TextSanitizer.CleanText(w.Text) })
            .Where(w => !string.IsNullOrWhiteSpace(w.Text) && double.IsFinite(w.Left) && double.IsFinite(w.Right) && double.IsFinite(w.CenterY) && double.IsFinite(w.Height))
            .OrderByDescending(w => w.CenterY)
            .ThenBy(w => w.Left)
            .ToList();

        var groups = new List<List<WordBox>>();
        foreach (var word in usable)
        {
            if (groups.Count > 0)
            {
                var current = groups[^1];
                var lineCenter = current.Average(w => w.CenterY);
                // The taller of the word and the line decides: a long text shrunk to fit its column has a tiny box whose centre sits lower than its neighbours' on the same baseline.
                var tolerance = Math.Max(0.5 * Math.Max(Math.Max(word.Height, current.Max(w => w.Height)), 1.0), 1.0);
                if (Math.Abs(word.CenterY - lineCenter) <= tolerance)
                {
                    current.Add(word);
                    continue;
                }
            }

            groups.Add(new List<WordBox> { word });
        }

        var lines = new List<PdfLine>(groups.Count);
        foreach (var group in groups)
        {
            var ordered = group.OrderBy(w => w.Left).ToList();
            var height = Median(ordered.Select(w => w.Height).ToList());
            var gapLimit = Math.Max(height, 1.0);
            var cells = new List<PdfCell>();
            var text = new System.Text.StringBuilder();
            var left = ordered[0].Left;
            var right = ordered[0].Right;
            text.Append(ordered[0].Text);
            for (var i = 1; i < ordered.Count; i++)
            {
                if (ordered[i].Left - right > gapLimit)
                {
                    cells.Add(new PdfCell(text.ToString(), left, right));
                    text.Clear();
                    left = ordered[i].Left;
                    text.Append(ordered[i].Text);
                }
                else
                {
                    text.Append(' ').Append(ordered[i].Text);
                }

                right = Math.Max(right, ordered[i].Right);
            }

            cells.Add(new PdfCell(text.ToString(), left, right));
            lines.Add(new PdfLine(cells, group.Average(w => w.CenterY), height));
        }

        return lines;
    }

    /// <summary>Renders lines as text: words of a cell joined by a space, cells by a tab, lines by a newline.</summary>
    /// <param name="lines">The lines.</param>
    /// <returns>The page text.</returns>
    public static string RenderText(IReadOnlyList<PdfLine> lines) =>
        string.Join('\n', lines.Select(l => string.Join('\t', l.Cells.Select(c => c.Text))));

    /// <summary>Detects simple tables among the lines (see the file header for the heuristic and its limits).</summary>
    /// <param name="lines">The page's lines, top to bottom.</param>
    /// <param name="limits">Caps on tables, rows, cells and cell text.</param>
    /// <returns>The tables found; empty when none, or on any internal error.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Walk the lines; a row candidate (two or more cells) opens table candidates: one with all its cells as columns, and up to two more with one or two
    ///    leading cells dropped (a box printed beside another block).
    /// 2. Each candidate grows line by line (see <see cref="TryTable"/>); the candidate with the most rows wins, the one with the fewest dropped cells on a tie.
    /// 3. A winner with at least two rows becomes a table (capped); the walk continues after its last line, otherwise after the start line.
    /// 4. Any exception returns no tables.
    /// </remarks>
    public static IReadOnlyList<PdfTable> DetectTables(IReadOnlyList<PdfLine> lines, PdfExtractionLimits limits)
    {
        try
        {
            var tables = new List<PdfTable>();
            var index = 0;
            while (index < lines.Count && tables.Count < limits.MaxTablesPerPage)
            {
                var cellCount = lines[index].Cells.Count;
                if (cellCount < 2)
                {
                    index++;
                    continue;
                }

                TableCandidate? best = null;
                for (var trim = 0; trim <= Math.Min(MaxDroppedLeadingCells, cellCount - 2); trim++)
                {
                    var candidate = TryTable(lines, index, trim, limits);
                    if (candidate is not null && (best is null || candidate.Rows.Count > best.Rows.Count))
                    {
                        best = candidate;
                    }
                }

                if (best is not null)
                {
                    tables.Add(new PdfTable(best.Rows.Select(r => (IReadOnlyList<string>)r).ToList()));
                    index = best.Next;
                }
                else
                {
                    index++;
                }
            }

            return tables;
        }
        catch (Exception)
        {
            return Array.Empty<PdfTable>();
        }
    }

    /// <summary>How many leading cells of a start row may be dropped when looking for a box printed beside another block.</summary>
    private const int MaxDroppedLeadingCells = 2;

    /// <summary>The result of growing one table candidate.</summary>
    /// <param name="Rows">The rows (at least two).</param>
    /// <param name="Next">Index of the first line after the table.</param>
    private sealed record TableCandidate(List<string[]> Rows, int Next);

    /// <summary>Grows a table from a start line with the first <paramref name="drop"/> cells dropped, or returns null when fewer than two rows result.</summary>
    /// <param name="lines">The page's lines.</param>
    /// <param name="start">Index of the start line (it has at least two cells after the drop).</param>
    /// <param name="drop">Leading cells of the start line to leave out (0 for a normal table).</param>
    /// <param name="limits">Caps.</param>
    /// <returns>The candidate, or null.</returns>
    /// <remarks>
    /// Steps:
    /// 1. The columns are the start line's remaining cells (at most the per-row cap); its row is the first row.
    /// 2. For each following line: with a drop, a line wholly left of the columns is an intruder and is skipped (only while it is within the loose vertical cap
    ///    of the last row); otherwise a line with fewer than two cells ends the table.
    /// 3. Place the line's cells into the columns (RowFor); a line that does not line up, or has fewer than two placed cells, ends the table.
    /// 4. Check the vertical gap to the last accepted row with <see cref="GapAllowed"/>; too large ends the table. Otherwise accept the row and go on until the
    ///    per-table row cap.
    /// </remarks>
    private static TableCandidate? TryTable(IReadOnlyList<PdfLine> lines, int start, int drop, PdfExtractionLimits limits)
    {
        var startLine = lines[start];
        var kept = startLine.Cells.Skip(drop).Take(limits.MaxCellsPerRow).ToList();
        var columns = kept.Select(c => (c.Left, c.Right)).ToList();
        var first = RowFor(new PdfLine(startLine.Cells.Skip(drop).ToList(), startLine.CenterY, startLine.Height), columns, limits, false, startLine.Height, out _);
        if (first is null)
        {
            // More cells than the per-row cap: not treated as a table.
            return null;
        }

        var rows = new List<string[]> { first };
        var gaps = new List<double>();
        var last = startLine;
        var next = start + 1;
        var consumed = next;
        while (next < lines.Count && rows.Count < limits.MaxRowsPerTable)
        {
            var line = lines[next];
            var tolerance = Math.Max(Math.Max(line.Height, startLine.Height), 1.0);
            var gap = Math.Abs(last.CenterY - line.CenterY);
            if (drop > 0 && line.Cells.All(c => c.Right < columns[0].Left - tolerance))
            {
                if (gap > LooseCap(last, line))
                {
                    break;
                }

                next++;
                continue;
            }

            if (line.Cells.Count < 2)
            {
                break;
            }

            var row = RowFor(line, columns, limits, drop > 0, tolerance, out var placed);
            if (row is null || placed < 2 || !GapAllowed(gaps, last, line, gap))
            {
                break;
            }

            rows.Add(row);
            gaps.Add(gap);
            last = line;
            next++;
            consumed = next;
        }

        return rows.Count >= 2 ? new TableCandidate(rows, consumed) : null;
    }

    /// <summary>The loose absolute vertical cap between two lines: five box heights of the taller one, each at least 5 points.</summary>
    /// <param name="previous">The upper line.</param>
    /// <param name="line">The lower line.</param>
    /// <returns>The cap in points.</returns>
    private static double LooseCap(PdfLine previous, PdfLine line) => 5.0 * Math.Max(Math.Max(previous.Height, line.Height), 5.0);

    /// <summary>Decides whether a vertical gap still belongs to the table (see the file header, VERTICAL CONTINUATION).</summary>
    /// <param name="gaps">The gaps between the rows accepted so far.</param>
    /// <param name="previous">The last accepted row's line.</param>
    /// <param name="line">The candidate line.</param>
    /// <param name="gap">The vertical distance between them.</param>
    /// <returns>True when the line may continue the table.</returns>
    /// <remarks>
    /// Steps: above the loose cap is never allowed; the first gap (header to first row) is allowed up to the cap; the second gap up to 1.6 times the first; later
    /// gaps up to 1.35 times the median of the body gaps (all but the first) plus half a point.
    /// </remarks>
    private static bool GapAllowed(List<double> gaps, PdfLine previous, PdfLine line, double gap)
    {
        if (gap > LooseCap(previous, line))
        {
            return false;
        }

        if (gaps.Count == 0)
        {
            return true;
        }

        var reference = gaps.Count == 1 ? gaps[0] * 1.6 : Median(gaps.Skip(1).ToList()) * 1.35 + 0.5;
        return gap <= reference;
    }

    /// <summary>Places a line's cells into the table's columns, or returns null when a cell lines up with no column.</summary>
    /// <param name="line">The line.</param>
    /// <param name="columns">The column edges fixed by the first row.</param>
    /// <param name="limits">Cell caps.</param>
    /// <param name="ignoreLeadingOutside">When true, cells wholly left of the first column (a neighbouring block) are ignored instead of failing the row.</param>
    /// <param name="tolerance">How far an edge may be from a column edge, in points.</param>
    /// <param name="placed">How many cells were placed into columns.</param>
    /// <returns>One string per column, or null when the line does not line up.</returns>
    private static string[]? RowFor(PdfLine line, IReadOnlyList<(double Left, double Right)> columns, PdfExtractionLimits limits, bool ignoreLeadingOutside, double tolerance, out int placed)
    {
        placed = 0;
        tolerance = Math.Max(tolerance, 1.0);
        var row = new string[columns.Count];
        Array.Fill(row, string.Empty);
        foreach (var cell in line.Cells)
        {
            if (ignoreLeadingOutside && cell.Right < columns[0].Left - tolerance)
            {
                continue;
            }

            var column = -1;
            for (var c = 0; c < columns.Count; c++)
            {
                if (Math.Abs(cell.Left - columns[c].Left) <= tolerance || Math.Abs(cell.Right - columns[c].Right) <= tolerance)
                {
                    column = c;
                    break;
                }
            }

            if (column < 0)
            {
                return null;
            }

            var text = cell.Text.Length <= limits.MaxCellChars ? cell.Text : cell.Text[..limits.MaxCellChars];
            row[column] = row[column].Length == 0 ? text : row[column] + " " + text;
            placed++;
        }

        return row;
    }

    /// <summary>The median of a non-empty list.</summary>
    /// <param name="values">The values.</param>
    /// <returns>The median.</returns>
    private static double Median(List<double> values)
    {
        values.Sort();
        return values[values.Count / 2];
    }
}
