// File: VectorTests.cs
// Runs the shared test vectors (src/Expressions/test-vectors/expression-vectors.json) against the C# engine. The TypeScript port in Workflow Studio loads the same
// file, so passing here and there means the two agree. Vector format and the generator forms (concat, repeat, lines, templateConcat, codeUnit, json bindings) are documented in
// src/Expressions/GRAMMAR.md. The sibling file expression-vectors.meta.json holds the exact counts, which the first test pins (a vector cannot be dropped silently).

using System.Globalization;
using System.Text;
using System.Text.Json;
using AgentPlatform.Expressions.Domain;
using Xunit;

namespace AgentPlatform.Expressions.Tests;

/// <summary>The shared vector file, run against the engine.</summary>
public sealed class VectorTests
{
    private static readonly Lazy<JsonElement[]> Vectors = new(() =>
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Vectors", "expression-vectors.json");
        var document = JsonDocument.Parse(File.ReadAllText(path, Encoding.UTF8));
        return document.RootElement.EnumerateArray().Select(e => e.Clone()).ToArray();
    });

    private static readonly Lazy<JsonElement> Meta = new(() =>
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Vectors", "expression-vectors.meta.json");
        return JsonDocument.Parse(File.ReadAllText(path, Encoding.UTF8)).RootElement.Clone();
    });

    /// <summary>The vector indexes, one test case each (the display text is the vector's name).</summary>
    /// <returns>Rows of (index).</returns>
    public static IEnumerable<object[]> Indexes() => Enumerable.Range(0, Vectors.Value.Length).Select(i => new object[] { i });

    /// <summary>The file has exactly the number of vectors the meta file states (all, evaluate and validate), and unique names.</summary>
    /// <remarks>Steps: count the vectors by kind; compare with the meta file's vectorCount, evaluateCount and validateCount; check the names are unique. Adding or removing a vector means updating the meta file in the same commit.</remarks>
    [Fact]
    public void VectorFile_HasTheExactCounts_AndNamesAreUnique()
    {
        var names = Vectors.Value.Select(v => v.GetProperty("name").GetString()!).ToList();
        var validate = Vectors.Value.Count(v => v.TryGetProperty("kind", out var kind) && kind.GetString() == "validate");
        Assert.Equal(Meta.Value.GetProperty("vectorCount").GetInt32(), names.Count);
        Assert.Equal(Meta.Value.GetProperty("validateCount").GetInt32(), validate);
        Assert.Equal(Meta.Value.GetProperty("evaluateCount").GetInt32(), names.Count - validate);
        Assert.Equal(names.Count, names.Distinct().Count());
        Assert.True(names.Count >= 300, "expected a large vector set, found " + names.Count);
    }

    /// <summary>Runs one vector.</summary>
    /// <param name="index">The vector's position in the file.</param>
    /// <remarks>Steps: expand the lines and bindings; for a validate vector compare the per-line diagnostics; otherwise evaluate and compare the values or the error.</remarks>
    [Theory]
    [MemberData(nameof(Indexes))]
    public void Vector_MatchesTheEngine(int index)
    {
        var vector = Vectors.Value[index];
        var name = vector.GetProperty("name").GetString()!;
        var lines = ExpandLines(vector.GetProperty("lines"));
        var kind = vector.TryGetProperty("kind", out var k) ? k.GetString() : "evaluate";
        var expected = vector.GetProperty("expected");

        if (kind == "validate")
        {
            AssertValidate(name, lines, expected);
            return;
        }

        var bindings = vector.TryGetProperty("bindings", out var b) ? ReadBindings(b) : new Dictionary<string, BindingValue>();
        var result = ExpressionEngine.Evaluate(string.Join("\n", lines), bindings);
        if (expected.TryGetProperty("error", out var error))
        {
            Assert.True(result.Failure is not null, $"[{name}] expected an error but the evaluation succeeded");
            Assert.Equal(error.GetProperty("code").GetString(), result.Failure!.Code);
            Assert.Equal(error.GetProperty("line").GetInt32(), result.Failure.Line);
            AssertErrorShape(name, error, result.Failure, bindings);
            return;
        }

        Assert.True(result.Failure is null, $"[{name}] expected success but got line {result.Failure?.Line} {result.Failure?.Code}");
        if (expected.TryGetProperty("values", out var values))
        {
            var expectedValues = values.EnumerateObject().ToList();
            Assert.Equal(expectedValues.Select(v => v.Name), result.Values.Select(v => v.Name));
            for (var i = 0; i < expectedValues.Count; i++)
            {
                AssertValue(name, expectedValues[i].Name, expectedValues[i].Value, result.Values[i].Value);
            }

            return;
        }

        Assert.Equal(expected.GetProperty("count").GetInt32(), result.Values.Count);
        if (expected.TryGetProperty("samples", out var samples))
        {
            foreach (var sample in samples.EnumerateObject())
            {
                AssertValue(name, sample.Name, sample.Value, result.Values.Single(v => v.Name == sample.Name).Value);
            }
        }

        if (expected.TryGetProperty("lengths", out var lengths))
        {
            foreach (var length in lengths.EnumerateObject())
            {
                Assert.Equal(length.Value.GetInt32(), result.Values.Single(v => v.Name == length.Name).Value.TextValue!.Length);
            }
        }
    }

    private static void AssertValidate(string name, IReadOnlyList<string> lines, JsonElement expected)
    {
        var parsed = ExpressionEngine.Parse(lines);
        var expectedLines = expected.GetProperty("lines").EnumerateArray().ToList();
        Assert.True(expectedLines.Count == parsed.Diagnostics.Count, $"[{name}] expected {expectedLines.Count} diagnostics, got {parsed.Diagnostics.Count}");
        for (var i = 0; i < expectedLines.Count; i++)
        {
            var want = expectedLines[i];
            var got = parsed.Diagnostics[i];
            Assert.Equal(want.GetProperty("line").GetInt32(), got.Line);
            Assert.Equal(want.GetProperty("name").GetString(), got.Name);
            Assert.Equal(want.GetProperty("type").GetString(), got.OutputType is null ? null : ExprValue.TypeName(got.OutputType.Value));
            Assert.Equal(want.GetProperty("error").GetString(), got.Error?.Code);
            if (got.Error is not null)
            {
                Assert.Equal(want.GetProperty("column").GetInt32(), got.Error.Column);
                Assert.Equal(want.GetProperty("message").GetString(), got.Error.Message);
                Assert.Equal(want.GetProperty("suggestion").GetString(), got.Error.Suggestion);
                AssertMessageShape(name, got.Error.Line, got.Error.Message, got.Error.Suggestion, new Dictionary<string, BindingValue>());
            }
            else
            {
                Assert.False(want.TryGetProperty("column", out _), $"[{name}] a valid line must not carry a column");
            }
        }
    }

    /// <summary>Checks the structured error of an evaluate vector: code, line, column, message and suggestion, and the message rules.</summary>
    /// <param name="name">The vector name.</param>
    /// <param name="want">The expected error object.</param>
    /// <param name="got">The engine's failure.</param>
    /// <param name="bindings">The vector's bindings (their text values must not appear in the message).</param>
    private static void AssertErrorShape(string name, JsonElement want, ExpressionFailure got, IReadOnlyDictionary<string, BindingValue> bindings)
    {
        Assert.True(want.GetProperty("column").GetInt32() == got.Column, $"[{name}] column expected {want.GetProperty("column").GetInt32()} but was {got.Column}");
        Assert.True(want.GetProperty("message").GetString() == got.Message, $"[{name}] message expected '{want.GetProperty("message").GetString()}' but was '{got.Message}'");
        Assert.Equal(want.GetProperty("suggestion").GetString(), got.Suggestion);
        AssertMessageShape(name, got.Line, got.Message, got.Suggestion, bindings);
    }

    /// <summary>The message rules: "Line n: ..." on one line, the suggestion as the last sentence, and no bound text value in it.</summary>
    /// <param name="name">The vector name.</param>
    /// <param name="line">The failure line.</param>
    /// <param name="message">The message.</param>
    /// <param name="suggestion">The suggestion, or null.</param>
    /// <param name="bindings">The vector's bindings.</param>
    private static void AssertMessageShape(string name, int line, string message, string? suggestion, IReadOnlyDictionary<string, BindingValue> bindings)
    {
        Assert.StartsWith($"Line {line}: ", message, StringComparison.Ordinal);
        Assert.DoesNotContain("\n", message);
        Assert.DoesNotContain("\r", message);
        Assert.True(message.Length < 2000, $"[{name}] message length {message.Length}");
        if (suggestion is not null)
        {
            Assert.EndsWith(" " + suggestion, message, StringComparison.Ordinal);
        }

        foreach (var binding in bindings.Values)
        {
            if (binding.Value is { Type: ExprType.Text } text && text.TextValue!.Length >= 4)
            {
                Assert.DoesNotContain(text.TextValue, message, StringComparison.Ordinal);
            }
        }
    }

    private static void AssertValue(string vector, string name, JsonElement want, ExprValue got)
    {
        Assert.True(want.GetProperty("type").GetString() == ExprValue.TypeName(got.Type), $"[{vector}] {name}: type {ExprValue.TypeName(got.Type)}");
        var value = want.GetProperty("value");
        var expectedText = value.ValueKind switch
        {
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => value.GetString()!
        };
        Assert.True(expectedText == got.ToCanonicalString(), $"[{vector}] {name}: expected '{expectedText}' but got '{got.ToCanonicalString()}'");
    }

    private static List<string> ExpandLines(JsonElement lines)
    {
        var result = new List<string>();
        foreach (var item in lines.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String)
            {
                result.Add(item.GetString()!);
            }
            else if (item.TryGetProperty("concat", out var concat))
            {
                result.Add(Concat(concat));
            }
            else
            {
                var spec = item.GetProperty("lines");
                var count = spec.GetProperty("count").GetInt32();
                var template = spec.TryGetProperty("template", out var plain) ? plain.GetString()! : Concat(spec.GetProperty("templateConcat"));
                for (var i = 1; i <= count; i++)
                {
                    result.Add(template.Replace("{i}", i.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal));
                }
            }
        }

        return result;
    }

    private static string Concat(JsonElement parts)
    {
        var builder = new StringBuilder();
        foreach (var part in parts.EnumerateArray())
        {
            if (part.ValueKind == JsonValueKind.String)
            {
                builder.Append(part.GetString());
            }
            else if (part.TryGetProperty("codeUnit", out var codeUnit))
            {
                builder.Append((char)codeUnit.GetInt32());
            }
            else
            {
                var unit = part.GetProperty("repeat").GetString()!;
                for (var i = 0; i < part.GetProperty("count").GetInt32(); i++)
                {
                    builder.Append(unit);
                }
            }
        }

        return builder.ToString();
    }

    private static Dictionary<string, BindingValue> ReadBindings(JsonElement bindings)
    {
        var result = new Dictionary<string, BindingValue>(StringComparer.Ordinal);
        foreach (var property in bindings.EnumerateObject())
        {
            result[property.Name] = ReadBinding(property.Value);
        }

        return result;
    }

    private static BindingValue ReadBinding(JsonElement binding)
    {
        if (binding.TryGetProperty("json", out var json))
        {
            return JsonValues.FromJson(json.GetString()!);
        }

        if (binding.TryGetProperty("jsonConcat", out var jsonConcat))
        {
            return JsonValues.FromJson(Concat(jsonConcat));
        }

        if (binding.TryGetProperty("error", out var error))
        {
            return BindingValue.Failed(error.GetString()!);
        }

        return BindingValue.Of(ReadTyped(binding));
    }

    private static ExprValue ReadTyped(JsonElement typed)
    {
        switch (typed.GetProperty("type").GetString())
        {
            case "number":
                Assert.True(DecimalMath.TryParse(typed.GetProperty("value").GetString()!, allowSignAndExponent: true, out var number));
                return ExprValue.FromNumber(number);
            case "text":
                if (typed.TryGetProperty("repeat", out var repeat))
                {
                    return ExprValue.FromText(string.Concat(Enumerable.Repeat(typed.GetProperty("unit").GetString()!, repeat.GetInt32())));
                }

                return ExprValue.FromText(typed.GetProperty("value").GetString()!);
            case "bool":
                return ExprValue.FromBool(typed.GetProperty("value").GetBoolean());
            case "list":
            {
                var rows = new List<IReadOnlyDictionary<string, ExprValue>>();
                if (typed.TryGetProperty("repeat", out var times))
                {
                    var row = ReadRow(typed.GetProperty("row"));
                    for (var i = 0; i < times.GetInt32(); i++)
                    {
                        rows.Add(row);
                    }
                }
                else
                {
                    rows.AddRange(typed.GetProperty("value").EnumerateArray().Select(ReadRow));
                }

                return ExprValue.FromList(rows);
            }

            default:
                throw new InvalidOperationException("unknown vector type");
        }
    }

    private static IReadOnlyDictionary<string, ExprValue> ReadRow(JsonElement row) =>
        row.EnumerateObject().ToDictionary(p => p.Name, p => ReadTyped(p.Value), StringComparer.Ordinal);
}
