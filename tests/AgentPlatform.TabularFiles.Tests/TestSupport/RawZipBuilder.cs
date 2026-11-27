// File: RawZipBuilder.cs
// Purpose: writes zip files byte by byte for the hostile fixtures that ZipArchive cannot produce (TF-C26, SE-T23): lying central and local sizes, duplicate
// and case-colliding names, encryption bits, an unsupported method id, zip64 extra fields, a flood of tiny central headers, an end-of-central-directory
// record that lies about its count. Entry data is whatever bytes the test passes (already deflated or stored); CRCs are zero because the reader never checks them.
using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace AgentPlatform.TabularFiles.Tests;

/// <summary>Low-level zip writer for hostile fixtures.</summary>
internal sealed class RawZipBuilder
{
    /// <summary>One raw entry with every header value controllable.</summary>
    public sealed class Entry
    {
        public string Name = "";
        public byte[] Data = Array.Empty<byte>();
        public int Method;
        public ushort Flags;
        public ulong CentralCompressed;
        public ulong CentralUncompressed;
        public ulong LocalCompressed;
        public ulong LocalUncompressed;
        public byte[] CentralExtra = Array.Empty<byte>();
        public byte[] LocalExtra = Array.Empty<byte>();
        public bool Zip64Central;
    }

    public List<Entry> Entries { get; } = new();

    /// <summary>Raw deflate of the bytes.</summary>
    public static byte[] Deflate(byte[] content)
    {
        using var ms = new MemoryStream();
        using (var d = new DeflateStream(ms, CompressionLevel.Optimal, true)) d.Write(content, 0, content.Length);
        return ms.ToArray();
    }

    /// <summary>Raw deflate of a repeated pattern, written in chunks (no huge array).</summary>
    public static byte[] DeflateRepeated(byte[] pattern, long totalBytes, byte[]? prefix = null, byte[]? suffix = null)
    {
        using var ms = new MemoryStream();
        using (var d = new DeflateStream(ms, CompressionLevel.Optimal, true))
        {
            if (prefix is not null) d.Write(prefix, 0, prefix.Length);
            var chunk = new byte[64 * 1024];
            for (int i = 0; i < chunk.Length; i++) chunk[i] = pattern[i % pattern.Length];
            long left = totalBytes;
            while (left > 0)
            {
                int n = (int)Math.Min(left, chunk.Length);
                d.Write(chunk, 0, n);
                left -= n;
            }
            if (suffix is not null) d.Write(suffix, 0, suffix.Length);
        }
        return ms.ToArray();
    }

    /// <summary>Adds an honest stored entry.</summary>
    public RawZipBuilder AddStored(string name, byte[] content) =>
        Add(new Entry { Name = name, Data = content, Method = 0, CentralCompressed = (ulong)content.Length, CentralUncompressed = (ulong)content.Length, LocalCompressed = (ulong)content.Length, LocalUncompressed = (ulong)content.Length });

    /// <summary>Adds an honest deflated entry.</summary>
    public RawZipBuilder AddDeflated(string name, byte[] content)
    {
        var d = Deflate(content);
        return Add(new Entry { Name = name, Data = d, Method = 8, CentralCompressed = (ulong)d.Length, CentralUncompressed = (ulong)content.Length, LocalCompressed = (ulong)d.Length, LocalUncompressed = (ulong)content.Length });
    }

    /// <summary>Adds an entry exactly as given.</summary>
    public RawZipBuilder Add(Entry e)
    {
        Entries.Add(e);
        return this;
    }

