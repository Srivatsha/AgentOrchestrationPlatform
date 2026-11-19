// File: ScoringIo.cs. File and database input for the scorer: loads manifest.json, loads an outcome file (see OUTCOME-FORMAT.md; either
// {"outcomes":[...]} or a bare array), and optionally builds outcomes from the rows of ap.ApprovedPayments. Development only.
using System.Text.Json;
using System.Text.Json.Serialization;
using AgentPlatform.DemoLab.InvoiceGenerator;
using Microsoft.Data.SqlClient;

namespace AgentPlatform.DemoLab.Scoring;

/// <summary>Reads the scorer's inputs.</summary>
public static class ScoringIo
{
    /// <summary>JSON options: camelCase names, case-insensitive reads, numbers may also arrive as text.</summary>
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
    };

    /// <summary>Loads a generator manifest.json. Throws InvalidOperationException when the file is missing, empty or not a manifest.</summary>
    public static List<ManifestEntry> LoadManifest(string path)
    {
        if (!File.Exists(path)) throw new InvalidOperationException($"Manifest not found: {path}");
        var list = JsonSerializer.Deserialize<List<ManifestEntry>>(File.ReadAllText(path), GeneratorRun.ManifestJson);
        if (list is null || list.Count == 0) throw new InvalidOperationException($"Manifest is empty: {path}");
        return list;
    }

    /// <summary>
    /// Loads an outcome file.
    /// Steps: read the text; when the root is an array use it as the outcome list, otherwise read the "outcomes" property; reject
    /// anything else with a message that names the file but never prints its content.
    /// </summary>
    public static List<RunOutcome> LoadOutcomes(string path)
    {
        if (!File.Exists(path)) throw new InvalidOperationException($"Outcome file not found: {path}");
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var root = doc.RootElement;
            var array = root.ValueKind == JsonValueKind.Array ? root
                : root.ValueKind == JsonValueKind.Object && root.TryGetProperty("outcomes", out var o) && o.ValueKind == JsonValueKind.Array ? o
                : throw new InvalidOperationException($"Outcome file {path} must be an array or an object with an \"outcomes\" array.");
            return array.Deserialize<List<RunOutcome>>(Json) ?? new List<RunOutcome>();
        }
        catch (JsonException ex) { throw new InvalidOperationException($"Outcome file {path} is not valid JSON for this format (line {ex.LineNumber + 1}, position {ex.BytePositionInLine})."); }
    }

    /// <summary>
    /// Builds outcomes from the approved-payments sink.
    /// Steps: read every row (decision, decided by, run id, invoice, vendor, PO, amount, currency); match it to a manifest entry by
    /// vendor code and invoice number; auto_approved decisions become route auto_approved, approved_after_review becomes route
    /// exception; reason codes are not stored (null = not reported); the override flag is not stored (false). Only approved payments are
    /// recorded, so invoices that were rejected or are still waiting show up as missing.
    /// </summary>
    public static async Task<List<RunOutcome>> LoadPaymentsAsync(string connectionString, IReadOnlyList<ManifestEntry> manifest)
    {
        var byKey = manifest.GroupBy(m => (m.VendorCode.ToUpperInvariant(), m.InvoiceNumber.ToUpperInvariant())).ToDictionary(g => g.Key, g => g.First());
        var result = new List<RunOutcome>();
        await using var conn = new SqlConnection(connectionString);
        await conn.OpenAsync();
        await using var cmd = new SqlCommand(@"SELECT InvoiceNumber, VendorCode, PoNumber, Amount, Currency, Decision, DecidedBy, RunId
            FROM ap.ApprovedPayments ORDER BY PaymentId", conn) { CommandTimeout = 15 };
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
        {
            var number = r.GetString(0); var vendor = r.GetString(1);
            byKey.TryGetValue((vendor.ToUpperInvariant(), number.ToUpperInvariant()), out var entry);
            result.Add(new RunOutcome(entry?.File, number, r.GetString(5) == "auto_approved" ? "auto_approved" : "exception", null,
                new ExtractedFields(VendorCode: vendor, InvoiceNumber: number, PoNumber: r.IsDBNull(2) ? null : r.GetString(2),
                    Total: r.GetDecimal(3), Currency: r.GetString(4)), r.GetString(6), false, r.GetString(7)));
        }
        return result;
    }
}
