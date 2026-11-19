// File: StarterValidatorLabTableTests.cs
// Table-driven contract test of the Validator starter template against EVERY case of the demo lab answer key (demo-lab/README.md, "Case types and
// expected outcomes"): clean, price_mismatch, quantity_mismatch, missing_po, duplicate, unknown_vendor, partial_delivery (billed_received, over_received),
// tax_error (tax_over, tax_under), rounding, credit_note, foreign_currency, multi_page (18 lines) and scanned. Each row carries small realistic subject and
// reference data that satisfies the template's input schema, the expected verdict and the expected reason codes. The test proves three things:
//   1. the row's literal expectation equals the README answer key (the key is parsed from the file, so the table cannot drift from the lab);
//   2. an independent C# oracle that applies the rules written in the template's instructions (same order, same tolerances) gives the same answer for the
//      row data, so the rows really exercise each rule;
//   3. scripting the model to submit that answer passes the real envelope and output-schema validation in the real Harness loop, every code is one of the
//      nine allowed codes, and the old spelling QTY_EXCEEDS_RECEIPT or a verdict outside pass/fail/needs_review is refused after exactly one repair.
// Money is decimal throughout. No database and no real model are used.

using System.Text.Json;
using System.Text.Json.Nodes;
using AgentPlatform.AgentCatalog.Application.Templates;
using AgentPlatform.AgentContracts;
using AgentPlatform.AgentHarness.Application.Dtos;
using Xunit;
using static AgentPlatform.AgentCatalog.Tests.Contract.StarterAgentHarnessKit;

namespace AgentPlatform.AgentCatalog.Tests.Contract;

/// <summary>Lab answer key table tests for the Validator template; see the file header.</summary>
public sealed class StarterValidatorLabTableTests
{
    private static readonly string[] AllowedCodes =
    {
        "PRICE_MISMATCH", "QTY_EXCEEDS_RECEIVED", "PO_NOT_FOUND", "DUPLICATE_INVOICE", "VENDOR_NOT_FOUND",
        "TAX_MISMATCH", "CURRENCY_MISMATCH", "CREDIT_NOTE", "NEEDS_OCR",
    };

    /// <summary>The price tolerance the instructions state (a unit price differing by MORE than this is a mismatch).</summary>
    private const decimal PriceTolerance = 0.01m;

    /// <summary>The tax and total tolerance the instructions state (a difference of MORE than this is a mismatch).</summary>
    private const decimal TaxTolerance = 0.05m;

    /// <summary>One table row: a lab case (and variant), its data, and the literal expectation.</summary>
    /// <param name="Case">The lab case type.</param>
    /// <param name="Variant">The variant, or an empty string.</param>
    /// <param name="Subject">The subject input.</param>
    /// <param name="Reference">The reference input.</param>
    /// <param name="ExpectedVerdict">pass, fail or needs_review.</param>
    /// <param name="ExpectedCodes">The expected reason codes (empty for pass).</param>
    private sealed record Row(string Case, string Variant, JsonObject Subject, JsonObject Reference, string ExpectedVerdict, string[] ExpectedCodes)
    {
        /// <summary>The stable key a theory passes around.</summary>
        public string Key => Variant.Length == 0 ? Case : Case + "/" + Variant;

        /// <summary>The validator input document.</summary>
        public string InputJson => new JsonObject
        {
            ["subject"] = JsonNode.Parse(Subject.ToJsonString()),
            ["reference"] = JsonNode.Parse(Reference.ToJsonString()),
            ["rules"] = new JsonArray("Match the purchase order and the goods receipts of the purchase order."),
        }.ToJsonString();
    }

    private static readonly IReadOnlyList<Row> Rows = BuildRows();

    /// <summary>Every row key, for the theories.</summary>
    public static IEnumerable<object[]> RowKeys() => Rows.Select(r => new object[] { r.Key });

    /// <summary>Builds one invoice line.</summary>
    /// <param name="description">The item.</param>
    /// <param name="quantity">The billed quantity.</param>
    /// <param name="unitPrice">The billed unit price.</param>
    /// <param name="amount">The line amount as printed (null computes quantity times price).</param>
    /// <returns>The line object.</returns>
    private static JsonObject Line(string description, decimal quantity, decimal unitPrice, decimal? amount = null) => new()
    {
        ["description"] = description,
        ["quantity"] = quantity,
        ["unitPrice"] = unitPrice,
        ["amount"] = amount ?? quantity * unitPrice,
    };

