// File: ScoringTests.cs. Tests of the outcome scorer (demo-lab/scoring): a synthetic run with right, wrong and missing outcomes with every
// number asserted, the shipped sample files, the file loader's input handling, and the report and summary JSON. No database needed.
using System.Text.Json;
using AgentPlatform.DemoLab.InvoiceGenerator;
using AgentPlatform.DemoLab.Scoring;
using Xunit;

namespace AgentPlatform.DemoLab.Tests;

/// <summary>Scorer tests.</summary>
public class ScoringTests
{
    /// <summary>Builds a manifest entry with the given identity, case, expected outcome and amounts.</summary>
    private static ManifestEntry E(string file, string vendor, string number, string? po, string caseType, string outcome, decimal total, string[] reasons, int lines = 2, bool text = true) =>
        new(file, vendor, "Name of " + vendor, number, po, "2026-10-01", "USD", total, 0m, total, caseType, outcome, reasons, "classic", "T",
            Enumerable.Range(0, lines).Select(i => new ManifestLine("X-" + i, "Item", 1, total / lines, total / lines)).ToList(), HasTextLayer: text);

    /// <summary>Correct extracted fields for an entry.</summary>
    private static ExtractedFields Good(ManifestEntry m) =>
        new(m.VendorCode, m.VendorName, m.InvoiceNumber, m.PoNumber, m.Currency, m.Subtotal, m.Tax, m.Total, m.Lines.Count);

    /// <summary>The synthetic answer key: 4 clean, 3 price mismatch, 2 credit notes, 1 scanned.</summary>
    private static List<ManifestEntry> Manifest() => new()
    {
        E("c1.pdf", "V1", "N-C1", "PO-1", "clean", "auto_approve", 100m, Array.Empty<string>()),
        E("c2.pdf", "V2", "N-C2", "PO-2", "clean", "auto_approve", 200m, Array.Empty<string>()),
        E("c3.pdf", "V3", "N-C3", null, "clean", "auto_approve", 300m, Array.Empty<string>()),
        E("c4.pdf", "V4", "N-C4", "PO-4", "clean", "auto_approve", 400m, Array.Empty<string>()),
        E("p1.pdf", "V5", "N-P1", "PO-5", "price_mismatch", "exception", 500m, new[] { "PRICE_MISMATCH" }),
        E("p2.pdf", "V6", "N-P2", "PO-6", "price_mismatch", "exception", 600m, new[] { "PRICE_MISMATCH" }),
        E("p3.pdf", "V7", "N-P3", "PO-7", "price_mismatch", "exception", 700m, new[] { "PRICE_MISMATCH" }),
        E("n1.pdf", "V8", "CN-1", "PO-8", "credit_note", "exception", -80m, new[] { "CREDIT_NOTE" }),
        E("n2.pdf", "V9", "CN-2", "PO-9", "credit_note", "exception", -90m, new[] { "CREDIT_NOTE" }),
        E("s1.pdf", "V10", "N-S1", "PO-10", "scanned", "exception", 1000m, new[] { "NEEDS_OCR" }, text: false),
    };

