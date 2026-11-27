// File: ZipPreScan.cs
// Component: TabularFiles.Domain (build-tabular-file-reading, slice T1).
// Purpose: the hand-written, bounded central-directory pre-scan (TF-C04, SE-T02, SE-T03). System.IO.Compression.ZipArchive materialises every central
// entry before any count check, so a 16 MiB file with a flood of tiny headers would allocate ~100 MiB before a 1,000-entry rule runs. This scan locates the
// end-of-central-directory record in the last 65,557 bytes, checks the directory lies inside the file and is at most 1 MiB, walks at most 1,001 headers and
// applies the entry rules, all over the read-only byte span with no allocation proportional to the declared counts.
// Rules: methods 0 and 8 only; flag bits 0 and 6 mean encrypted; names are validated (no traversal, absolute, drive, backslash, control, colon, empty or
// dot segments; duplicates compared OrdinalIgnoreCase are unsafe); declared totals and ratios are capped; zip64 values are read and held to the same caps.
// Declared sizes are used for these checks only: actual bytes are counted later by CountingEntryStream (R-E4).
using System.Buffers.Binary;
using System.Text;

namespace AgentPlatform.TabularFiles.Domain;

/// <summary>One entry of the central directory.</summary>
internal sealed class ZipEntryInfo
{
    /// <summary>The validated entry name (a trailing slash marks a directory).</summary>
    public string Name { get; init; } = string.Empty;
    /// <summary>Compression method: 0 stored or 8 deflate.</summary>
    public int Method { get; init; }
    /// <summary>General-purpose flags.</summary>
    public int Flags { get; init; }
    /// <summary>Declared compressed size.</summary>
    public long CompressedSize { get; init; }
    /// <summary>Declared uncompressed size.</summary>
    public long UncompressedSize { get; init; }
    /// <summary>Offset of the local header.</summary>
    public long LocalHeaderOffset { get; init; }
    /// <summary>True for directory entries.</summary>
    public bool IsDirectory => Name.EndsWith('/');
}

/// <summary>The bounded central-directory scan.</summary>
internal static class ZipPreScan
{
    private const int EocdSize = 22;
    private const int MaxComment = 65535;

    /// <summary>
    /// Scans the central directory.
    /// Steps: 1) find the EOCD record in the last 65,557 bytes; 2) read the entry count and directory location (zip64 locator when the 16/32-bit fields are
    /// saturated); 3) refuse more than 1,000 entries or a directory over 1 MiB (FILE_UNSAFE) and a directory outside the file (FILE_INVALID); 4) walk the
    /// headers one by one, validating signature, flags, method, name, sizes; 5) refuse duplicate names; 6) refuse a declared total over 64 MiB; 7) require
    /// that no further header follows the declared count (an EOCD that lies about its count is FILE_INVALID).
    /// </summary>
    /// <param name="data">The whole file.</param>
    /// <returns>The validated entries, in directory order.</returns>
    public static IReadOnlyList<ZipEntryInfo> Scan(ReadOnlySpan<byte> data)
    {
        if (data.Length < EocdSize) throw TableReadCodes.Invalid("the zip directory is missing");
        int eocd = -1;
        int lowest = Math.Max(0, data.Length - EocdSize - MaxComment);
        for (int i = data.Length - EocdSize; i >= lowest; i--)
        {
            if (data[i] == 0x50 && data[i + 1] == 0x4B && data[i + 2] == 0x05 && data[i + 3] == 0x06
                && i + EocdSize + BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(i + 20)) <= data.Length)
            {
                eocd = i; break;
            }
        }
        if (eocd < 0) throw TableReadCodes.Invalid("the zip directory is missing");