    /// <summary>Builds a subject (an extracted invoice).</summary>
    /// <param name="invoiceNumber">The invoice number.</param>
    /// <param name="po">The purchase order number, or null.</param>
    /// <param name="currency">The currency code.</param>
    /// <param name="lines">The invoice lines.</param>
    /// <param name="tax">The stated tax.</param>
    /// <param name="vendor">The vendor name.</param>
    /// <returns>The subject; subtotal is the sum of the printed line amounts and total is subtotal plus tax.</returns>
    private static JsonObject Subject(string invoiceNumber, string? po, string currency, JsonObject[] lines, decimal tax, string vendor = "Acme Industrial Supply")
    {
        var subtotal = lines.Sum(l => l["amount"]!.GetValue<decimal>());
        return new JsonObject
        {
            ["vendorName"] = vendor,
            ["invoiceNumber"] = invoiceNumber,
            ["poNumber"] = po,
            ["currency"] = currency,
            ["lines"] = new JsonArray(lines.Select(l => (JsonNode)l.DeepClone()).ToArray()),
            ["subtotal"] = subtotal,
            ["tax"] = tax,
            ["total"] = subtotal + tax,
            ["documentStatus"] = "OK",
        };
    }

    /// <summary>Builds the reference data.</summary>
    /// <param name="vendorFound">Whether the ERP knows the vendor.</param>
    /// <param name="poFound">Whether the ERP has the purchase order.</param>
    /// <param name="poCurrency">The purchase order currency.</param>
    /// <param name="poLines">The purchase order lines: item, price, ordered, received across all receipts.</param>
    /// <param name="alreadyRegistered">Whether the vendor and invoice number are already registered.</param>
    /// <returns>The reference object.</returns>
    private static JsonObject Reference(bool vendorFound, bool poFound, string poCurrency, (string Item, decimal Price, decimal Ordered, decimal Received)[] poLines, bool alreadyRegistered = false) => new()
    {
        ["vendorFound"] = vendorFound,
        ["purchaseOrder"] = new JsonObject
        {
            ["found"] = poFound,
            ["currency"] = poCurrency,
            ["lines"] = new JsonArray(poLines.Select(l => (JsonNode)new JsonObject
            {
                ["description"] = l.Item,
                ["unitPrice"] = l.Price,
                ["quantityOrdered"] = l.Ordered,
                ["receivedTotal"] = l.Received,
            }).ToArray()),
        },
        ["alreadyRegistered"] = alreadyRegistered,
        ["taxRate"] = 0.08m,
    };

