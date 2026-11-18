// File: PortalServices.cs. Supporting services of the fake supplier portal: account list, in-memory sessions and the
// invoice catalogue that scans the invoice folder. Development only; nothing here is production grade.
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AgentPlatform.DemoLab.SupplierPortal;

/// <summary>A portal account mapped to an ERP vendor.</summary>
public sealed record PortalAccount(string Username, string VendorCode);

/// <summary>One invoice shown in the portal list.</summary>
public sealed record PortalInvoice(string File, string InvoiceNumber, DateOnly Date, string Status, string? Total);

/// <summary>A logged-in session.</summary>
public sealed record PortalSession(string Username, string VendorCode, string CsrfToken, DateTimeOffset Expires);

/// <summary>Holds sessions in memory with a sliding thirty minute lifetime.</summary>
public sealed class SessionStore
{
    private readonly ConcurrentDictionary<string, PortalSession> _sessions = new();

    /// <summary>Creates a session with a fresh random id and CSRF token, returning the id.</summary>
    public string Create(PortalAccount account, out PortalSession session)
    {
        var id = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        session = new PortalSession(account.Username, account.VendorCode, Convert.ToHexString(RandomNumberGenerator.GetBytes(16)), DateTimeOffset.UtcNow.AddMinutes(30));
        _sessions[id] = session;
        return id;
    }

    /// <summary>Returns the live session for an id (and slides its expiry), or null when unknown or expired.</summary>
    public PortalSession? Get(string? id)
    {
        if (string.IsNullOrEmpty(id) || !_sessions.TryGetValue(id, out var s)) return null;
        if (s.Expires < DateTimeOffset.UtcNow) { _sessions.TryRemove(id, out _); return null; }
        var slid = s with { Expires = DateTimeOffset.UtcNow.AddMinutes(30) };
        _sessions[id] = slid;
        return slid;
    }

    /// <summary>Ends a session.</summary>
    public void Remove(string? id) { if (id is not null) _sessions.TryRemove(id, out _); }
}

/// <summary>Scans the invoice folder: root/&lt;VENDORCODE&gt;/&lt;VENDORCODE&gt;_&lt;INVNO&gt;.pdf, enriched by an optional root manifest.json.</summary>
public sealed class InvoiceCatalog
{
    private static readonly Regex FileName = new(@"^(?<v>[A-Za-z0-9]+)_(?<n>[A-Za-z0-9][A-Za-z0-9._-]*)\.pdf$", RegexOptions.Compiled);
    private static readonly string[] Statuses = { "Submitted", "Approved", "Paid" };

    /// <summary>The vendor code of a buyer-side account (the AP team), which sees every vendor's invoices.</summary>
    public const string AllVendors = "*";

    /// <summary>The invoice root folder (absolute).</summary>
    public string Root { get; }

    /// <summary>Creates the catalogue over a root folder, creating it when missing.</summary>
    public InvoiceCatalog(string root)
    {
        Root = Path.GetFullPath(root);
        Directory.CreateDirectory(Root);
    }

    /// <summary>True when the vendor code is a safe single path segment.</summary>
    public static bool IsSafeSegment(string s) => Regex.IsMatch(s, "^[A-Za-z0-9]+$");

    /// <summary>True when the value is a vendor code an account may hold: a safe segment, or <see cref="AllVendors"/>.</summary>
    public static bool IsAccountVendor(string s) => s == AllVendors || IsSafeSegment(s);

