// File: XlsxInspector.cs
// Inspects an XLSX attachment by its ZIP CENTRAL DIRECTORY only (control EI-C24): nothing is decompressed. Refused when: more than 1,000 entries; the sum of
// declared uncompressed sizes above 50 MiB; any entry with a compression ratio above 100; any encrypted entry; an entry name with "..", a leading slash, a drive
// letter or a backslash; [Content_Types].xml or xl/workbook.xml missing; xl/vbaProject.bin present (MACRO_WORKBOOK); or any read error. Residual risk R-E4: the
// declared sizes are trusted, so any later reader must stream with its own caps.

using System.IO.Compression;

namespace AgentPlatform.EmailIntake.Domain;

/// <summary>Central-directory inspection of an XLSX workbook.</summary>
public static class XlsxInspector
{
    /// <summary>Maximum entries.</summary>
    public const int MaxEntries = 1000;

    /// <summary>Maximum sum of declared uncompressed sizes.</summary>
    public const long MaxTotalUncompressed = 50L * 1024 * 1024;

    /// <summary>Maximum per-entry compression ratio.</summary>
    public const long MaxRatio = 100;

    /// <summary>Inspects the archive.</summary>
    /// <param name="content">The archive bytes.</param>
    /// <returns>Null when the workbook passes; otherwise MACRO_WORKBOOK or ARCHIVE_REFUSED.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Open with ZipArchive in Read mode over a read-only memory stream (reading the central directory only; no entry stream is opened).
    /// 2. Count entries; for each: name rules, the encrypted flag (general purpose bit 0), sizes (a CompressedLength of 0 with a non-zero Length is refused),
    ///    the ratio and the running total.
    /// 3. Required parts present, macro part absent.
    /// 4. Any exception: ARCHIVE_REFUSED.
    /// </remarks>
    public static string? Inspect(byte[] content)
    {
        try
        {
            using var stream = new MemoryStream(content, writable: false);
            using var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: false);
            var entries = archive.Entries;
            if (entries.Count > MaxEntries || entries.Count == 0)
            {
                return AttachmentRefusalCodes.ArchiveRefused;
            }

            long total = 0;
            var hasContentTypes = false;
            var hasWorkbook = false;
            foreach (var entry in entries)
            {
                var name = entry.FullName;
                if (name.Length == 0 || name.Contains('\\') || name.StartsWith('/') || name.Split('/').Any(p => p == "..") || (name.Length > 1 && name[1] == ':'))
                {
                    return AttachmentRefusalCodes.ArchiveRefused;
                }

                if (IsEncrypted(entry))
                {
                    return AttachmentRefusalCodes.ArchiveRefused;
                }

                if (entry.Length < 0 || entry.CompressedLength < 0)
                {
                    return AttachmentRefusalCodes.ArchiveRefused;
                }

                if (entry.Length > 0 && (entry.CompressedLength == 0 || entry.Length / Math.Max(1, entry.CompressedLength) > MaxRatio))
                {
                    return AttachmentRefusalCodes.ArchiveRefused;
                }

                total += entry.Length;
                if (total > MaxTotalUncompressed)
                {
                    return AttachmentRefusalCodes.ArchiveRefused;
                }

                if (string.Equals(name, "xl/vbaProject.bin", StringComparison.OrdinalIgnoreCase))
                {
                    return AttachmentRefusalCodes.MacroWorkbook;
                }

                hasContentTypes |= string.Equals(name, "[Content_Types].xml", StringComparison.Ordinal);
                hasWorkbook |= string.Equals(name, "xl/workbook.xml", StringComparison.Ordinal);
            }

            return hasContentTypes && hasWorkbook ? null : AttachmentRefusalCodes.ArchiveRefused;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or ArgumentException or NotSupportedException or InvalidOperationException)
        {
            return AttachmentRefusalCodes.ArchiveRefused;
        }
    }

    /// <summary>True when the entry's general purpose flag marks it encrypted (bit 0), as read from the central directory by ZipArchiveEntry.</summary>
    /// <param name="entry">The entry.</param>
    /// <returns>True when encrypted.</returns>
    private static bool IsEncrypted(ZipArchiveEntry entry) => entry.IsEncrypted;
}