    /// <summary>Builds the table.</summary>
    /// <returns>One row per lab case and variant.</returns>
    private static IReadOnlyList<Row> BuildRows()
    {
        const string hose = "Hydraulic hose 2in";
        const string freight = "Freight";
        var normalPo = new[] { (hose, 125.50m, 4m, 4m), (freight, 48m, 1m, 1m) };
        JsonObject[] LinesOf(decimal hoseQty, decimal hosePrice, decimal? hoseAmount = null) => new[] { Line(hose, hoseQty, hosePrice, hoseAmount), Line(freight, 1, 48) };
        var rows = new List<Row>
        {
            new("clean", "", Subject("INV-1001", "PO-5521", "USD", LinesOf(4, 125.50m), 44.00m), Reference(true, true, "USD", normalPo), "pass", Array.Empty<string>()),
            new("price_mismatch", "", Subject("INV-1002", "PO-5521", "USD", LinesOf(4, 130.00m), 45.44m), Reference(true, true, "USD", normalPo), "fail", new[] { "PRICE_MISMATCH" }),
            new("quantity_mismatch", "", Subject("INV-1003", "PO-5521", "USD", LinesOf(6, 125.50m), 64.08m), Reference(true, true, "USD", new[] { (hose, 125.50m, 6m, 4m), (freight, 48m, 1m, 1m) }), "fail", new[] { "QTY_EXCEEDS_RECEIVED" }),
            new("missing_po", "", Subject("INV-1004", "PO-9999", "USD", LinesOf(4, 125.50m), 44.00m), Reference(true, false, "USD", Array.Empty<(string, decimal, decimal, decimal)>()), "fail", new[] { "PO_NOT_FOUND" }),
            new("duplicate", "", Subject("INV-1005", "PO-5521", "USD", LinesOf(4, 125.50m), 44.00m), Reference(true, true, "USD", normalPo, alreadyRegistered: true), "fail", new[] { "DUPLICATE_INVOICE" }),
            new("unknown_vendor", "", Subject("INV-1006", "PO-5521", "USD", LinesOf(4, 125.50m), 44.00m, "Nobody Trading Ltd"), Reference(false, true, "USD", normalPo), "fail", new[] { "VENDOR_NOT_FOUND" }),
            new("partial_delivery", "billed_received", Subject("INV-1007", "PO-5530", "USD", LinesOf(6, 125.50m), 64.08m), Reference(true, true, "USD", new[] { (hose, 125.50m, 10m, 6m), (freight, 48m, 1m, 1m) }), "pass", Array.Empty<string>()),
            new("partial_delivery", "over_received", Subject("INV-1008", "PO-5530", "USD", LinesOf(8, 125.50m), 84.16m), Reference(true, true, "USD", new[] { (hose, 125.50m, 10m, 6m), (freight, 48m, 1m, 1m) }), "fail", new[] { "QTY_EXCEEDS_RECEIVED" }),
            new("tax_error", "tax_over", Subject("INV-1009", "PO-5521", "USD", LinesOf(4, 125.50m), 50.00m), Reference(true, true, "USD", normalPo), "fail", new[] { "TAX_MISMATCH" }),
            new("tax_error", "tax_under", Subject("INV-1010", "PO-5521", "USD", LinesOf(4, 125.50m), 38.00m), Reference(true, true, "USD", normalPo), "fail", new[] { "TAX_MISMATCH" }),
            new("rounding", "", Subject("INV-1011", "PO-5521", "USD", LinesOf(4, 125.50m, 502.01m), 44.00m), Reference(true, true, "USD", normalPo), "pass", Array.Empty<string>()),
            new("credit_note", "", Subject("CN-2001", "PO-5521", "USD", new[] { Line(hose, -2, 125.50m) }, -20.08m), Reference(true, true, "USD", normalPo), "fail", new[] { "CREDIT_NOTE" }),
            new("foreign_currency", "", Subject("INV-1012", "PO-5521", "EUR", LinesOf(4, 125.50m), 44.00m), Reference(true, true, "USD", normalPo), "fail", new[] { "CURRENCY_MISMATCH" }),
        };

        var manyPo = Enumerable.Range(0, 18).Select(i => ($"Item {i + 1}", 10m + i, 1m, 1m)).ToArray();
        var manyLines = Enumerable.Range(0, 18).Select(i => Line($"Item {i + 1}", 1, 10m + i)).ToArray();
        rows.Add(new("multi_page", "", Subject("INV-1013", "PO-5540", "USD", manyLines, 26.64m), Reference(true, true, "USD", manyPo), "pass", Array.Empty<string>()));
        rows.Add(new("scanned", "", new JsonObject { ["documentStatus"] = "NEEDS_OCR", ["invoiceNumber"] = "INV-1014" }, Reference(true, true, "USD", normalPo), "needs_review", new[] { "NEEDS_OCR" }));
        return rows;
    }