    /// <summary>Writes the zip. countOverride changes the entry count in the end record (a lie).</summary>
    public byte[] Build(int? countOverride = null, bool zip64Eocd = false)
    {
        using var ms = new MemoryStream();
        var offsets = new List<long>();
        foreach (var e in Entries)
        {
            offsets.Add(ms.Position);
            byte[] name = Encoding.ASCII.GetBytes(e.Name);
            var h = new byte[30];
            BinaryPrimitives.WriteUInt32LittleEndian(h, 0x04034B50);
            BinaryPrimitives.WriteUInt16LittleEndian(h.AsSpan(4), 20);
            BinaryPrimitives.WriteUInt16LittleEndian(h.AsSpan(6), e.Flags);
            BinaryPrimitives.WriteUInt16LittleEndian(h.AsSpan(8), (ushort)e.Method);
            BinaryPrimitives.WriteUInt32LittleEndian(h.AsSpan(18), (uint)Math.Min(e.LocalCompressed, uint.MaxValue));
            BinaryPrimitives.WriteUInt32LittleEndian(h.AsSpan(22), (uint)Math.Min(e.LocalUncompressed, uint.MaxValue));
            BinaryPrimitives.WriteUInt16LittleEndian(h.AsSpan(26), (ushort)name.Length);
            BinaryPrimitives.WriteUInt16LittleEndian(h.AsSpan(28), (ushort)e.LocalExtra.Length);
            ms.Write(h); ms.Write(name); ms.Write(e.LocalExtra); ms.Write(e.Data);
        }
        long cdStart = ms.Position;
        for (int i = 0; i < Entries.Count; i++)
        {
            var e = Entries[i];
            byte[] name = Encoding.ASCII.GetBytes(e.Name);
            byte[] extra = e.CentralExtra;
            uint cs = (uint)Math.Min(e.CentralCompressed, uint.MaxValue), us = (uint)Math.Min(e.CentralUncompressed, uint.MaxValue);
            uint off = (uint)offsets[i];
            if (e.Zip64Central)
            {
                var z = new byte[4 + 16];
                BinaryPrimitives.WriteUInt16LittleEndian(z, 1);
                BinaryPrimitives.WriteUInt16LittleEndian(z.AsSpan(2), 16);
                BinaryPrimitives.WriteUInt64LittleEndian(z.AsSpan(4), e.CentralUncompressed);
                BinaryPrimitives.WriteUInt64LittleEndian(z.AsSpan(12), e.CentralCompressed);
                extra = z; cs = 0xFFFFFFFF; us = 0xFFFFFFFF;
            }
            var h = new byte[46];
            BinaryPrimitives.WriteUInt32LittleEndian(h, 0x02014B50);
            BinaryPrimitives.WriteUInt16LittleEndian(h.AsSpan(4), 20);
            BinaryPrimitives.WriteUInt16LittleEndian(h.AsSpan(6), 20);
            BinaryPrimitives.WriteUInt16LittleEndian(h.AsSpan(8), e.Flags);
            BinaryPrimitives.WriteUInt16LittleEndian(h.AsSpan(10), (ushort)e.Method);
            BinaryPrimitives.WriteUInt32LittleEndian(h.AsSpan(20), cs);
            BinaryPrimitives.WriteUInt32LittleEndian(h.AsSpan(24), us);
            BinaryPrimitives.WriteUInt16LittleEndian(h.AsSpan(28), (ushort)name.Length);
            BinaryPrimitives.WriteUInt16LittleEndian(h.AsSpan(30), (ushort)extra.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(h.AsSpan(42), off);
            ms.Write(h); ms.Write(name); ms.Write(extra);
        }
        long cdEnd = ms.Position;
        int count = countOverride ?? Entries.Count;
        if (zip64Eocd)
        {
            long z64pos = ms.Position;
            var z = new byte[56];
            BinaryPrimitives.WriteUInt32LittleEndian(z, 0x06064B50);
            BinaryPrimitives.WriteUInt64LittleEndian(z.AsSpan(4), 44);
            BinaryPrimitives.WriteUInt64LittleEndian(z.AsSpan(24), (ulong)count);
            BinaryPrimitives.WriteUInt64LittleEndian(z.AsSpan(32), (ulong)count);
            BinaryPrimitives.WriteUInt64LittleEndian(z.AsSpan(40), (ulong)(cdEnd - cdStart));
            BinaryPrimitives.WriteUInt64LittleEndian(z.AsSpan(48), (ulong)cdStart);
            ms.Write(z);
            var loc = new byte[20];
            BinaryPrimitives.WriteUInt32LittleEndian(loc, 0x07064B50);
            BinaryPrimitives.WriteUInt64LittleEndian(loc.AsSpan(8), (ulong)z64pos);
            BinaryPrimitives.WriteUInt32LittleEndian(loc.AsSpan(16), 1);
            ms.Write(loc);
        }
        var eocd = new byte[22];
        BinaryPrimitives.WriteUInt32LittleEndian(eocd, 0x06054B50);
        BinaryPrimitives.WriteUInt16LittleEndian(eocd.AsSpan(8), zip64Eocd ? (ushort)0xFFFF : (ushort)Math.Min(count, 0xFFFF));
        BinaryPrimitives.WriteUInt16LittleEndian(eocd.AsSpan(10), zip64Eocd ? (ushort)0xFFFF : (ushort)Math.Min(count, 0xFFFF));
        BinaryPrimitives.WriteUInt32LittleEndian(eocd.AsSpan(12), zip64Eocd ? 0xFFFFFFFF : (uint)(cdEnd - cdStart));
        BinaryPrimitives.WriteUInt32LittleEndian(eocd.AsSpan(16), zip64Eocd ? 0xFFFFFFFF : (uint)cdStart);
        ms.Write(eocd);
        return ms.ToArray();
    }

    /// <summary>Takes a valid workbook built by TestXlsxBuilder, re-wraps every part honestly, and lets a test tweak entries before building.</summary>
    public static RawZipBuilder FromValidXlsx(byte[] xlsx)
    {
        var b = new RawZipBuilder();
        using var zip = new ZipArchive(new MemoryStream(xlsx), ZipArchiveMode.Read);
        foreach (var e in zip.Entries)
        {
            using var s = e.Open();
            using var m = new MemoryStream();
            s.CopyTo(m);
            b.AddDeflated(e.FullName, m.ToArray());
        }
        return b;
    }
}
