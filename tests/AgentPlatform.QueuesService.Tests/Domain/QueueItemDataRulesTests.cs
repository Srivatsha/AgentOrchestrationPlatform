// File: QueueItemDataRulesTests.cs
// The pure rules behind the work queue item data (build-queue-dispatch, owner decisions of 2026-11-28), with no database:
//   QueueFieldRules      reporting fields: at most 30, safe unique names, the four types, a wrong type names the FIELD and never the value, text is redacted and cleaned and capped at 400
//   QueueInputMetadata   the InputMetadata shape (source, run, version, step, batch, row, server time, fields) and its 8 KB cap
//   QueueItemProjection  reading the three JSON columns, tolerating anything stored (legacy rows, unreadable text)
//   QueueCsv             the export: fixed columns, the in_/out_/result_ column groups (sorted, union, bounded to 60), formula-injection neutralising and quoting
//   QueueDispatchRules   the bulk row key and its room under the 300 character column

using System.Text.Json;

using AgentPlatform.QueuesService.Application.Dispatch;
using AgentPlatform.QueuesService.Application.Models;
using AgentPlatform.QueuesService.Domain.Dispatch;

using Xunit;

namespace AgentPlatform.QueuesService.Tests.Domain;

/// <summary>Pure rule tests of the queue item data.</summary>
public sealed class QueueItemDataRulesTests
{
    private static JsonElement J(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private static QueueReportingField F(string name, string type, string valueJson) => new(name, type, J(valueJson));

    // ---------------------------------------------------------------- reporting fields

    /// <summary>The four types accept their own values (text, number, date, ISO UTC date-time, boolean) and keep the order given.</summary>
    [Fact]
    public void Fields_AcceptTheFourTypes()
    {
        var check = QueueFieldRules.Validate(
            new[] { F("invoice", "text", "\"INV-1\""), F("amount", "number", "12.5"), F("due", "date", "\"2026-12-01\""), F("seen", "date", "\"2026-12-01T10:30:00Z\""), F("paid", "boolean", "true") }, null);
        Assert.False(check.Invalid);
        Assert.Equal(new[] { "invoice", "amount", "due", "seen", "paid" }, check.Fields.Select(f => f.Key));
        Assert.Equal("{\"invoice\":\"INV-1\",\"amount\":12.5,\"due\":\"2026-12-01\",\"seen\":\"2026-12-01T10:30:00Z\",\"paid\":true}", QueueFieldRules.ToJsonObject(check.Fields));
    }

    /// <summary>A wrong type is refused and names the field, never the value; an unknown type does the same.</summary>
    [Theory]
    [InlineData("number", "\"twelve\"")]
    [InlineData("number", "\"NaN\"")]
    [InlineData("number", "\"Infinity\"")]
    [InlineData("number", "\"-Infinity\"")]
    [InlineData("number", "\"1e999\"")]
    [InlineData("number", "\"1,5\"")]
    [InlineData("number", "true")]
    [InlineData("boolean", "\"maybe\"")]
    [InlineData("boolean", "1")]
    [InlineData("text", "5")]
    [InlineData("text", "null")]
    [InlineData("date", "\"01/12/2026\"")]
    [InlineData("date", "\"2026-12-01T10:30:00+02:00\"")]
    [InlineData("date", "20261201")]
    [InlineData("colour", "\"red\"")]
    public void Fields_AWrongTypeNamesTheFieldOnly(string type, string valueJson)
    {
        var check = QueueFieldRules.Validate(new[] { F("amount", type, valueJson) }, null);
        Assert.True(check.Invalid);
        Assert.Equal("amount", check.FieldName);
        Assert.DoesNotContain(valueJson.Trim('"'), check.FieldName, StringComparison.Ordinal);
    }

    /// <summary>A number field reads text with the invariant culture and stores the typed JSON number.</summary>
    [Theory]
    [InlineData("12.5", "12.5")]
    [InlineData("-3", "-3")]
    [InlineData("1e3", "1000")]
    [InlineData(" 7 ", "7")]
    public void Fields_NumberReadsFromText(string text, string stored)
    {
        var check = QueueFieldRules.Validate(new[] { F("amount", "number", JsonSerializer.Serialize(text)) }, null);
        Assert.False(check.Invalid);
        Assert.Equal("{\"amount\":" + stored + "}", QueueFieldRules.ToJsonObject(check.Fields));
    }

    /// <summary>A boolean field reads true/false/yes/no in any case and stores the typed JSON boolean.</summary>
    [Theory]
    [InlineData("true", "true")]
    [InlineData("FALSE", "false")]
    [InlineData("Yes", "true")]
    [InlineData("no", "false")]
    public void Fields_BooleanReadsFromText(string text, string stored)
    {
        var check = QueueFieldRules.Validate(new[] { F("paid", "boolean", JsonSerializer.Serialize(text)) }, null);
        Assert.False(check.Invalid);
        Assert.Equal("{\"paid\":" + stored + "}", QueueFieldRules.ToJsonObject(check.Fields));
    }

    /// <summary>Empty or blank text is refused for a number and a boolean, naming the field.</summary>
    [Fact]
    public void Fields_EmptyTextIsRefusedForNumberAndBoolean()
    {
        Assert.Equal("n", QueueFieldRules.Validate(new[] { F("n", "number", "\"\"") }, null).FieldName);
        Assert.Equal("b", QueueFieldRules.Validate(new[] { F("b", "boolean", "\"  \"") }, null).FieldName);
    }

    /// <summary>A date field still reads only the two date formats (text that is not a date is refused naming the field).</summary>
    [Fact]
    public void Fields_DateFromTextStaysStrict()
    {
        Assert.False(QueueFieldRules.Validate(new[] { F("due", "date", "\"2026-12-01\"") }, null).Invalid);
        Assert.True(QueueFieldRules.Validate(new[] { F("due", "date", "\"tomorrow\"") }, null).Invalid);
    }

    /// <summary>A CSV-style row of text cells (every value a string) validates against typed fields and stores typed values.</summary>
    [Fact]
    public void Fields_CsvStyleTextColumnsFlowThrough()
    {
        var check = QueueFieldRules.Validate(
            new[] { F("invoice", "text", "\"INV-9\""), F("amount", "number", "\"1250.75\""), F("due", "date", "\"2026-12-31\""), F("approved", "boolean", "\"yes\"") }, null);
        Assert.False(check.Invalid);
        Assert.Equal("{\"invoice\":\"INV-9\",\"amount\":1250.75,\"due\":\"2026-12-31\",\"approved\":true}", QueueFieldRules.ToJsonObject(check.Fields));
        var bad = QueueFieldRules.Validate(new[] { F("amount", "number", "\"n/a\"") }, null);
        Assert.True(bad.Invalid);
        Assert.Equal("amount", bad.FieldName);
    }

    /// <summary>More than 30 fields, an unsafe name (no name is shown) and a repeated name are refused.</summary>
    [Fact]
    public void Fields_CountAndNameRules()
    {
        var thirty = Enumerable.Range(0, 30).Select(i => F($"f{i}", "text", "\"x\"")).ToList();
        Assert.False(QueueFieldRules.Validate(thirty, null).Invalid);
        var tooMany = QueueFieldRules.Validate(thirty.Append(F("f30", "text", "\"x\"")).ToList(), null);
        Assert.True(tooMany.Invalid);
        Assert.Null(tooMany.FieldName);

        foreach (var bad in new[] { "has space", "dash-ed", "", "ünï", "x\"y", new string('a', 65) })
        {
            var check = QueueFieldRules.Validate(new[] { F(bad, "text", "\"x\"") }, null);
            Assert.True(check.Invalid);
            Assert.Null(check.FieldName);
        }

        var repeated = QueueFieldRules.Validate(new[] { F("a", "text", "\"1\""), F("A", "text", "\"2\"") }, null);
        Assert.True(repeated.Invalid);
        Assert.Equal("A", repeated.FieldName);
    }

    /// <summary>Text over 400 characters is refused; the shared filter is applied to text, control and bidi characters are removed, and the result is cut at 400.</summary>
    [Fact]
    public void Fields_TextIsCappedRedactedAndCleaned()
    {
        Assert.True(QueueFieldRules.Validate(new[] { F("t", "text", "\"" + new string('x', 401) + "\"") }, null).Invalid);
        Assert.False(QueueFieldRules.Validate(new[] { F("t", "text", "\"" + new string('x', 400) + "\"") }, null).Invalid);

        var check = QueueFieldRules.Validate(new[] { F("t", "text", "\"pay SECRET-9 now\\u202Eevil\\u0007\"") }, s => s.Replace("SECRET-9", "[redacted]", StringComparison.Ordinal));
        var text = check.Fields[0].Value.GetString()!;
        Assert.Equal("pay [redacted] nowevil", text);
    }

    /// <summary>An empty or missing list is valid and yields no fields.</summary>
    [Fact]
    public void Fields_NoneIsValid()
    {
        Assert.False(QueueFieldRules.Validate(null, null).Invalid);
        Assert.Empty(QueueFieldRules.Validate(Array.Empty<QueueReportingField>(), null).Fields);
    }

    // ---------------------------------------------------------------- input metadata

    /// <summary>A workflow item carries every member, the server time as UTC ISO text and the fields; a console item leaves out what does not apply.</summary>
    [Fact]
    public void InputMetadata_Shape()
    {
        var run = Guid.NewGuid();
        var version = Guid.NewGuid();
        var at = new DateTime(2026, 11, 28, 10, 0, 0, 123, DateTimeKind.Utc);
        var fields = QueueFieldRules.Validate(new[] { F("amount", "number", "5") }, null).Fields;
        var json = QueueInputMetadata.Build(QueueInputMetadata.SourceWorkflow, run, version, "add1", "b-1", 7, at, fields)!;
        var root = J(json);
        Assert.Equal(1, root.GetProperty("v").GetInt32());
        Assert.Equal("workflow", root.GetProperty("source").GetString());
        Assert.Equal(run, root.GetProperty("runId").GetGuid());
        Assert.Equal(version, root.GetProperty("workflowVersionId").GetGuid());
        Assert.Equal("add1", root.GetProperty("step").GetString());
        Assert.Equal("b-1", root.GetProperty("batch").GetString());
        Assert.Equal(7, root.GetProperty("row").GetInt32());
        Assert.Equal("2026-11-28T10:00:00.123Z", root.GetProperty("addedAt").GetString());
        Assert.Equal(5, root.GetProperty("fields").GetProperty("amount").GetInt32());

        var console = J(QueueInputMetadata.Build(QueueInputMetadata.SourceConsole, null, null, null, null, null, at, null)!);
        Assert.Equal("console", console.GetProperty("source").GetString());
        Assert.False(console.TryGetProperty("runId", out _));
        Assert.False(console.TryGetProperty("fields", out _));
        Assert.False(console.TryGetProperty("row", out _));
    }

    /// <summary>Metadata longer than 8192 characters is refused (null) instead of reaching the column's CHECK.</summary>
    [Fact]
    public void InputMetadata_IsCappedAt8Kb()
    {
        var big = Enumerable.Range(0, 30).Select(i => new KeyValuePair<string, JsonElement>($"f{i}", J("\"" + new string('x', 400) + "\""))).ToList();
        Assert.Null(QueueInputMetadata.Build("workflow", Guid.NewGuid(), Guid.NewGuid(), "add1", "b", 1, DateTime.UtcNow, big));
    }

    // ---------------------------------------------------------------- projection

    /// <summary>The projection reads source and run, the attempts summary, the last ENDED attempt's category, and the output pieces; unreadable text gives empty pieces.</summary>
    [Fact]
    public void Projection_ReadsThePieces_AndToleratesAnything()
    {
        var run = Guid.NewGuid();
        var pieces = QueueItemProjection.Read(
            "{\"v\":1,\"source\":\"workflow\",\"runId\":\"" + run + "\",\"fields\":{\"a\":1}}",
            "{\"v\":1,\"attempts\":[{\"n\":1,\"endedAt\":\"x\",\"category\":\"System\",\"reasonCode\":\"RUN_FAILED\",\"errorMessage\":\"boom\"},{\"n\":2,\"endedAt\":\"y\",\"category\":\"Business\",\"reasonCode\":\"BAD\",\"errorMessage\":\"no\"},{\"n\":3,\"claimedAt\":\"z\"}],\"summary\":{\"attempts\":3}}",
            "{\"v\":1,\"outcome\":\"Failed\",\"result\":{\"r\":1},\"fields\":{\"o\":2}}",
            null);
        Assert.Equal(run, pieces.AddedBy.RunId);
        Assert.Equal("workflow", pieces.AddedBy.Source);
        Assert.Equal("Business", pieces.Category);
        Assert.Equal("BAD", pieces.ReasonCode);
        Assert.Equal("no", pieces.ErrorMessage);
        Assert.Equal(3, pieces.AttemptsSummary!.Value.GetProperty("attempts").GetInt32());
        Assert.Equal(1, pieces.Result!.Value.GetProperty("r").GetInt32());
        Assert.Equal(2, pieces.Fields!.Value.GetProperty("o").GetInt32());

        var legacyRun = Guid.NewGuid();
        var legacy = QueueItemProjection.Read(null, "not json", "{broken", legacyRun);
        Assert.Equal(legacyRun, legacy.AddedBy.RunId);
        Assert.Null(legacy.AddedBy.Source);
        Assert.Null(legacy.Category);
        Assert.Null(legacy.Output);
        Assert.Empty(QueueItemProjection.InputFields("[]"));
    }

    // ---------------------------------------------------------------- csv

    /// <summary>An email address in stored item data reaches the CSV export as written (the export masks nothing; owner decision 2026-11-29).</summary>
    [Fact]
    public void Csv_Cell_KeepsAnEmailAddress() => Assert.Equal("\"ann.lee@example.com\"", QueueCsv.Cell("ann.lee@example.com"));

    /// <summary>Every cell is quoted, quotes are doubled, and a cell starting with = + - @ tab or CR gets a leading single quote.</summary>
    [Theory]
    [InlineData("=1+1", "\"'=1+1\"")]
    [InlineData("+1", "\"'+1\"")]
    [InlineData("-5", "\"'-5\"")]
    [InlineData("@SUM(A1)", "\"'@SUM(A1)\"")]
    [InlineData("\tx", "\"'\tx\"")]
    [InlineData("\rx", "\"'\rx\"")]
    [InlineData("plain", "\"plain\"")]
    [InlineData("say \"hi\", ok", "\"say \"\"hi\"\", ok\"")]
    [InlineData("a=b", "\"a=b\"")]
    [InlineData("  =1+1", "\"'  =1+1\"")]
    [InlineData("\"=1+1", "\"'\"\"=1+1\"")]
    [InlineData(" '@SUM(A1)", "\"' '@SUM(A1)\"")]
    [InlineData("\u0001 -2", "\"'\u0001 -2\"")]
    [InlineData("  plain", "\"  plain\"")]
    [InlineData("   ", "\"   \"")]
    public void Csv_Cell_NeutralisesFormulasAndQuotes(string value, string expected) => Assert.Equal(expected, QueueCsv.Cell(value));

    private static QueueExportItem Item(string reference, IEnumerable<(string, string)>? input = null, IEnumerable<(string, string)>? output = null, IEnumerable<(string, string)>? result = null, string? category = null) =>
        new(reference, "Failed", "b-1", "workflow", Guid.Parse("11111111-1111-1111-1111-111111111111"), new DateTime(2026, 11, 28, 1, 2, 3, DateTimeKind.Utc), null, null,
            J("{\"attempts\":2,\"waitSeconds\":5,\"handlingSeconds\":9,\"neededPerson\":true}"), category, category is null ? null : "REASON_X", category is null ? null : "=bad message",
            (input ?? Array.Empty<(string, string)>()).Select(p => new KeyValuePair<string, JsonElement>(p.Item1, J(p.Item2))).ToList(),
            (output ?? Array.Empty<(string, string)>()).Select(p => new KeyValuePair<string, JsonElement>(p.Item1, J(p.Item2))).ToList(),
            (result ?? Array.Empty<(string, string)>()).Select(p => new KeyValuePair<string, JsonElement>(p.Item1, J(p.Item2))).ToList());

    /// <summary>The header has the fixed columns, then in_, out_ and result_ columns, each group the sorted union of the rows' names; a row without a column gets an empty cell.</summary>
    [Fact]
    public void Csv_ColumnsAreTheSortedUnion()
    {
        var columns = new QueueCsvColumns();
        var a = Item("r1", input: new[] { ("zeta", "\"z\""), ("alpha", "1") }, output: new[] { ("paid", "true") }, result: new[] { ("entry", "\"E1\"") }, category: "Business");
        var b = Item("-r2", input: new[] { ("beta", "\"b\"") }, result: new[] { ("nested", "{\"x\":1}") });
        columns.Observe(a);
        columns.Observe(b);
        var frozen = columns.Freeze();
        var header = QueueCsv.Header(frozen);
        Assert.Equal(
            "\"reference\",\"status\",\"batch\",\"source\",\"addedByRun\",\"createdAt\",\"startedAt\",\"endedAt\",\"attempts\",\"waitSeconds\",\"handlingSeconds\",\"neededPerson\",\"category\",\"reasonCode\",\"errorMessage\"," +
            "\"in_alpha\",\"in_beta\",\"in_zeta\",\"out_paid\",\"result_entry\",\"result_nested\"\r\n", header);

        var line1 = QueueCsv.Row(a, frozen);
        Assert.Equal("\"r1\",\"Failed\",\"b-1\",\"workflow\",\"11111111-1111-1111-1111-111111111111\",\"2026-11-28T01:02:03.000Z\",\"\",\"\",\"2\",\"5\",\"9\",\"true\",\"Business\",\"REASON_X\",\"'=bad message\",\"1\",\"\",\"z\",\"true\",\"E1\",\"\"\r\n", line1);
        var line2 = QueueCsv.Row(b, frozen);
        Assert.StartsWith("\"'-r2\",", line2, StringComparison.Ordinal);
        Assert.EndsWith("\"\",\"b\",\"\",\"\",\"\",\"{\"\"x\"\":1}\"\r\n", line2, StringComparison.Ordinal);
    }

    /// <summary>Each dynamic group is bounded to 60 columns (the first 60 names in sorted order), and a name that is not a safe name is never a column.</summary>
    [Fact]
    public void Csv_EachGroupIsBoundedTo60_AndUnsafeNamesAreSkipped()
    {
        var columns = new QueueCsvColumns();
        var many = Enumerable.Range(0, 100).Select(i => ($"n{i:000}", "1")).Append(("bad name", "1")).Append(("=cmd", "1")).ToList();
        columns.Observe(Item("r", input: many, output: many, result: many));
        var (input, output, result) = columns.Freeze();
        Assert.Equal(60, input.Count);
        Assert.Equal(60, output.Count);
        Assert.Equal(60, result.Count);
        Assert.Equal("n000", input[0]);
        Assert.Equal("n059", input[^1]);
        Assert.DoesNotContain(input, n => n.Contains(' ', StringComparison.Ordinal) || n.StartsWith('='));
    }

    // ---------------------------------------------------------------- bulk row key

    /// <summary>The row key is nodeKey/r&lt;row&gt; and the reserve leaves room for it under the 300 character column.</summary>
    [Fact]
    public void BulkRowKey_FitsTheColumn()
    {
        Assert.Equal("add1#2/r37", QueueDispatchRules.BulkRowKey("add1#2", 37));
        var longestNodeKey = new string('a', QueueDispatchRules.MaxNodeKeyLength - QueueDispatchRules.RowKeySuffixReserve);
        Assert.True(QueueDispatchRules.BulkRowKey(longestNodeKey, int.MaxValue).Length <= QueueDispatchRules.MaxNodeKeyLength);
    }

    /// <summary>The new codes have fixed, value-free text.</summary>
    [Fact]
    public void NewCodes_HaveFixedText()
    {
        foreach (var code in new[] { QueueDispatchCodes.FieldInvalid, QueueDispatchCodes.RowInvalid })
        {
            Assert.Contains(code, QueueDispatchCodes.All);
            Assert.NotEqual(QueueDispatchCodes.FixedText("UNKNOWN"), QueueDispatchCodes.FixedText(code));
        }
    }
}
