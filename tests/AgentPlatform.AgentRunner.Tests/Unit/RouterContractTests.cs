// File: RouterContractTests.cs
// Pure tests of the shared Router rules (build-router-step, 17.1a): RouterContract in AgentContracts, used by the Registry's publish check, the Runner's activity and mirrored by
// Studio. Proves: the output schema's enum is built from the drawn lines (two different line sets give two different enums, nothing comes from a code list); the real JSON Schema
// validator refuses an invented line and accepts a drawn one; the lines are validated (names, descriptions, duplicates, at least two, the required fallback); the agent shape rule
// accepts the Classifier / Router template's own schemas and refuses others; the reason is bounded and cleaned. Uses the real JsonSchemaValidator and the real template file.

namespace AgentPlatform.AgentRunner.Tests.Unit;

using System.Text.Json;
using AgentPlatform.AgentContracts;
using Xunit;

/// <summary>Tests of <see cref="RouterContract"/>.</summary>
public sealed class RouterContractTests
{
    private static string LinesJson(params (string Edge, string Name, string Description)[] lines) =>
        JsonSerializer.Serialize(lines.Select(l => new { edgeId = l.Edge, name = l.Name, description = l.Description }));

    private static Dictionary<string, string> Props(string lines, string? fallback) =>
        fallback is null ? new() { ["Lines"] = lines } : new() { ["Lines"] = lines, ["FallbackLine"] = fallback };

    private static readonly (string, string, string)[] Three =
    {
        ("e1", "invoice", "An invoice."),
        ("e2", "complaint", "An unhappy sender."),
        ("e3", "other", "Anything else."),
    };

