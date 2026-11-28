// File: T.cs
// Purpose: small helpers shared by the tabular file tests: read through the real reader, flatten a result to strings, parse the shaped JSON.
using System.Globalization;
using System.Text;
using System.Text.Json;
using AgentPlatform.TabularFiles.Application;
using AgentPlatform.TabularFiles.Domain;

namespace AgentPlatform.TabularFiles.Tests;

/// <summary>Test helpers.</summary>
internal static class T
{
    public static readonly TabularFileReader Reader = new();

    /// <summary>Reads through the Application reader (the full pipeline).</summary>
    public static TabularReadOutcome Read(byte[] bytes, TableReadOptions? o = null, string? contentType = null, CancellationToken ct = default) =>
        Reader.Read(bytes, contentType, o ?? new TableReadOptions(), ct);

    /// <summary>Reads through the Domain reader only.</summary>
    public static TableReadResult Domain(byte[] bytes, TableReadOptions? o = null, string? contentType = null, CancellationToken ct = default) =>
        TabularTableReader.Read(bytes, contentType, o ?? new TableReadOptions(), ct);

    /// <summary>UTF-8 bytes of a string.</summary>
    public static byte[] Utf8(string s) => Encoding.UTF8.GetBytes(s);

    /// <summary>Flattens a result: each row as strings (null for empty cells).</summary>
    public static string?[][] Grid(TableReadResult r)
    {
        Assert.True(r.Succeeded, r.Failure?.Code + " " + r.Failure?.Message);
        return r.Rows.Select(row => row.Values.Select(Show).ToArray()).ToArray();
    }

    /// <summary>One value as a string.</summary>
    public static string? Show(TableValue v) => v.Kind switch
    {
        TableValueKind.Null => null,
        TableValueKind.Number or TableValueKind.Integer => v.Number.ToString("R", CultureInfo.InvariantCulture),
        TableValueKind.Boolean => v.Number != 0 ? "true" : "false",
        _ => v.Text
    };

    /// <summary>The field names of a result.</summary>
    public static string[] Fields(TableReadResult r) => r.Columns.Select(c => c.Field).ToArray();

    /// <summary>Asserts a failure code and returns its message.</summary>
    public static string Fails(TableReadResult r, string code)
    {
        Assert.False(r.Succeeded, "expected failure " + code);
        Assert.Equal(code, r.Failure!.Code);
        return r.Failure.Message;
    }

    /// <summary>Asserts a failure code of an outcome and returns its message.</summary>
    public static string Fails(TabularReadOutcome o, string code)
    {
        Assert.False(o.Succeeded, "expected failure " + code);
        Assert.Equal(code, o.Failure!.Code);
        return o.Failure.Message;
    }

    /// <summary>Parses the output JSON of a successful outcome.</summary>
    public static JsonDocument Json(TabularReadOutcome o)
    {
        Assert.True(o.Succeeded, o.Failure?.Code + " " + o.Failure?.Message);
        return JsonDocument.Parse(o.OutputJson!);
    }

    /// <summary>Options with a few overrides.</summary>
    public static TableReadOptions Opt(int headerRow = 1, TableOnBadRow bad = TableOnBadRow.Fail, bool skipEmpty = true, int maxRows = 500, TableIfMoreRows more = TableIfMoreRows.Fail,
        TableDelimiter delim = TableDelimiter.Auto, TableEncoding enc = TableEncoding.Auto, string? sheet = null, params ColumnTypeDeclaration[] types) =>
        new() { HeaderRow = headerRow, OnBadRow = bad, SkipEmptyRows = skipEmpty, MaxRows = maxRows, IfMoreRows = more, Delimiter = delim, Encoding = enc, Sheet = sheet, ColumnTypes = types };

    /// <summary>Builds a one-sheet xlsx from a text grid (inline strings).</summary>
    public static byte[] Xlsx(params string[][] rows) => new TestXlsxBuilder().AddSheet("Sheet1", TestXlsxBuilder.TextSheet(rows)).Build();
}
