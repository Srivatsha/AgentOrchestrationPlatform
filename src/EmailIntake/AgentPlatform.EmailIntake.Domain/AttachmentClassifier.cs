// File: AttachmentClassifier.cs
// The attachment allow-list of email intake (controls EI-C22, EI-C23, EI-C25). An attachment is ACCEPTED only when its sniffed kind (magic bytes), its filename
// extension and its declared content type agree, and the kind is on the intake's allow-list (defaults PDF, PNG, JPEG, TIFF, CSV, XLSX):
//   * magic bytes: PDF "%PDF-" within the first 1,024 bytes; PNG the 8-byte signature; JPEG FF D8 FF; TIFF "II*\0" or "MM\0*"; XLSX a ZIP local header that also
//     passes XlsxInspector (EI-C24); CSV has no magic: valid UTF-8 (BOM allowed) with no NUL in the first 64 KiB and no other signature;
//   * a PDF that also carries a ZIP signature at offset 0 is a polyglot and refused; a ZIP that is not a valid workbook is refused;
//   * application/octet-stream (or no type) counts as undeclared; any other declared type that contradicts the kind is TYPE_MISMATCH;
//   * the stored content type is the CANONICAL type of the sniffed kind, never the sender's.
// Size caps are applied here too (per attachment). The classifier never decompresses, executes or renders anything.

using System.Text;

namespace AgentPlatform.EmailIntake.Domain;

/// <summary>The attachment kinds intake can recognise.</summary>
public enum AttachmentKind
{
    /// <summary>Not recognised.</summary>
    Unknown = 0,

    /// <summary>PDF document.</summary>
    Pdf,

    /// <summary>PNG image.</summary>
    Png,

    /// <summary>JPEG image.</summary>
    Jpeg,

    /// <summary>TIFF image.</summary>
    Tiff,

    /// <summary>Comma-separated text.</summary>
    Csv,

    /// <summary>Excel Open XML workbook.</summary>
    Xlsx,
}

/// <summary>The outcome of classifying one attachment.</summary>
/// <param name="Accepted">True when the attachment may be stored.</param>
/// <param name="Kind">The sniffed kind (Unknown when nothing matched).</param>
/// <param name="CanonicalContentType">The content type to store (the kind's own), or null when refused.</param>
/// <param name="RefusalCode">The refusal code, or null when accepted.</param>
public sealed record AttachmentClassification(bool Accepted, AttachmentKind Kind, string? CanonicalContentType, string? RefusalCode);

/// <summary>Classifies attachments against the allow-list.</summary>
public sealed class AttachmentClassifier
{
    /// <summary>The default allow-list.</summary>
    public static readonly IReadOnlySet<AttachmentKind> DefaultAllowed = new HashSet<AttachmentKind>
    {
        AttachmentKind.Pdf, AttachmentKind.Png, AttachmentKind.Jpeg, AttachmentKind.Tiff, AttachmentKind.Csv, AttachmentKind.Xlsx,
    };

    private static readonly byte[] PngSignature = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
    private static readonly byte[] PdfSignature = Encoding.ASCII.GetBytes("%PDF-");

    private readonly IReadOnlySet<AttachmentKind> _allowed;
    private readonly long _maxBytes;

    /// <summary>Creates a classifier.</summary>
    /// <param name="allowed">The allowed kinds (the default list when null).</param>
    /// <param name="maxBytes">The per-attachment cap (IntakeLimits.MaxAttachmentBytes when null; never above it).</param>
    public AttachmentClassifier(IReadOnlySet<AttachmentKind>? allowed = null, long? maxBytes = null)
    {
        _allowed = allowed ?? DefaultAllowed;
        _maxBytes = Math.Min(maxBytes ?? IntakeLimits.MaxAttachmentBytes, IntakeLimits.MaxAttachmentBytes);
    }