        int diskNo = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(eocd + 4));
        int cdDisk = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(eocd + 6));
        ulong total = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(eocd + 10));
        ulong cdSize = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(eocd + 12));
        ulong cdOffset = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(eocd + 16));
        if (diskNo != 0 || cdDisk != 0) throw TableReadCodes.Invalid("the zip is split over several parts");

        if (total == 0xFFFF || cdSize == 0xFFFFFFFF || cdOffset == 0xFFFFFFFF)
        {
            // zip64: the locator sits 20 bytes before the EOCD and points at the zip64 EOCD record.
            if (eocd >= 20 && data[eocd - 20] == 0x50 && data[eocd - 19] == 0x4B && data[eocd - 18] == 0x06 && data[eocd - 17] == 0x07)
            {
                ulong z64 = BinaryPrimitives.ReadUInt64LittleEndian(data.Slice(eocd - 20 + 8));
                if (z64 > (ulong)data.Length || (long)z64 + 56 > data.Length) throw TableReadCodes.Invalid("the zip directory is damaged");
                int p = (int)z64;
                if (!(data[p] == 0x50 && data[p + 1] == 0x4B && data[p + 2] == 0x06 && data[p + 3] == 0x06)) throw TableReadCodes.Invalid("the zip directory is damaged");
                total = BinaryPrimitives.ReadUInt64LittleEndian(data.Slice(p + 32));
                cdSize = BinaryPrimitives.ReadUInt64LittleEndian(data.Slice(p + 40));
                cdOffset = BinaryPrimitives.ReadUInt64LittleEndian(data.Slice(p + 48));
            }
            else if (total == 0xFFFF) throw TableReadCodes.Fail(TableReadCodes.FileUnsafe);
            else throw TableReadCodes.Invalid("the zip directory is damaged");
        }

        if (total == 0) throw TableReadCodes.Invalid("the zip has no entries");
        if (total > TableReadLimits.MaxZipEntries) throw TableReadCodes.Fail(TableReadCodes.FileUnsafe);
        if (cdSize > (ulong)TableReadLimits.MaxCentralDirectoryBytes) throw TableReadCodes.Fail(TableReadCodes.FileUnsafe);
        if (cdOffset > (ulong)data.Length || cdOffset + cdSize > (ulong)data.Length) throw TableReadCodes.Invalid("the zip directory is damaged");

        int pos = (int)cdOffset;
        int cdEnd = (int)(cdOffset + cdSize);
        var entries = new List<ZipEntryInfo>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long declaredTotal = 0;
        for (ulong n = 0; n < total; n++)
        {
            if (pos + 46 > cdEnd) throw TableReadCodes.Invalid("the zip directory is damaged");
            var h = data.Slice(pos);
            if (!(h[0] == 0x50 && h[1] == 0x4B && h[2] == 0x01 && h[3] == 0x02)) throw TableReadCodes.Invalid("the zip directory is damaged");
            int flags = BinaryPrimitives.ReadUInt16LittleEndian(h.Slice(8));
            int method = BinaryPrimitives.ReadUInt16LittleEndian(h.Slice(10));
            ulong csize = BinaryPrimitives.ReadUInt32LittleEndian(h.Slice(20));
            ulong usize = BinaryPrimitives.ReadUInt32LittleEndian(h.Slice(24));
            int nameLen = BinaryPrimitives.ReadUInt16LittleEndian(h.Slice(28));
            int extraLen = BinaryPrimitives.ReadUInt16LittleEndian(h.Slice(30));
            int commentLen = BinaryPrimitives.ReadUInt16LittleEndian(h.Slice(32));
            ulong offset = BinaryPrimitives.ReadUInt32LittleEndian(h.Slice(42));
            long recordLen = 46L + nameLen + extraLen + commentLen;
            if (pos + recordLen > cdEnd) throw TableReadCodes.Invalid("the zip directory is damaged");

            if ((flags & 0x0001) != 0 || (flags & 0x0040) != 0) throw TableReadCodes.Fail(TableReadCodes.FileEncrypted);

            if (usize == 0xFFFFFFFF || csize == 0xFFFFFFFF || offset == 0xFFFFFFFF)
                ReadZip64Extra(h.Slice(46 + nameLen, extraLen), ref usize, ref csize, ref offset, usize == 0xFFFFFFFF, csize == 0xFFFFFFFF, offset == 0xFFFFFFFF);

            if (method != 0 && method != 8) throw TableReadCodes.Invalid("the file uses an unsupported zip compression");

            string name = DecodeName(h.Slice(46, nameLen), (flags & 0x0800) != 0);
            ValidateName(name);
            if (!names.Add(name.TrimEnd('/'))) throw TableReadCodes.Fail(TableReadCodes.FileUnsafe);

            if (usize > (ulong)TableReadLimits.MaxTotalUncompressed || csize > (ulong)data.Length || offset > (ulong)data.Length)
                throw TableReadCodes.Fail(TableReadCodes.FileUnsafe);
            declaredTotal += (long)usize;
            if (declaredTotal > TableReadLimits.MaxTotalUncompressed) throw TableReadCodes.Fail(TableReadCodes.FileUnsafe);
            if (usize > (ulong)TableReadLimits.RatioFloorBytes && usize > csize * (ulong)TableReadLimits.MaxRatio)
                throw TableReadCodes.Fail(TableReadCodes.FileUnsafe);

            entries.Add(new ZipEntryInfo
            {
                Name = name, Method = method, Flags = flags,
                CompressedSize = (long)csize, UncompressedSize = (long)usize, LocalHeaderOffset = (long)offset
            });
            pos += (int)recordLen;
        }
        // More headers after the declared count: the EOCD lied about its count.
        if (pos + 4 <= cdEnd && data[pos] == 0x50 && data[pos + 1] == 0x4B && data[pos + 2] == 0x01 && data[pos + 3] == 0x02)
            throw TableReadCodes.Invalid("the zip directory is damaged");
        return entries;
    }

    /// <summary>
    /// Reads the zip64 extended information extra field (id 0x0001): the 64-bit values present for each saturated 32-bit field, in the fixed order
    /// uncompressed size, compressed size, local header offset.
    /// </summary>
    private static void ReadZip64Extra(ReadOnlySpan<byte> extra, ref ulong usize, ref ulong csize, ref ulong offset, bool needU, bool needC, bool needO)
    {
        int p = 0;
        while (p + 4 <= extra.Length)
        {
            int id = BinaryPrimitives.ReadUInt16LittleEndian(extra.Slice(p));
            int len = BinaryPrimitives.ReadUInt16LittleEndian(extra.Slice(p + 2));
            if (p + 4 + len > extra.Length) throw TableReadCodes.Invalid("the zip directory is damaged");
            if (id == 0x0001)
            {
                var v = extra.Slice(p + 4, len);
                int q = 0;
                if (needU) { if (q + 8 > v.Length) throw TableReadCodes.Invalid("the zip directory is damaged"); usize = BinaryPrimitives.ReadUInt64LittleEndian(v.Slice(q)); q += 8; }
                if (needC) { if (q + 8 > v.Length) throw TableReadCodes.Invalid("the zip directory is damaged"); csize = BinaryPrimitives.ReadUInt64LittleEndian(v.Slice(q)); q += 8; }
                if (needO) { if (q + 8 > v.Length) throw TableReadCodes.Invalid("the zip directory is damaged"); offset = BinaryPrimitives.ReadUInt64LittleEndian(v.Slice(q)); }
                return;
            }
            p += 4 + len;
        }
        throw TableReadCodes.Invalid("the zip directory is damaged");
    }

    /// <summary>
    /// Decodes an entry name: UTF-8 when flag bit 11 is set, otherwise ASCII only (a byte of 0x80 or more is refused as unsafe).
    /// </summary>
    private static string DecodeName(ReadOnlySpan<byte> raw, bool utf8)
    {
        if (raw.Length > TableReadLimits.MaxEntryNameChars * 4) throw TableReadCodes.Fail(TableReadCodes.FileUnsafe);
        if (utf8)
        {
            try { return new UTF8Encoding(false, true).GetString(raw); }
            catch (DecoderFallbackException) { throw TableReadCodes.Fail(TableReadCodes.FileUnsafe); }
        }
        foreach (byte b in raw) if (b >= 0x80) throw TableReadCodes.Fail(TableReadCodes.FileUnsafe);
        return Encoding.ASCII.GetString(raw);
    }

    /// <summary>
    /// Refuses unsafe names (FILE_UNSAFE): empty, over 260 characters, any character below 0x20, a backslash, a colon (drive letters and streams), a leading
    /// slash, and empty, "." or ".." segments.
    /// </summary>
    private static void ValidateName(string name)
    {
        if (name.Length == 0 || name.Length > TableReadLimits.MaxEntryNameChars) throw TableReadCodes.Fail(TableReadCodes.FileUnsafe);
        foreach (char c in name)
            if (c < 0x20 || c == '\\' || c == ':' || c == 0x7F) throw TableReadCodes.Fail(TableReadCodes.FileUnsafe);
        if (name[0] == '/') throw TableReadCodes.Fail(TableReadCodes.FileUnsafe);
        string trimmed = name.EndsWith('/') ? name.Substring(0, name.Length - 1) : name;
        if (trimmed.Length == 0) throw TableReadCodes.Fail(TableReadCodes.FileUnsafe);
        int start = 0;
        while (start <= trimmed.Length)
        {
            int end = trimmed.IndexOf('/', start);
            if (end < 0) end = trimmed.Length;
            int len = end - start;
            if (len == 0) throw TableReadCodes.Fail(TableReadCodes.FileUnsafe);
            if (len == 1 && trimmed[start] == '.') throw TableReadCodes.Fail(TableReadCodes.FileUnsafe);
            if (len == 2 && trimmed[start] == '.' && trimmed[start + 1] == '.') throw TableReadCodes.Fail(TableReadCodes.FileUnsafe);
            start = end + 1;
        }
    }
}
