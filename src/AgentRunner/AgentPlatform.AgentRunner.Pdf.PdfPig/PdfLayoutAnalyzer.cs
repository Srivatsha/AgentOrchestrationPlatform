// File: PdfLayoutAnalyzer.cs
// Turns the positioned words of ONE page into reading-order text and simple tables. It works on plain geometry records (WordBox), not on library types, so
// the heuristic can be tested without a PDF and replaced without touching the extractor.
//
// LINES: words are ordered top to bottom by the vertical centre of their box. A word joins the current line when its centre is within half the word height
// of the line's centre; otherwise it starts a new line. Inside a line, words are ordered left to right.
//
// CELLS: inside a line, two neighbouring words are in the SAME cell when the gap between them is at most one word-height (about one em, far more than a
// space); a wider gap starts a new cell. A line with two or more cells is a row candidate.
//
// TABLES (the heuristic, in one paragraph): a table is a run of at least two CONSECUTIVE row-candidate lines whose cells line up in columns. The first row
// fixes the columns (the left and right edge of each of its cells). A later row continues the table when it has at least two cells and every cell lines up
// with a column, meaning its left edge or its right edge is within one word-height of that column's left or right edge (so left-aligned text and
// right-aligned numbers both work). A cell goes in the column it lines up with; columns the row skipped stay empty. A line that is not a row candidate, a
// vertical jump of more than three line heights, or a row that does not line up ends the table.
//
// LIMITS (honest ones): there is no ruling-line detection, so a table without aligned columns is not found; a cell that wraps over two lines becomes two
// rows; a column that appears only after the first row is dropped (the row then does not line up and the table ends there); a page set in two text columns
// can look like a two-column table; rotated pages and right-to-left text are not handled specially. The result is a hint for the model, never a guarantee.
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
    /// 2. Start a new line when a word's centre is more than half its height away from the current line's centre.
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
                var tolerance = Math.Max(0.5 * Math.Max(word.Height, 1.0), 1.0);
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
    /// 1. Walk the lines; a row candidate (two or more cells) opens a table candidate whose columns are its cell edges.
    /// 2. Each following line continues the candidate when it is close enough vertically and every cell lines up with a column.
    /// 3. A candidate with at least two rows becomes a table (capped); the walk then continues after it.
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
                if (lines[index].Cells.Count < 2)
                {
                    index++;
                    continue;
                }

                var columns = lines[index].Cells.Take(limits.MaxCellsPerRow).Select(c => (c.Left, c.Right)).ToList();
                var first = RowFor(lines[index], columns, limits);
                if (first is null)
                {
                    // More cells than the per-row cap: not treated as a table.
                    index++;
                    continue;
                }

                var rows = new List<string[]> { first };
                var next = index + 1;
                while (next < lines.Count && rows.Count < limits.MaxRowsPerTable)
                {
                    var line = lines[next];
                    var previous = lines[next - 1];
                    var jump = Math.Abs(previous.CenterY - line.CenterY);
                    if (line.Cells.Count < 2 || jump > 3.0 * Math.Max(previous.Height, 1.0))
                    {
                        break;
                    }

                    var row = RowFor(line, columns, limits);
                    if (row is null)
                    {
                        break;
                    }

                    rows.Add(row);
                    next++;
                }

                if (rows.Count >= 2)
                {
                    tables.Add(new PdfTable(rows.Select(r => (IReadOnlyList<string>)r).ToList()));
                    index = next;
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

    /// <summary>Places a line's cells into the table's columns, or returns null when a cell lines up with no column.</summary>
    /// <param name="line">The line.</param>
    /// <param name="columns">The column edges fixed by the first row.</param>
    /// <param name="limits">Cell caps.</param>
    /// <returns>One string per column, or null when the line does not line up.</returns>
    private static string[]? RowFor(PdfLine line, IReadOnlyList<(double Left, double Right)> columns, PdfExtractionLimits limits)
    {
        var tolerance = Math.Max(line.Height, 1.0);
        var row = new string[columns.Count];
        Array.Fill(row, string.Empty);
        foreach (var cell in line.Cells)
        {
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