    /// <summary>
    /// Lists a vendor's invoices, or every vendor's for <see cref="AllVendors"/>.
    /// Steps: for AllVendors, combine the listing of every safe vendor folder; otherwise scan the vendor folder for files matching the naming pattern; read dates and totals from manifest.json
    /// when present (matched by file name) else use the file's write date; derive a fake status from a hash of the
    /// invoice number; order by date descending then number. Folder scanning happens on every call so drops show up.
    /// </summary>
    public List<PortalInvoice> List(string vendorCode)
    {
        if (vendorCode == AllVendors)
        {
            return Directory.EnumerateDirectories(Root).Select(Path.GetFileName).Where(d => d is not null && IsSafeSegment(d))
                .SelectMany(d => List(d!))
                .OrderByDescending(i => i.Date).ThenBy(i => i.InvoiceNumber, StringComparer.Ordinal).ToList();
        }
        if (!IsSafeSegment(vendorCode)) return new();
        var dir = Path.Combine(Root, vendorCode);
        if (!Directory.Exists(dir)) return new();
        var manifest = ReadManifest();
        var list = new List<PortalInvoice>();
        foreach (var path in Directory.EnumerateFiles(dir, "*.pdf"))
        {
            var name = Path.GetFileName(path);
            var m = FileName.Match(name);
            if (!m.Success || !m.Groups["v"].Value.Equals(vendorCode, StringComparison.OrdinalIgnoreCase)) continue;
            var number = m.Groups["n"].Value;
            manifest.TryGetValue(name, out var entry);
            var date = entry?.Date ?? DateOnly.FromDateTime(File.GetLastWriteTime(path));
            var status = Statuses[Math.Abs(number.Aggregate(17, (h, c) => h * 31 + c)) % Statuses.Length];
            list.Add(new PortalInvoice(name, number, date, status, entry?.Total));
        }
        return list.OrderByDescending(i => i.Date).ThenBy(i => i.InvoiceNumber, StringComparer.Ordinal).ToList();
    }

    /// <summary>
    /// Resolves a requested file name to a full path, or null.
    /// Steps: the name must match the naming pattern (so contains no separators or dots-only segments), must belong to
    /// the vendor's current listing, and the resolved path must still lie under the vendor folder. For AllVendors the
    /// vendor is taken from the file name's prefix and the same checks apply.
    /// </summary>
    public string? Resolve(string vendorCode, string? file)
    {
        if (vendorCode == AllVendors)
        {
            var fm = string.IsNullOrEmpty(file) ? null : FileName.Match(file);
            return fm is { Success: true } ? Resolve(fm.Groups["v"].Value, file) : null;
        }
        if (string.IsNullOrEmpty(file) || !IsSafeSegment(vendorCode) || !FileName.IsMatch(file)) return null;
        if (!List(vendorCode).Any(i => i.File == file)) return null;
        var vendorDir = Path.GetFullPath(Path.Combine(Root, vendorCode)) + Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(Path.Combine(vendorDir, file));
        return full.StartsWith(vendorDir, StringComparison.Ordinal) && File.Exists(full) ? full : null;
    }

    private sealed record ManifestEntry(DateOnly? Date, string? Total);

    /// <summary>Reads root/manifest.json (array of objects with file, invoiceDate, currency, total); empty when absent or invalid.</summary>
    private Dictionary<string, ManifestEntry> ReadManifest()
    {
        var result = new Dictionary<string, ManifestEntry>();
        var path = Path.Combine(Root, "manifest.json");
        if (!File.Exists(path)) return result;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            foreach (var e in doc.RootElement.EnumerateArray())
            {
                if (!e.TryGetProperty("file", out var f) || f.GetString() is not { } file) continue;
                DateOnly? date = e.TryGetProperty("invoiceDate", out var d) && DateOnly.TryParse(d.GetString(), out var dd) ? dd : null;
                string? total = null;
                if (e.TryGetProperty("total", out var t) && t.ValueKind == JsonValueKind.Number)
                    total = t.GetDecimal().ToString("N2", System.Globalization.CultureInfo.InvariantCulture)
                        + (e.TryGetProperty("currency", out var c) ? " " + c.GetString() : "");
                result[Path.GetFileName(file)] = new ManifestEntry(date, total);
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or IOException) { /* ignore a bad manifest */ }
        return result;
    }
}