    /// <summary>The synthetic run: mostly right, c4 sent to review (wrong), p3 mis-read, n2 missing, one unknown file and one duplicate.</summary>
    private static List<RunOutcome> Outcomes(List<ManifestEntry> m)
    {
        ManifestEntry K(string f) => m.First(x => x.File == f);
        var p3 = Good(K("p3.pdf")) with { VendorName = "Wrong Vendor", VendorCode = null, Total = 1m };
        return new List<RunOutcome>
        {
            new("c1.pdf", null, "auto_approved", Array.Empty<string>(), Good(K("c1.pdf")), "validator", false, "r1"),
            new("c2.pdf", null, "auto_approve", Array.Empty<string>(), Good(K("c2.pdf")), "validator", false, "r2"),
            new(null, "N-C3", "auto_approved", Array.Empty<string>(), Good(K("c3.pdf")) with { PoNumber = "n/a" }, "validator", false, "r3"), // matched by invoice number; "n/a" means no PO
            new("c4.pdf", null, "exception", new[] { "PRICE_MISMATCH" }, Good(K("c4.pdf")), "dana", true, "r4"),
            new("p1.pdf", null, "exception", new[] { "price_mismatch" }, Good(K("p1.pdf")), "dana", false, "r5"),
            new("p2.pdf", null, "rejected", new[] { "PRICE_MISMATCH" }, Good(K("p2.pdf")), "dana", true, "r6"),
            new("p3.pdf", null, "exception", new[] { "PRICE_MISMATCH" }, p3, "dana", false, "r7"),
            new("n1.pdf", null, "exception", new[] { "CREDIT_NOTE" }, Good(K("n1.pdf")), "dana", false, "r8"),
            new("s1.pdf", null, "exception", new[] { "NEEDS_OCR" }, null, "dana", false, "r9"),
            new("unknown.pdf", null, "auto_approved", Array.Empty<string>(), null, null, false, null),
            new("c1.pdf", null, "auto_approved", Array.Empty<string>(), Good(K("c1.pdf")), "validator", false, "r1-again"),
        };
    }

    /// <summary>Every number of the synthetic run is asserted: routing per case type, reasons, extraction per field, touchless and override rates, missing and unexpected.</summary>
    [Fact]
    public void SyntheticRun_HasTheExpectedNumbers()
    {
        var m = Manifest();
        var s = OutcomeScorer.Score(m, Outcomes(m));

        Assert.Equal(10, s.Expected); Assert.Equal(9, s.Found); Assert.Equal(1, s.Missing); Assert.Equal(1, s.Unexpected); Assert.Equal(1, s.DuplicateOutcomes);
        Assert.Equal(new[] { "n2.pdf" }, s.MissingInvoices);
        Assert.Equal(new[] { "unknown.pdf" }, s.UnexpectedOutcomes);

        // Routing: c1 c2 c3 right; c4 wrong (expected auto, got exception); p1 p2 p3 right (rejected counts as an exception route); n1 right; n2 missing; s1 right.
        Assert.Equal(0.8, s.RoutingAccuracy);
        Assert.Equal(new CaseTypeScore(4, 4, 0, 3, 0.75, 3, 0.75), s.ByCaseType["clean"]);
        Assert.Equal(new CaseTypeScore(3, 3, 0, 3, 1.0, 3, 1.0), s.ByCaseType["price_mismatch"]);
        Assert.Equal(new CaseTypeScore(2, 1, 1, 1, 0.5, 1, 0.5), s.ByCaseType["credit_note"]);
        Assert.Equal(new CaseTypeScore(1, 1, 0, 1, 1.0, 1, 1.0), s.ByCaseType["scanned"]);
        Assert.Equal(0.8, s.ReasonAccuracy); // c4 reported a reason where none is expected

        // Extraction: 9 invoices have a text layer (scanned excluded); 63 field checks; p3 loses vendor and total; the missing n2 loses all seven.
        Assert.Equal(9, s.ExtractionEligible); Assert.Equal(1, s.ExtractionExcludedNoTextLayer);
        Assert.Equal(new Accuracy(7, 9, 0.7778), s.ExtractionFields["vendor"]);
        Assert.Equal(new Accuracy(7, 9, 0.7778), s.ExtractionFields["total"]);
        foreach (var f in new[] { "invoiceNumber", "poNumber", "subtotal", "tax", "lineCount" }) Assert.Equal(new Accuracy(8, 9, 0.8889), s.ExtractionFields[f]);
        Assert.Equal(0.8571, s.ExtractionAccuracy); // 54 of 63

        // Rates: 3 auto-approved of 9 found; the key expects 4 of 10; c4 was a missed auto-approval; nothing was falsely auto-approved.
        Assert.Equal(0.3333, s.TouchlessRate); Assert.Equal(0.4, s.ExpectedTouchlessRate);
        Assert.Equal(0, s.FalseAutoApprovals); Assert.Equal(1, s.MissedAutoApprovals);
        // 6 invoices reached a person (c4 p1 p2 p3 n1 s1); c4 and p2 were overrides.
        Assert.Equal(6, s.HumanReviewed); Assert.Equal(2, s.Overrides); Assert.Equal(0.3333, s.OverrideRate);

        Assert.Single(s.WrongRoutes);
        Assert.Equal("c4.pdf", s.WrongRoutes[0].File);
    }