    /// <summary>Finds the demo lab README by walking up from the test output folder.</summary>
    /// <returns>The README text.</returns>
    private static string ReadLabReadme()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "demo-lab", "README.md");
            if (File.Exists(candidate))
            {
                return File.ReadAllText(candidate);
            }
        }

        throw new FileNotFoundException("demo-lab/README.md was not found above " + AppContext.BaseDirectory);
    }

    /// <summary>Reads the answer key table from the README.</summary>
    /// <returns>Case type to the lab's outcome cell and reason cell.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Find the "Case types and expected outcomes" heading and take the table rows after it (until the first non-table line).
    /// 2. Split each row on '|' and take the case (first cell), outcome (third) and reason (fourth), with backticks removed.
    /// </remarks>
    private static Dictionary<string, (string Outcome, string Reason)> ReadAnswerKey()
    {
        var lines = ReadLabReadme().Split('\n').Select(l => l.TrimEnd('\r')).ToList();
        var start = lines.FindIndex(l => l.StartsWith("## Case types and expected outcomes", StringComparison.Ordinal));
        Assert.True(start >= 0, "The README no longer has the answer key heading.");
        var key = new Dictionary<string, (string, string)>(StringComparer.Ordinal);
        var inTable = false;
        foreach (var line in lines.Skip(start + 1))
        {
            if (!line.StartsWith('|'))
            {
                if (inTable)
                {
                    break;
                }

                continue;
            }

            inTable = true;
            var cells = line.Trim().Trim('|').Split('|').Select(c => c.Trim().Replace("`", string.Empty)).ToArray();
            if (cells.Length < 4 || cells[0] == "Case type" || cells[0].StartsWith("---", StringComparison.Ordinal))
            {
                continue;
            }

            key[cells[0]] = (cells[2], cells[3]);
        }

        return key;
    }

    /// <summary>The codes the README expects for a row: the reason cell, split on ';' and indexed by variant for partial_delivery; "none" means no code.</summary>
    /// <param name="row">The row.</param>
    /// <returns>The sorted expected codes.</returns>
    private static string[] ReadmeCodes(Row row)
    {
        var (_, reason) = ReadAnswerKey()[row.Case];
        var cell = reason;
        if (row.Case == "partial_delivery")
        {
            var parts = reason.Split(';').Select(p => p.Trim()).ToArray();
            cell = parts[row.Variant == "billed_received" ? 0 : 1];
        }

        return cell == "none" ? Array.Empty<string>() : cell.Split(',').Select(c => c.Trim()).OrderBy(c => c, StringComparer.Ordinal).ToArray();
    }

    /// <summary>The independent oracle: applies the rules the template instructions state to the row's input.</summary>
    /// <param name="row">The row.</param>
    /// <returns>The verdict and the sorted codes.</returns>
    /// <remarks>
    /// Steps:
    /// 1. NEEDS_OCR first: needs_review with only that code.
    /// 2. Credit note (a negative quantity or total), vendor not found, purchase order missing, duplicate, in that order.
    /// 3. Currency differs from the purchase order: CURRENCY_MISMATCH, and no amount is compared across currencies.
    /// 4. Same currency: a line billing more than the total received is QTY_EXCEEDS_RECEIVED; a unit price differing by more than 0.01 is PRICE_MISMATCH.
    /// 5. Tax differing from subtotal times the rate by more than 0.05, or a total that is not subtotal plus tax within 0.05, is TAX_MISMATCH.
    /// 6. No code is pass; otherwise fail.
    /// </remarks>
    private static (string Verdict, string[] Codes) Oracle(Row row)
    {
        var subject = row.Subject;
        var reference = row.Reference;
        if (subject["documentStatus"]?.GetValue<string>() == "NEEDS_OCR")
        {
            return ("needs_review", new[] { "NEEDS_OCR" });
        }

        var codes = new List<string>();
        var lines = subject["lines"]!.AsArray().Select(l => l!.AsObject()).ToList();
        if (lines.Any(l => l["quantity"]!.GetValue<decimal>() < 0) || subject["total"]!.GetValue<decimal>() < 0)
        {
            codes.Add("CREDIT_NOTE");
        }

        if (!reference["vendorFound"]!.GetValue<bool>())
        {
            codes.Add("VENDOR_NOT_FOUND");
        }

        var po = reference["purchaseOrder"]!.AsObject();
        var poFound = subject["poNumber"] is not null && po["found"]!.GetValue<bool>();
        if (!poFound)
        {
            codes.Add("PO_NOT_FOUND");
        }

        if (reference["alreadyRegistered"]!.GetValue<bool>())
        {
            codes.Add("DUPLICATE_INVOICE");
        }

        if (poFound)
        {
            if (subject["currency"]!.GetValue<string>() != po["currency"]!.GetValue<string>())
            {
                codes.Add("CURRENCY_MISMATCH");
            }
            else
            {
                var poLines = po["lines"]!.AsArray().Select(l => l!.AsObject()).ToDictionary(l => l["description"]!.GetValue<string>());
                if (lines.Any(l => l["quantity"]!.GetValue<decimal>() > poLines[l["description"]!.GetValue<string>()]["receivedTotal"]!.GetValue<decimal>()))
                {
                    codes.Add("QTY_EXCEEDS_RECEIVED");
                }

                if (lines.Any(l => Math.Abs(l["unitPrice"]!.GetValue<decimal>() - poLines[l["description"]!.GetValue<string>()]["unitPrice"]!.GetValue<decimal>()) > PriceTolerance))
                {
                    codes.Add("PRICE_MISMATCH");
                }
            }
        }

        var subtotal = subject["subtotal"]!.GetValue<decimal>();
        var tax = subject["tax"]!.GetValue<decimal>();
        var impliedTax = subtotal * reference["taxRate"]!.GetValue<decimal>();
        if (Math.Abs(tax - impliedTax) > TaxTolerance || Math.Abs(subject["total"]!.GetValue<decimal>() - (subtotal + tax)) > TaxTolerance)
        {
            codes.Add("TAX_MISMATCH");
        }

        return (codes.Count == 0 ? "pass" : "fail", codes.OrderBy(c => c, StringComparer.Ordinal).ToArray());
    }

    /// <summary>Builds the result JSON a correct model submits for a row.</summary>
    /// <param name="row">The row.</param>
    /// <returns>The result JSON (verdict and findings).</returns>
    private static string ExpectedResult(Row row) => new JsonObject
    {
        ["verdict"] = row.ExpectedVerdict,
        ["findings"] = new JsonArray(row.ExpectedCodes.Select(c => (JsonNode)new JsonObject { ["code"] = c, ["message"] = "Rule " + c + " applies to this invoice." }).ToArray()),
    }.ToJsonString();

    /// <summary>The table covers every lab case type and variant the README lists.</summary>
    [Fact]
    public void Table_CoversEveryLabCase()
    {
        var key = ReadAnswerKey();
        Assert.Equal(13, key.Count);
        foreach (var caseType in key.Keys)
        {
            Assert.Contains(Rows, r => r.Case == caseType);
        }

        Assert.Equal(new[] { "billed_received", "over_received" }, Rows.Where(r => r.Case == "partial_delivery").Select(r => r.Variant).ToArray());
        Assert.Equal(new[] { "tax_over", "tax_under" }, Rows.Where(r => r.Case == "tax_error").Select(r => r.Variant).ToArray());
        Assert.Equal(18, Rows.Single(r => r.Case == "multi_page").Subject["lines"]!.AsArray().Count);
    }

    /// <summary>The row data satisfies the template's input schema.</summary>
    /// <param name="key">The row key.</param>
    [Theory]
    [MemberData(nameof(RowKeys))]
    public void RowInput_ValidatesAgainstTheTemplateInputSchema(string key)
    {
        var row = Rows.Single(r => r.Key == key);
        Assert.Empty(JsonSchemaValidator.Default.Validate(AgentTemplateLoader.Find("validator")!.InputSchemaJson!, row.InputJson));
    }

    /// <summary>The row's literal expectation equals the README answer key, and the outcome column agrees with the verdict.</summary>
    /// <param name="key">The row key.</param>
    [Theory]
    [MemberData(nameof(RowKeys))]
    public void RowExpectation_EqualsTheReadmeAnswerKey(string key)
    {
        var row = Rows.Single(r => r.Key == key);
        Assert.Equal(ReadmeCodes(row), row.ExpectedCodes.OrderBy(c => c, StringComparer.Ordinal).ToArray());
        var (outcome, _) = ReadAnswerKey()[row.Case];
        var outcomeForVariant = row.Case == "partial_delivery"
            ? outcome.Split(';').Select(o => o.Trim()).ToArray()[row.Variant == "billed_received" ? 0 : 1]
            : outcome;
        Assert.Equal(row.ExpectedVerdict == "pass" ? "auto_approve" : "exception", outcomeForVariant.Replace("auto_approve for billed_received", "auto_approve").Split(' ')[0]);
    }

    /// <summary>The independent oracle, applying the instructions' rules to the row data, gives exactly the README's expectation.</summary>
    /// <param name="key">The row key.</param>
    [Theory]
    [MemberData(nameof(RowKeys))]
    public void Oracle_AgreesWithTheReadme_ForEveryRow(string key)
    {
        var row = Rows.Single(r => r.Key == key);
        var (verdict, codes) = Oracle(row);
        Assert.Equal(row.ExpectedVerdict, verdict);
        Assert.Equal(ReadmeCodes(row), codes);
    }

    /// <summary>A model that submits the expected envelope is accepted: valid against the output schema, only allowed codes, the README's codes, and no findings for the passing cases.</summary>
    /// <param name="key">The row key.</param>
    [Theory]
    [MemberData(nameof(RowKeys))]
    public async Task ExpectedEnvelope_IsSubmittedAndValid_ForEveryRow(string key)
    {
        var row = Rows.Single(r => r.Key == key);
        var template = AgentTemplateLoader.Find("validator")!;
        var status = row.ExpectedVerdict == "needs_review" ? "needs_review" : "succeeded";
        var run = await RunAsync(template, row.InputJson, new[] { Submit(0, Envelope(status, ExpectedResult(row))) });

        Assert.Equal(HarnessOutcome.ResultSubmitted, run.Result.Outcome);
        Assert.Equal(1, run.Llm.CallCount);
        using var submitted = JsonDocument.Parse(run.Result.SubmittedResultJson!);
        var result = submitted.RootElement.GetProperty("result");
        Assert.Empty(ResultEnvelopeSchema.Validate(JsonSchemaValidator.Default, template.OutputSchemaJson, run.Result.SubmittedResultJson!));
        Assert.Empty(JsonSchemaValidator.Default.Validate(template.OutputSchemaJson!, result.GetRawText()));
        var codes = result.GetProperty("findings").EnumerateArray().Select(f => f.GetProperty("code").GetString()!).ToArray();
        Assert.All(codes, c => Assert.Contains(c, AllowedCodes));
        Assert.Equal(ReadmeCodes(row), codes.OrderBy(c => c, StringComparer.Ordinal).ToArray());
        if (row.Case is "clean" or "rounding" or "multi_page" || row.Key == "partial_delivery/billed_received")
        {
            Assert.Empty(codes);
            Assert.Equal("pass", result.GetProperty("verdict").GetString());
        }
    }

    /// <summary>The old code spelling QTY_EXCEEDS_RECEIPT, and a verdict outside pass, fail and needs_review, are refused after exactly one repair.</summary>
    /// <param name="badResult">The refused result JSON.</param>
    [Theory]
    [InlineData("{\"verdict\":\"fail\",\"findings\":[{\"code\":\"QTY_EXCEEDS_RECEIPT\",\"message\":\"m\"}]}")]
    [InlineData("{\"verdict\":\"exception\",\"findings\":[]}")]
    public async Task NegativeRows_AreRefusedAfterOneRepair(string badResult)
    {
        var template = AgentTemplateLoader.Find("validator")!;
        var envelope = Envelope("succeeded", badResult);
        var run = await RunAsync(template, Rows[0].InputJson, new[] { Submit(0, envelope), Submit(1, envelope) });
        Assert.Equal(HarnessOutcome.ResultInvalid, run.Result.Outcome);
        Assert.Equal(2, run.Llm.CallCount);
        Assert.Equal(2, run.Validations);
    }

    /// <summary>The instructions name all nine codes, state the tolerances, and never use the old spelling.</summary>
    [Fact]
    public void Instructions_NameTheNineCodes_TheTolerances_AndNotTheOldSpelling()
    {
        var instructions = AgentTemplateLoader.Find("validator")!.Instructions;
        foreach (var code in AllowedCodes)
        {
            Assert.Contains(code, instructions, StringComparison.Ordinal);
        }

        Assert.DoesNotContain("QTY_EXCEEDS_RECEIPT", instructions, StringComparison.Ordinal);
        Assert.Contains("more than 0.01", instructions, StringComparison.Ordinal);
        Assert.Contains("more than 0.05", instructions, StringComparison.Ordinal);
        Assert.Contains("0.05 or less", instructions, StringComparison.Ordinal);
        Assert.Contains("one cent", instructions, StringComparison.Ordinal);
        Assert.Contains("Rounding is not an error", instructions, StringComparison.Ordinal);
    }
}
