// File: CountingBufferWriter.cs
// Component: TabularFiles.Application (build-tabular-file-reading, slice T1).
// Purpose: the counting IBufferWriter<byte> behind the output cap (SE-T01, TF-C13): Utf8JsonWriter writes into it and it aborts with TABLE_TOO_LARGE as soon
// as more than the cap has been committed, so the output is measured incrementally on the serialised UTF-8 bytes and never built first and measured after.
// Rules: the buffer only grows by what the writer asks for (a value is pre-checked by the shaper, so a single huge value never reaches here).
using System.Buffers;
using AgentPlatform.TabularFiles.Domain;

namespace AgentPlatform.TabularFiles.Application;

/// <summary>A byte buffer writer that refuses to hold more than a cap.</summary>
internal sealed class CountingBufferWriter : IBufferWriter<byte>
{
    private readonly int _cap;
    private byte[] _buffer = new byte[4096];
    private int _written;

    /// <summary>Creates the writer.</summary>
    /// <param name="capBytes">The most bytes that may be committed.</param>
    public CountingBufferWriter(int capBytes) { _cap = capBytes; }

    /// <summary>Bytes committed so far.</summary>
    public int Written => _written;

    /// <summary>
    /// Commits bytes written into the last buffer.
    /// Steps: 1) add to the count; 2) more than the cap is TABLE_TOO_LARGE.
    /// </summary>
    /// <param name="count">The bytes written.</param>
    public void Advance(int count)
    {
        _written += count;
        if (_written > _cap) throw TableReadCodes.Fail(TableReadCodes.TableTooLarge);
    }

    /// <inheritdoc />
    public Memory<byte> GetMemory(int sizeHint = 0)
    {
        Ensure(sizeHint);
        return _buffer.AsMemory(_written);
    }

    /// <inheritdoc />
    public Span<byte> GetSpan(int sizeHint = 0)
    {
        Ensure(sizeHint);
        return _buffer.AsSpan(_written);
    }

    /// <summary>The committed bytes as UTF-8 text.</summary>
    /// <returns>The JSON text.</returns>
    public string ToText() => System.Text.Encoding.UTF8.GetString(_buffer, 0, _written);

    /// <summary>Makes room for at least sizeHint (minimum 1) more bytes by doubling.</summary>
    private void Ensure(int sizeHint)
    {
        int need = Math.Max(sizeHint, 1);
        if (_buffer.Length - _written >= need) return;
        long target = Math.Max((long)_buffer.Length * 2, (long)_written + need);
        Array.Resize(ref _buffer, (int)Math.Min(target, int.MaxValue - 64));
    }
}
