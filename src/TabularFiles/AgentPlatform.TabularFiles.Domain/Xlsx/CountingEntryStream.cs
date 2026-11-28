// File: CountingEntryStream.cs
// Component: TabularFiles.Domain (build-tabular-file-reading, slice T1).
// Purpose: opens one zip entry for reading with every byte counted (TF-C05, SE-T04, R-E4). Declared sizes in either header are never trusted: the entry's
// actual decompressed bytes are counted against the part cap, a running 64 MiB total across parts, and a 100x ratio over the compressed bytes actually
// consumed (applied once more than 1 MiB has been read, so tiny repetitive parts do not misfire; the absolute caps still bound them). The deadline token is
// checked in every Read. The compressed data is a slice of the already-held plaintext (no copy); Deflate is inflated lazily; nothing is extracted to disk.
// Rules: the data start is taken from the local header's own name and extra lengths; the compressed length from the central entry; anything that leaves the
// file is FILE_INVALID; an exceeded cap is FILE_UNSAFE.
using System.Buffers.Binary;
using System.IO.Compression;

namespace AgentPlatform.TabularFiles.Domain;

/// <summary>A read-only stream over a slice of a byte memory, without copying.</summary>
internal sealed class MemorySliceStream : Stream
{
    private readonly ReadOnlyMemory<byte> _memory;
    private int _position;

    /// <summary>Creates the stream over the memory.</summary>
    /// <param name="memory">The bytes.</param>
    public MemorySliceStream(ReadOnlyMemory<byte> memory) { _memory = memory; }

    /// <inheritdoc />
    public override bool CanRead => true;
    /// <inheritdoc />
    public override bool CanSeek => false;
    /// <inheritdoc />
    public override bool CanWrite => false;
    /// <inheritdoc />
    public override long Length => _memory.Length;
    /// <inheritdoc />
    public override long Position { get => _position; set => throw new NotSupportedException(); }
    /// <inheritdoc />
    public override void Flush() { }
    /// <inheritdoc />
    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    /// <inheritdoc />
    public override int Read(Span<byte> buffer)
    {
        int n = Math.Min(buffer.Length, _memory.Length - _position);
        if (n <= 0) return 0;
        _memory.Span.Slice(_position, n).CopyTo(buffer);
        _position += n;
        return n;
    }

    /// <inheritdoc />
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    /// <inheritdoc />
    public override void SetLength(long value) => throw new NotSupportedException();
    /// <inheritdoc />
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}

/// <summary>The running total of actual decompressed bytes across all parts of one read.</summary>
internal sealed class ZipReadBudget
{
    /// <summary>Bytes counted so far.</summary>
    public long Total { get; set; }
}

/// <summary>A counting wrapper over the decompressed stream of one entry.</summary>
internal sealed class CountingEntryStream : Stream
{
    private readonly Stream _inner;
    private readonly long _partCap;
    private readonly ZipReadBudget _budget;
    private readonly Func<long> _compressedConsumed;
    private readonly CancellationToken _ct;
    private long _actual;

    /// <summary>Creates the wrapper.</summary>
    /// <param name="inner">The decompressed (or stored) stream.</param>
    /// <param name="partCap">The cap on this part's actual bytes.</param>
    /// <param name="budget">The shared running total.</param>
    /// <param name="compressedConsumed">Returns how many compressed bytes have been consumed so far.</param>
    /// <param name="ct">The deadline token.</param>
    public CountingEntryStream(Stream inner, long partCap, ZipReadBudget budget, Func<long> compressedConsumed, CancellationToken ct)
    {
        _inner = inner; _partCap = partCap; _budget = budget; _compressedConsumed = compressedConsumed; _ct = ct;
    }

    /// <summary>Actual decompressed bytes read so far from this entry.</summary>
    public long ActualBytes => _actual;

    /// <summary>
    /// Opens an entry.
    /// Steps: 1) read the local header at the central offset (signature, name length, extra length); 2) the data starts after them and must end inside
    /// the file; 3) stored entries are read as is, Deflate entries through a raw DeflateStream; 4) wrap in the counting stream.
    /// </summary>
    /// <param name="data">The whole file.</param>
    /// <param name="entry">The validated central entry.</param>
    /// <param name="partCap">The cap on this part's actual bytes.</param>
    /// <param name="budget">The shared running total.</param>
    /// <param name="ct">The deadline token.</param>
    /// <returns>The counting stream.</returns>
    public static CountingEntryStream Open(ReadOnlyMemory<byte> data, ZipEntryInfo entry, long partCap, ZipReadBudget budget, CancellationToken ct)
    {
        var span = data.Span;
        long off = entry.LocalHeaderOffset;
        if (off < 0 || off + 30 > span.Length) throw TableReadCodes.Invalid("a part of the zip is damaged");
        var h = span.Slice((int)off);
        if (!(h[0] == 0x50 && h[1] == 0x4B && h[2] == 0x03 && h[3] == 0x04)) throw TableReadCodes.Invalid("a part of the zip is damaged");
        int nameLen = BinaryPrimitives.ReadUInt16LittleEndian(h.Slice(26));
        int extraLen = BinaryPrimitives.ReadUInt16LittleEndian(h.Slice(28));
        long start = off + 30 + nameLen + extraLen;
        long end = start + entry.CompressedSize;
        if (start > span.Length || end > span.Length || end < start) throw TableReadCodes.Invalid("a part of the zip is damaged");
        var slice = new MemorySliceStream(data.Slice((int)start, (int)entry.CompressedSize));
        Stream body = entry.Method == 8 ? new DeflateStream(slice, CompressionMode.Decompress) : slice;
        return new CountingEntryStream(body, partCap, budget, () => slice.Position, ct);
    }

    /// <inheritdoc />
    public override bool CanRead => true;
    /// <inheritdoc />
    public override bool CanSeek => false;
    /// <inheritdoc />
    public override bool CanWrite => false;
    /// <inheritdoc />
    public override long Length => throw new NotSupportedException();
    /// <inheritdoc />
    public override long Position { get => _actual; set => throw new NotSupportedException(); }
    /// <inheritdoc />
    public override void Flush() { }
    /// <inheritdoc />
    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    /// <summary>
    /// Reads and counts.
    /// Steps: 1) check the deadline; 2) read from the inner stream (invalid deflate data is FILE_INVALID); 3) add to the part and running totals;
    /// 4) refuse (FILE_UNSAFE) beyond the part cap, the 64 MiB total, or 100x the consumed compressed bytes once past 1 MiB.
    /// </summary>
    /// <param name="buffer">The destination.</param>
    /// <returns>The bytes read (0 at the end).</returns>
    public override int Read(Span<byte> buffer)
    {
        _ct.ThrowIfCancellationRequested();
        int n;
        try { n = _inner.Read(buffer); }
        catch (InvalidDataException) { throw TableReadCodes.Invalid("a part of the zip is damaged"); }
        if (n <= 0) return 0;
        _actual += n;
        _budget.Total += n;
        if (_actual > _partCap || _budget.Total > TableReadLimits.MaxTotalUncompressed) throw TableReadCodes.Fail(TableReadCodes.FileUnsafe);
        if (_actual > TableReadLimits.RatioFloorBytes && _actual > TableReadLimits.MaxRatio * Math.Max(1L, _compressedConsumed()))
            throw TableReadCodes.Fail(TableReadCodes.FileUnsafe);
        return n;
    }

    /// <inheritdoc />
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    /// <inheritdoc />
    public override void SetLength(long value) => throw new NotSupportedException();
    /// <inheritdoc />
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        if (disposing) _inner.Dispose();
        base.Dispose(disposing);
    }
}
