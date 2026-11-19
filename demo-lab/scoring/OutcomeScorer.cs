// File: OutcomeScorer.cs. Compares the outcomes the AP workflow produced (one per invoice, in the outcome file format described in
// OUTCOME-FORMAT.md) with the invoice generator's manifest.json (the answer key) and computes routing accuracy per case type,
// reason code accuracy, extraction field accuracy, touchless rate and approver override rate. Pure logic, no I/O; the CLI and
// the tests call it directly. Development only.
using System.Globalization;
using System.Text;
using AgentPlatform.DemoLab.InvoiceGenerator;

namespace AgentPlatform.DemoLab.Scoring;

/// <summary>The fields a run extracted from the PDF. Any field may be null or absent (counts as not extracted).</summary>
public sealed record ExtractedFields(string? VendorCode = null, string? VendorName = null, string? InvoiceNumber = null, string? PoNumber = null,
    string? Currency = null, decimal? Subtotal = null, decimal? Tax = null, decimal? Total = null, int? LineCount = null);

/// <summary>
/// One run's outcome for one invoice. Route is auto_approved, exception or rejected; ReasonCodes null means "not reported" (excluded
/// from reason scoring), an empty array means "no reasons"; ApproverOverride is true when a person disagreed with the Validator.
/// </summary>
public sealed record RunOutcome(string? File, string? InvoiceNumber, string Route, string[]? ReasonCodes = null, ExtractedFields? Extracted = null,
    string? DecidedBy = null, bool ApproverOverride = false, string? RunId = null);

/// <summary>Counts and accuracy of one measured field or group.</summary>
public sealed record Accuracy(int Correct, int Total, double Rate);

/// <summary>Routing results for one case type.</summary>
public sealed record CaseTypeScore(int Expected, int Found, int Missing, int RouteCorrect, double RoutingAccuracy, int ReasonCorrect, double ReasonAccuracy);

/// <summary>A wrong route or wrong reason set, for the "what went wrong" list.</summary>
public sealed record WrongRoute(string File, string CaseType, string ExpectedRoute, string ActualRoute, string[] ExpectedReasons, string[] ActualReasons);

/// <summary>The full machine-readable scoring result.</summary>
public sealed record ScoreSummary(int SchemaVersion, int Expected, int Found, int Missing, int Unexpected, int DuplicateOutcomes,
    double RoutingAccuracy, double ReasonAccuracy, Dictionary<string, CaseTypeScore> ByCaseType,
    int ExtractionEligible, int ExtractionExcludedNoTextLayer, double ExtractionAccuracy, Dictionary<string, Accuracy> ExtractionFields,
    double? TouchlessRate, double ExpectedTouchlessRate, int FalseAutoApprovals, int MissedAutoApprovals, int HumanReviewed, int Overrides, double? OverrideRate,
    List<string> MissingInvoices, List<string> UnexpectedOutcomes, List<WrongRoute> WrongRoutes);

/// <summary>Scoring logic.</summary>
public static class OutcomeScorer
{
    /// <summary>The extraction fields scored, in report order.</summary>
    public static readonly string[] FieldNames = { "vendor", "invoiceNumber", "poNumber", "subtotal", "tax", "total", "lineCount" };

    private const decimal MoneyTolerance = 0.005m;

    /// <summary>Maps any accepted route spelling to auto_approved, exception or rejected; returns null for an unknown value.</summary>
    public static string? NormalizeRoute(string? route) => (route ?? "").Trim().ToLowerInvariant().Replace("-", "_").Replace(" ", "_") switch
    {
        "auto_approved" or "auto_approve" or "autoapproved" => "auto_approved",
        "exception" => "exception",
        "rejected" or "reject" => "rejected",
        _ => null,
    };

    /// <summary>Rounds a rate to four decimals; zero when the denominator is zero.</summary>
    private static double Rate(int part, int whole) => whole == 0 ? 0 : Math.Round((double)part / whole, 4);

    /// <summary>Normalises a PO text: empty and the placeholders printed on invoices without a PO ("-", n/a, none) become null.</summary>
    private static string? Po(string? s)
    {
        var t = (s ?? "").Trim();
        return t.Length == 0 || t.ToLowerInvariant() is "-" or "n/a" or "none" ? null : t.ToUpperInvariant();
    }