    /// <summary>The canonical content type of a kind.</summary>
    /// <param name="kind">The kind.</param>
    /// <returns>The MIME type, or null for Unknown.</returns>
    public static string? CanonicalType(AttachmentKind kind) => kind switch
    {
        AttachmentKind.Pdf => "application/pdf",
        AttachmentKind.Png => "image/png",
        AttachmentKind.Jpeg => "image/jpeg",
        AttachmentKind.Tiff => "image/tiff",
        AttachmentKind.Csv => "text/csv",
        AttachmentKind.Xlsx => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        _ => null,
    };

    /// <summary>The usual extension of a kind (for fallback names).</summary>
    /// <param name="kind">The kind.</param>
    /// <returns>The extension, or null.</returns>
    public static string? ExtensionFor(AttachmentKind kind) => kind switch
    {
        AttachmentKind.Pdf => "pdf",
        AttachmentKind.Png => "png",
        AttachmentKind.Jpeg => "jpg",
        AttachmentKind.Tiff => "tif",
        AttachmentKind.Csv => "csv",
        AttachmentKind.Xlsx => "xlsx",
        _ => null,
    };

    /// <summary>Parses an allow-list text (comma-separated kind names, case-insensitive).</summary>
    /// <param name="text">The text, or null for the default list.</param>
    /// <returns>The kinds; unknown names are ignored, an empty result is the default list.</returns>
    public static IReadOnlySet<AttachmentKind> ParseAllowList(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return DefaultAllowed;
        }

        var set = new HashSet<AttachmentKind>();
        foreach (var part in text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (Enum.TryParse<AttachmentKind>(part, ignoreCase: true, out var kind) && kind != AttachmentKind.Unknown)
            {
                set.Add(kind);
            }
        }