    /// <summary>A false auto-approval (the dangerous error) is counted and an outcome file with no invoices at all scores everything as missing.</summary>
    [Fact]
    public void FalseAutoApproval_IsCounted_AndAnEmptyRunIsAllMissing()
    {
        var m = Manifest();
        var wrong = new[] { new RunOutcome("n1.pdf", null, "auto_approved", Array.Empty<string>(), Good(m.First(x => x.File == "n1.pdf"))) };
        var s = OutcomeScorer.Score(m, wrong);
        Assert.Equal(1, s.FalseAutoApprovals);
        Assert.Equal(1.0, s.TouchlessRate);
        Assert.Null(s.OverrideRate);

        var none = OutcomeScorer.Score(m, Array.Empty<RunOutcome>());
        Assert.Equal(10, none.Missing); Assert.Equal(0, none.Found);
        Assert.Equal(0, none.RoutingAccuracy); Assert.Equal(0, none.ExtractionAccuracy);
        Assert.Null(none.TouchlessRate); Assert.Null(none.OverrideRate);
        Assert.Equal(10, none.MissingInvoices.Count);
        Assert.All(none.ExtractionFields.Values, a => Assert.Equal(new Accuracy(0, 9, 0), a));
    }

    /// <summary>An unknown route value is wrong; unreported reasons are not held against the run; money matches within half a cent.</summary>
    [Fact]
    public void UnknownRoute_IsWrong_UnreportedReasonsAreSkipped_MoneyToleranceIsHalfACent()
    {
        var m = Manifest().Take(1).ToList();
        var good = Good(m[0]);
        var bad = OutcomeScorer.Score(m, new[] { new RunOutcome("c1.pdf", null, "approved!", null, good) });
        Assert.Equal(0, bad.RoutingAccuracy);
        var skipped = OutcomeScorer.Score(m, new[] { new RunOutcome("c1.pdf", null, "auto_approved", null, good) });
        Assert.Equal(1.0, skipped.ReasonAccuracy);
        var near = OutcomeScorer.Score(m, new[] { new RunOutcome("c1.pdf", null, "auto_approved", null, good with { Total = 100.004m, Subtotal = 100.02m }) });
        Assert.Equal(1.0, near.ExtractionFields["total"].Rate);
        Assert.Equal(0.0, near.ExtractionFields["subtotal"].Rate);
    }