    /// <summary>Case-insensitive, trimmed text equality.</summary>
    private static bool Same(string? a, string? b) => string.Equals((a ?? "").Trim(), (b ?? "").Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>Money equality within half a cent.</summary>
    private static bool Same(decimal? a, decimal b) => a is not null && Math.Abs(a.Value - b) <= MoneyTolerance;

    /// <summary>
    /// Scores a run.
    /// Steps: index the manifest by file; match every outcome to a manifest entry by file name, else by a unique invoice number (an
    /// outcome that matches nothing is "unexpected" and not scored; two outcomes for one invoice keep the last and are counted as
    /// duplicates); for every manifest entry judge the route (expected auto_approve needs auto_approved; expected exception accepts
    /// exception or rejected), the reason code set (skipped when the run did not report reasons) and each extraction field (entries with
    /// no text layer are excluded from extraction); a manifest entry with no outcome is missing and counts as wrong everywhere it
    /// would have been measured; finally derive the touchless and override rates.
    /// </summary>
    public static ScoreSummary Score(IReadOnlyList<ManifestEntry> manifest, IReadOnlyList<RunOutcome> outcomes)
    {
        var byFile = manifest.ToDictionary(m => m.File, StringComparer.OrdinalIgnoreCase);
        var byNumber = manifest.GroupBy(m => m.InvoiceNumber, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() == 1).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var matched = new Dictionary<string, RunOutcome>(StringComparer.OrdinalIgnoreCase);
        var unexpected = new List<string>(); var duplicates = 0;
        foreach (var o in outcomes)
        {
            ManifestEntry? entry = null;
            if (!string.IsNullOrWhiteSpace(o.File)) byFile.TryGetValue(o.File.Trim(), out entry);
            if (entry is null && !string.IsNullOrWhiteSpace(o.InvoiceNumber)) byNumber.TryGetValue(o.InvoiceNumber.Trim(), out entry);
            if (entry is null) { unexpected.Add(o.File ?? o.InvoiceNumber ?? "(no identifier)"); continue; }
            if (matched.ContainsKey(entry.File)) duplicates++;
            matched[entry.File] = o;
        }

        var byCase = new Dictionary<string, (int Exp, int Found, int Route, int Reason)>();
        var fieldCorrect = FieldNames.ToDictionary(f => f, _ => 0);
        int eligible = 0, excluded = 0, routeOk = 0, reasonOk = 0, auto = 0, falseAuto = 0, missedAuto = 0, human = 0, overrides = 0;
        var missing = new List<string>(); var wrong = new List<WrongRoute>();
        foreach (var m in manifest)
        {
            byCase.TryGetValue(m.CaseType, out var c);
            c.Exp++;
            var expectedRoute = NormalizeRoute(m.ExpectedOutcome) ?? "exception";
            var hasText = m.HasTextLayer;
            if (hasText) eligible++; else excluded++;

            if (!matched.TryGetValue(m.File, out var o)) { missing.Add(m.File); byCase[m.CaseType] = c; continue; }
            c.Found++;
            var actual = NormalizeRoute(o.Route);
            var okRoute = actual is not null && (expectedRoute == "auto_approved" ? actual == "auto_approved" : actual != "auto_approved");
            if (okRoute) { c.Route++; routeOk++; }
            var okReason = true;
            if (o.ReasonCodes is not null)
            {
                okReason = new HashSet<string>(m.ExpectedReasons, StringComparer.OrdinalIgnoreCase).SetEquals(o.ReasonCodes.Select(r => r.Trim()));
                if (okReason) { c.Reason++; reasonOk++; }
            }
            else { c.Reason++; reasonOk++; } // not reported: not held against the run
            if (!okRoute || !okReason)
                wrong.Add(new WrongRoute(m.File, m.CaseType, expectedRoute, actual ?? o.Route, m.ExpectedReasons, o.ReasonCodes ?? Array.Empty<string>()));

            if (actual == "auto_approved") { auto++; if (expectedRoute != "auto_approved") falseAuto++; }
            else if (expectedRoute == "auto_approved") missedAuto++;
            if (actual is "exception" or "rejected") { human++; if (o.ApproverOverride) overrides++; }

            if (hasText)
            {
                var e = o.Extracted ?? new ExtractedFields();
                if (Same(e.VendorCode, m.VendorCode) || Same(e.VendorName, m.VendorName)) fieldCorrect["vendor"]++;
                if (Same(e.InvoiceNumber, m.InvoiceNumber)) fieldCorrect["invoiceNumber"]++;
                if (Po(e.PoNumber) == Po(m.PoNumber)) fieldCorrect["poNumber"]++;
                if (Same(e.Subtotal, m.Subtotal)) fieldCorrect["subtotal"]++;
                if (Same(e.Tax, m.Tax)) fieldCorrect["tax"]++;
                if (Same(e.Total, m.Total)) fieldCorrect["total"]++;
                if (e.LineCount == m.Lines.Count) fieldCorrect["lineCount"]++;
            }
            byCase[m.CaseType] = c;
        }

        var cases = byCase.ToDictionary(kv => kv.Key, kv => new CaseTypeScore(kv.Value.Exp, kv.Value.Found, kv.Value.Exp - kv.Value.Found, kv.Value.Route,
            Rate(kv.Value.Route, kv.Value.Exp), kv.Value.Reason, Rate(kv.Value.Reason, kv.Value.Exp)));
        var fields = FieldNames.ToDictionary(f => f, f => new Accuracy(fieldCorrect[f], eligible, Rate(fieldCorrect[f], eligible)));
        var totalFieldChecks = eligible * FieldNames.Length;
        var found = manifest.Count - missing.Count;
        var expectedAuto = manifest.Count(m => NormalizeRoute(m.ExpectedOutcome) == "auto_approved");
        return new ScoreSummary(1, manifest.Count, found, missing.Count, unexpected.Count, duplicates,
            Rate(routeOk, manifest.Count), Rate(reasonOk, manifest.Count), cases, eligible, excluded, Rate(fieldCorrect.Values.Sum(), totalFieldChecks), fields,
            found == 0 ? null : Math.Round((double)auto / found, 4), Rate(expectedAuto, manifest.Count), falseAuto, missedAuto, human, overrides,
            human == 0 ? null : Math.Round((double)overrides / human, 4), missing, unexpected, wrong);
    }

    /// <summary>Formats a fraction as a percentage with one decimal, culture invariant.</summary>
    private static string Pct(double? v) => v is null ? "n/a" : (v.Value * 100).ToString("0.0", CultureInfo.InvariantCulture) + "%";

    /// <summary>
    /// Renders the human-readable report (the text the script prints).
    /// Steps: headline counts; one line per case type; one line per extraction field; touchless and override rates; then the missing
    /// invoices and the wrong routes (at most 20 each, with a count of the rest).
    /// </summary>
    public static string Render(ScoreSummary s)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Invoices in the answer key: {s.Expected}   outcomes found: {s.Found}   missing: {s.Missing}   not in the key: {s.Unexpected}   duplicates: {s.DuplicateOutcomes}");
        sb.AppendLine($"Routing accuracy: {Pct(s.RoutingAccuracy)}   reason code accuracy: {Pct(s.ReasonAccuracy)} (a missing invoice counts as wrong)");
        sb.AppendLine();
        sb.AppendLine("Case type                  expected  found  routing  reasons");
        foreach (var kv in s.ByCaseType)
            sb.AppendLine($"{kv.Key,-26} {kv.Value.Expected,8} {kv.Value.Found,6} {Pct(kv.Value.RoutingAccuracy),8} {Pct(kv.Value.ReasonAccuracy),8}");
        sb.AppendLine();
        sb.AppendLine($"Extraction accuracy: {Pct(s.ExtractionAccuracy)} over {s.ExtractionEligible} invoices ({s.ExtractionExcludedNoTextLayer} image-only invoices excluded)");
        foreach (var kv in s.ExtractionFields) sb.AppendLine($"  {kv.Key,-14} {kv.Value.Correct,4} / {kv.Value.Total,-4} {Pct(kv.Value.Rate)}");
        sb.AppendLine();
        sb.AppendLine($"Touchless rate: {Pct(s.TouchlessRate)} (answer key expects {Pct(s.ExpectedTouchlessRate)})   false auto-approvals: {s.FalseAutoApprovals}   missed auto-approvals: {s.MissedAutoApprovals}");
        sb.AppendLine($"Approver override rate: {Pct(s.OverrideRate)} ({s.Overrides} of {s.HumanReviewed} invoices a person reviewed)");
        if (s.MissingInvoices.Count > 0)
        {
            sb.AppendLine().AppendLine("Missing invoices:");
            foreach (var f in s.MissingInvoices.Take(20)) sb.AppendLine("  " + f);
            if (s.MissingInvoices.Count > 20) sb.AppendLine($"  ... and {s.MissingInvoices.Count - 20} more");
        }
        if (s.WrongRoutes.Count > 0)
        {
            sb.AppendLine().AppendLine("Wrong route or reasons:");
            foreach (var w in s.WrongRoutes.Take(20))
                sb.AppendLine($"  {w.File} [{w.CaseType}] expected {w.ExpectedRoute} {string.Join("+", w.ExpectedReasons)}, got {w.ActualRoute} {string.Join("+", w.ActualReasons)}");
            if (s.WrongRoutes.Count > 20) sb.AppendLine($"  ... and {s.WrongRoutes.Count - 20} more");
        }
        return sb.ToString();
    }
}