        return set.Count == 0 ? DefaultAllowed : set;
    }

    /// <summary>Classifies one attachment.</summary>
    /// <param name="content">The decoded bytes.</param>
    /// <param name="fileName">The sender's filename (for its extension only), or null.</param>
    /// <param name="declaredContentType">The sender's declared MIME type, or null.</param>
    /// <returns>The classification.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Over the size cap: ATTACHMENT_TOO_LARGE.
    /// 2. Sniff the kind from the bytes (a PDF/ZIP polyglot is refused TYPE_MISMATCH; a ZIP that fails XlsxInspector carries the inspector's code).
    /// 3. Unknown kind, or a kind off the allow-list: TYPE_NOT_ALLOWED.
    /// 4. The extension must be one of the kind's extensions: otherwise TYPE_MISMATCH.
    /// 5. The declared type: empty or application/octet-stream is undeclared; anything else must be one of the kind's types, otherwise TYPE_MISMATCH.
    /// 6. Accepted with the canonical type.
    /// </remarks>
    public AttachmentClassification Classify(ReadOnlySpan<byte> content, string? fileName, string? declaredContentType)
    {
        if (content.Length > _maxBytes)
        {
            return Refuse(AttachmentKind.Unknown, AttachmentRefusalCodes.AttachmentTooLarge);
        }

        var (kind, sniffRefusal) = Sniff(content);
        if (sniffRefusal is not null)
        {
            return Refuse(kind, sniffRefusal);
        }

        if (kind == AttachmentKind.Unknown || !_allowed.Contains(kind))
        {
            return Refuse(kind, AttachmentRefusalCodes.TypeNotAllowed);
        }

        var extension = AttachmentFileName.ExtensionOf(fileName);
        if (!ExtensionsOf(kind).Contains(extension))
        {
            return Refuse(kind, AttachmentRefusalCodes.TypeMismatch);
        }

        var declared = (declaredContentType ?? string.Empty).Split(';')[0].Trim().ToLowerInvariant();
        if (declared.Length > 0 && declared != "application/octet-stream" && !DeclaredTypesOf(kind).Contains(declared))
        {
            return Refuse(kind, AttachmentRefusalCodes.TypeMismatch);
        }

        return new AttachmentClassification(true, kind, CanonicalType(kind), null);
    }

    /// <summary>Sniffs the kind from magic bytes.</summary>
    /// <param name="content">The bytes.</param>
    /// <returns>The kind and a refusal code when the bytes are hostile (polyglot, bad archive).</returns>
    internal static (AttachmentKind Kind, string? Refusal) Sniff(ReadOnlySpan<byte> content)
    {
        var isZip = content.Length >= 4 && content[0] == 0x50 && content[1] == 0x4B && content[2] == 0x03 && content[3] == 0x04;
        var pdfAt = content[..Math.Min(content.Length, 1024)].IndexOf(PdfSignature);
        if (pdfAt >= 0)
        {
            // A ZIP signature at offset 0 with a PDF header inside is a polyglot: refused.
            return isZip ? (AttachmentKind.Pdf, AttachmentRefusalCodes.TypeMismatch) : (AttachmentKind.Pdf, null);
        }

        if (content.Length >= 8 && content[..8].SequenceEqual(PngSignature))
        {
            return (AttachmentKind.Png, null);
        }

        if (content.Length >= 3 && content[0] == 0xFF && content[1] == 0xD8 && content[2] == 0xFF)
        {
            return (AttachmentKind.Jpeg, null);
        }

        if (content.Length >= 4 && ((content[0] == 0x49 && content[1] == 0x49 && content[2] == 0x2A && content[3] == 0x00) || (content[0] == 0x4D && content[1] == 0x4D && content[2] == 0x00 && content[3] == 0x2A)))
        {
            return (AttachmentKind.Tiff, null);
        }

        if (isZip)
        {
            var inspection = XlsxInspector.Inspect(content.ToArray());
            return inspection is null ? (AttachmentKind.Xlsx, null) : (AttachmentKind.Xlsx, inspection);
        }

        return LooksLikeCsv(content) ? (AttachmentKind.Csv, null) : (AttachmentKind.Unknown, null);
    }

    /// <summary>True when the bytes are non-empty valid UTF-8 (BOM allowed) with no NUL in the first 64 KiB.</summary>
    /// <param name="content">The bytes.</param>
    /// <returns>True for CSV-like text.</returns>
    private static bool LooksLikeCsv(ReadOnlySpan<byte> content)
    {
        if (content.Length == 0)
        {
            return false;
        }

        var window = content[..Math.Min(content.Length, 64 * 1024)];
        if (window.IndexOf((byte)0) >= 0)
        {
            return false;
        }

        try
        {
            new UTF8Encoding(false, true).GetCharCount(content);
            return true;
        }
        catch (DecoderFallbackException)
        {
            return false;
        }
    }

    /// <summary>The extensions accepted for a kind.</summary>
    private static HashSet<string> ExtensionsOf(AttachmentKind kind) => kind switch
    {
        AttachmentKind.Pdf => new() { "pdf" },
        AttachmentKind.Png => new() { "png" },
        AttachmentKind.Jpeg => new() { "jpg", "jpeg" },
        AttachmentKind.Tiff => new() { "tif", "tiff" },
        AttachmentKind.Csv => new() { "csv" },
        AttachmentKind.Xlsx => new() { "xlsx" },
        _ => new(),
    };

    /// <summary>The declared types accepted for a kind.</summary>
    private static HashSet<string> DeclaredTypesOf(AttachmentKind kind) => kind switch
    {
        AttachmentKind.Pdf => new() { "application/pdf", "application/x-pdf" },
        AttachmentKind.Png => new() { "image/png" },
        AttachmentKind.Jpeg => new() { "image/jpeg", "image/jpg", "image/pjpeg" },
        AttachmentKind.Tiff => new() { "image/tiff", "image/tif" },
        AttachmentKind.Csv => new() { "text/csv", "text/plain", "application/csv", "text/comma-separated-values", "application/vnd.ms-excel" },
        AttachmentKind.Xlsx => new() { "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet" },
        _ => new(),
    };

    /// <summary>Builds a refusal.</summary>
    private static AttachmentClassification Refuse(AttachmentKind kind, string code) => new(false, kind, null, code);
}