    /// <summary>The Classifier / Router starter template's own schemas, read from the real template file.</summary>
    private static (string Input, string Output) TemplateSchemas()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "src", "AgentCatalog", "AgentPlatform.AgentCatalog.Application", "Templates", "Definitions", "classifier-router.template.json")))
        {
            directory = directory.Parent;
        }

        Assert.NotNull(directory);
        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory!.FullName, "src", "AgentCatalog", "AgentPlatform.AgentCatalog.Application", "Templates", "Definitions", "classifier-router.template.json")));
        return (document.RootElement.GetProperty("inputSchema").GetRawText(), document.RootElement.GetProperty("outputSchema").GetRawText());
    }

    /// <summary>Valid lines with a fallback parse with no problem and keep drawn order.</summary>
    [Fact]
    public void Parse_ValidLines_NoProblems()
    {
        var set = RouterContract.Parse(Props(LinesJson(Three), "other"));

        Assert.True(set.IsValid);
        Assert.Equal(new[] { "invoice", "complaint", "other" }, set.Lines.Select(l => l.Name));
        Assert.Equal("e3", set.Fallback!.EdgeId);
    }

    /// <summary>A Router without a fallback is refused with ROUTER_FALLBACK_MISSING; one naming a line that is not drawn is ROUTER_FALLBACK_UNKNOWN.</summary>
    [Fact]
    public void Parse_FallbackIsRequiredAndMustBeDrawn()
    {
        Assert.Contains(RouterContract.Parse(Props(LinesJson(Three), null)).Problems, p => p.Code == "ROUTER_FALLBACK_MISSING");
        Assert.Contains(RouterContract.Parse(Props(LinesJson(Three), "   ")).Problems, p => p.Code == "ROUTER_FALLBACK_MISSING");
        Assert.Contains(RouterContract.Parse(Props(LinesJson(Three), "nope")).Problems, p => p.Code == "ROUTER_FALLBACK_UNKNOWN");
    }

    /// <summary>Fewer than two lines, bad or duplicate names, missing descriptions and unreadable lines each have their own code.</summary>
    [Fact]
    public void Parse_RefusesBadLines()
    {
        Assert.Contains(RouterContract.Parse(Props(LinesJson(("e1", "a", "A.")), "a")).Problems, p => p.Code == "ROUTER_LINES_TOO_FEW");
        Assert.Contains(RouterContract.Parse(Props(LinesJson(("e1", "a b", "A."), ("e2", "b", "B.")), "b")).Problems, p => p.Code == "ROUTER_LINE_NAME_INVALID");
        Assert.Contains(RouterContract.Parse(Props(LinesJson(("e1", "a", "A."), ("e2", "a", "B.")), "a")).Problems, p => p.Code == "ROUTER_LINE_NAME_DUPLICATE");
        Assert.Contains(RouterContract.Parse(Props(LinesJson(("e1", "a", "A."), ("e2", "b", "  ")), "a")).Problems, p => p.Code == "ROUTER_LINE_DESCRIPTION_MISSING");
        Assert.Contains(RouterContract.Parse(Props("not json", "a")).Problems, p => p.Code == "ROUTER_LINES_INVALID");
        Assert.Contains(RouterContract.Parse(new Dictionary<string, string>()).Problems, p => p.Code == "ROUTER_LINES_INVALID");
        var many = Enumerable.Range(0, RouterContract.MaxLines + 1).Select(i => ($"e{i}", $"l{i}", "d")).ToArray();
        Assert.Contains(RouterContract.Parse(Props(LinesJson(many), "l0")).Problems, p => p.Code == "ROUTER_LINES_TOO_MANY");
    }

    /// <summary>The output schema's enum is exactly the drawn lines, so two different line sets give two different enums (nothing is read from a list in code).</summary>
    [Fact]
    public void OutputSchema_EnumIsBuiltFromTheDrawnLines()
    {
        var first = RouterContract.Parse(Props(LinesJson(Three), "other")).Lines;
        var second = RouterContract.Parse(Props(LinesJson(("x1", "approve", "Fine."), ("x2", "reject", "Not fine.")), "reject")).Lines;

        static string[] EnumOf(string schema) => JsonDocument.Parse(schema).RootElement.GetProperty("properties").GetProperty("category").GetProperty("enum").EnumerateArray().Select(e => e.GetString()!).ToArray();

        Assert.Equal(new[] { "invoice", "complaint", "other" }, EnumOf(RouterContract.BuildOutputSchema(first)));
        Assert.Equal(new[] { "approve", "reject" }, EnumOf(RouterContract.BuildOutputSchema(second)));
        Assert.Empty(JsonSchemaValidator.Default.ValidateSchemaDocument(RouterContract.BuildOutputSchema(first)));
    }

    /// <summary>The real validator accepts a drawn line and refuses an invented one, a missing reason and extra members.</summary>
    [Fact]
    public void OutputSchema_RefusesAnInventedLine()
    {
        var schema = RouterContract.BuildOutputSchema(RouterContract.Parse(Props(LinesJson(Three), "other")).Lines);

        Assert.Empty(JsonSchemaValidator.Default.Validate(schema, "{\"category\":\"invoice\",\"reason\":\"It is an invoice.\"}"));
        Assert.NotEmpty(JsonSchemaValidator.Default.Validate(schema, "{\"category\":\"refund\",\"reason\":\"x\"}"));
        Assert.NotEmpty(JsonSchemaValidator.Default.Validate(schema, "{\"category\":\"invoice\"}"));
        Assert.NotEmpty(JsonSchemaValidator.Default.Validate(schema, "{\"category\":\"invoice\",\"reason\":\"x\",\"extra\":1}"));
    }

    /// <summary>The agent receives the Classifier / Router input shape, and the Classifier / Router template's own input schema accepts it.</summary>
    [Fact]
    public void BuildInput_FitsTheClassifierTemplateInput()
    {
        var (input, _) = TemplateSchemas();
        var lines = RouterContract.Parse(Props(LinesJson(Three), "other")).Lines;

        var text = RouterContract.BuildInput("Please find invoice 17 attached", lines);
        var asJson = RouterContract.BuildInput("{\"subject\":\"Invoice 17\"}", lines);

        Assert.Empty(JsonSchemaValidator.Default.Validate(input, text));
        Assert.Empty(JsonSchemaValidator.Default.Validate(input, asJson));
        var document = JsonDocument.Parse(text).RootElement;
        Assert.Equal("Please find invoice 17 attached", document.GetProperty("item").GetString());
        Assert.Equal("invoice", document.GetProperty("categories")[0].GetProperty("id").GetString());
        Assert.Equal(JsonValueKind.Object, JsonDocument.Parse(asJson).RootElement.GetProperty("item").ValueKind);
    }

    /// <summary>The Classifier / Router template's schemas fit; a schema-less agent, a missing field, an extra required field and an agent with tools do not.</summary>
    [Fact]
    public void CheckAgentShape_AcceptsTheTemplate_AndRefusesOthers()
    {
        var (input, output) = TemplateSchemas();

        Assert.Null(RouterContract.CheckAgentShape(input, output, 0));
        Assert.NotNull(RouterContract.CheckAgentShape(null, null, 0));
        Assert.NotNull(RouterContract.CheckAgentShape(input, null, 0));
        Assert.NotNull(RouterContract.CheckAgentShape(input, output, 1));
        Assert.NotNull(RouterContract.CheckAgentShape("{\"type\":\"object\",\"properties\":{\"text\":{\"type\":\"string\"}}}", output, 0));
        Assert.NotNull(RouterContract.CheckAgentShape(input, "{\"type\":\"object\",\"properties\":{\"category\":{\"type\":\"string\"},\"reason\":{\"type\":\"string\"},\"extra\":{\"type\":\"string\"}},\"required\":[\"category\",\"reason\",\"extra\"]}", 0));
        Assert.NotNull(RouterContract.CheckAgentShape(input, "{\"type\":\"object\",\"properties\":{\"verdict\":{\"type\":\"string\"}}}", 0));
    }

    /// <summary>The reason is untrusted: control characters become spaces, whitespace collapses, and it is cut at the bound.</summary>
    [Fact]
    public void Sanitize_BoundsAndCleansTheReason()
    {
        Assert.Equal("one two three", RouterContract.Sanitize("one\r\ntwo\u0007  three"));
        Assert.Equal(string.Empty, RouterContract.Sanitize(null));
        Assert.Equal(RouterContract.MaxReasonLength, RouterContract.Sanitize(new string('x', 5000)).Length);
    }

    /// <summary>A line name with a trailing newline is refused (.NET "$" would accept it; the published pattern is anchored with end-of-text), as Studio refuses it.</summary>
    [Theory]
    [InlineData("a\n")]
    [InlineData("invoice\n")]
    [InlineData("\na")]
    public void Parse_RefusesANameWithANewline(string name)
    {
        var set = RouterContract.Parse(Props(LinesJson(("e1", name, "A."), ("e2", "b", "B.")), "b"));

        Assert.Contains(set.Problems, p => p.Code == "ROUTER_LINE_NAME_INVALID");
        Assert.Equal("^[A-Za-z0-9_.-]{1,64}$", RouterContract.NamePattern);
    }

    /// <summary>Bidi overrides, zero-width characters, the BOM and line or paragraph separators become spaces; the cut never splits a surrogate pair.</summary>
    [Fact]
    public void Sanitize_StripsFormatCharacters_AndDoesNotSplitASurrogatePair()
    {
        Assert.Equal("pay a b c d e", RouterContract.Sanitize("pay\u202Ea\u200Bb\u2066c\uFEFFd\u2028e"));
        Assert.DoesNotContain(RouterContract.Sanitize("x\u202Ey\u200Bz"), c => c is '\u202E' or '\u200B');

        var atTheCut = new string('x', RouterContract.MaxReasonLength - 1) + "\U0001F600tail";
        var cut = RouterContract.Sanitize(atTheCut);
        Assert.Equal(RouterContract.MaxReasonLength - 1, cut.Length);
        Assert.DoesNotContain(cut, char.IsSurrogate);
        Assert.True(RouterContract.Cut(new string('y', 5000)).Length <= RouterContract.MaxReasonLength);
    }
}