    /// <summary>The outcome loader accepts the object form and a bare array, reads numbers given as text, and rejects other shapes without echoing content.</summary>
    [Fact]
    public void LoadOutcomes_AcceptsBothShapes_AndRejectsGarbage()
    {
        var dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "demolab-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            var obj = Path.Combine(dir, "obj.json"); var arr = Path.Combine(dir, "arr.json"); var bad = Path.Combine(dir, "bad.json"); var junk = Path.Combine(dir, "junk.json");
            File.WriteAllText(obj, """{"outcomes":[{"file":"a.pdf","route":"exception","reasonCodes":["X"],"extracted":{"total":"12.50","lineCount":3},"approverOverride":true}]}""");
            File.WriteAllText(arr, """[{"invoiceNumber":"N-1","route":"auto_approved"}]""");
            File.WriteAllText(bad, """{"nothing":1}""");
            File.WriteAllText(junk, "not json at all SECRET-TEXT");
            var a = Assert.Single(ScoringIo.LoadOutcomes(obj));
            Assert.Equal(12.50m, a.Extracted!.Total); Assert.Equal(3, a.Extracted.LineCount); Assert.True(a.ApproverOverride);
            Assert.Equal("N-1", Assert.Single(ScoringIo.LoadOutcomes(arr)).InvoiceNumber);
            Assert.Throws<InvalidOperationException>(() => ScoringIo.LoadOutcomes(bad));
            var ex = Assert.Throws<InvalidOperationException>(() => ScoringIo.LoadOutcomes(junk));
            Assert.DoesNotContain("SECRET-TEXT", ex.Message);
            Assert.Throws<InvalidOperationException>(() => ScoringIo.LoadOutcomes(Path.Combine(dir, "missing.json")));
            Assert.Throws<InvalidOperationException>(() => ScoringIo.LoadManifest(Path.Combine(dir, "missing.json")));
        }
        finally { Directory.Delete(dir, true); }
    }

    /// <summary>Finds demo-lab/scoring by walking up from the test assembly.</summary>
    private static string ScoringDir()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "AgentPlatform.DemoLab.sln"))) return Path.Combine(d.FullName, "scoring");
        throw new InvalidOperationException("demo-lab folder not found.");
    }

    /// <summary>The shipped sample files score to the numbers documented in OUTCOME-FORMAT.md, and the summary JSON round-trips.</summary>
    [Fact]
    public void SampleFiles_ScoreToTheDocumentedNumbers()
    {
        var dir = ScoringDir();
        var manifest = ScoringIo.LoadManifest(Path.Combine(dir, "sample-manifest.json"));
        var outcomes = ScoringIo.LoadOutcomes(Path.Combine(dir, "sample-outcomes.json"));
        Assert.Equal(6, manifest.Count); Assert.Equal(5, outcomes.Count);
        Assert.False(manifest.First(x => x.CaseType == "scanned").HasTextLayer);
        Assert.Equal(2, manifest.First(x => x.CaseType == "multi_page").PageCount);

        var s = OutcomeScorer.Score(manifest, outcomes);
        Assert.Equal(6, s.Expected); Assert.Equal(5, s.Found); Assert.Equal(1, s.Missing);
        Assert.Equal(new[] { "V1007_INV-S1-0006.pdf" }, s.MissingInvoices);
        Assert.Equal(0.5, s.RoutingAccuracy); Assert.Equal(0.5, s.ReasonAccuracy);
        Assert.Equal(5, s.ExtractionEligible); Assert.Equal(1, s.ExtractionExcludedNoTextLayer);
        Assert.Equal(0.6857, s.ExtractionAccuracy); // 24 of 35
        Assert.Equal(0.4, s.TouchlessRate); Assert.Equal(0.5, s.ExpectedTouchlessRate);
        Assert.Equal(1, s.FalseAutoApprovals); Assert.Equal(1, s.MissedAutoApprovals);
        Assert.Equal(3, s.HumanReviewed); Assert.Equal(1, s.Overrides); Assert.Equal(0.3333, s.OverrideRate);

        var json = JsonSerializer.Serialize(s, ScoringIo.Json);
        using var doc = JsonDocument.Parse(json);
        Assert.Equal(1, doc.RootElement.GetProperty("schemaVersion").GetInt32());
        Assert.Equal(0.5, doc.RootElement.GetProperty("routingAccuracy").GetDouble());
        Assert.Equal(0.0, doc.RootElement.GetProperty("byCaseType").GetProperty("credit_note").GetProperty("routingAccuracy").GetDouble());
        Assert.Equal(JsonValueKind.Array, doc.RootElement.GetProperty("missingInvoices").ValueKind);
        Assert.Equal(0.8, doc.RootElement.GetProperty("extractionFields").GetProperty("vendor").GetProperty("rate").GetDouble(), 4);
    }

    /// <summary>The text report names the key numbers and lists missing invoices.</summary>
    [Fact]
    public void Report_ShowsAccuracyPerCaseTypeAndTheMissingInvoices()
    {
        var m = Manifest();
        var text = OutcomeScorer.Render(OutcomeScorer.Score(m, Outcomes(m)));
        Assert.Contains("Routing accuracy: 80.0%", text);
        Assert.Contains("price_mismatch", text);
        Assert.Contains("credit_note", text);
        Assert.Contains("Touchless rate: 33.3%", text);
        Assert.Contains("Approver override rate: 33.3% (2 of 6", text);
        Assert.Contains("n2.pdf", text);
        Assert.Contains("c4.pdf", text);
    }
}
