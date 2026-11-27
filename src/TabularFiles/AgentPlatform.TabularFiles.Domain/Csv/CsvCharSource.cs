// File: CsvCharSource.cs
// Component: TabularFiles.Domain (build-tabular-file-reading, slice T1).
// Purpose: a streaming character source over the CSV bytes (TF-C12, SE-T10): the bytes are decoded in small chunks with a strict Decoder (invalid UTF-8
// is FILE_ENCODING_UNKNOWN, never replaced), the whole file is never turned into one string, a NUL in UTF-8 or windows-1252 text is
// FILE_ENCODING_UNKNOWN (BOM-less UTF-16 ASCII text is otherwise valid UTF-8), and the deadline token is checked on every refill.
// Rules: windows-1252 comes from CodePagesEncodingProvider.Instance (shared framework, no package) and Encoding.RegisterProvider is NEVER called.
using System.Text;

namespace AgentPlatform.TabularFiles.Domain;

/// <summary>Streaming decoder over CSV bytes.</summary>
internal sealed class CsvCharSource
{
    private const int ByteChunk = 4096;

    private readonly ReadOnlyMemory<byte> _bytes;
    private readonly Decoder _decoder;
    private readonly bool _rejectNul;
    private readonly bool _tolerant;
    private readonly CancellationToken _ct;
    private readonly char[] _buffer = new char[ByteChunk * 2 + 8];
    private int _bytePos;
    private int _bufLen;
    private int _bufPos;
    private bool _flushed;
    private int _pushback = -2;

    /// <summary>Creates the source.</summary>
    /// <param name="bytes">All CSV bytes.</param>
    /// <param name="start">The first byte to decode (after a BOM).</param>
    /// <param name="end">One past the last byte to decode.</param>
    /// <param name="encoding">The strict encoding to use.</param>
    /// <param name="rejectNul">True for UTF-8 and windows-1252: a NUL character is FILE_ENCODING_UNKNOWN.</param>
    /// <param name="tolerant">True for the delimiter sample: a decoding problem or a cut sequence quietly ends the text.</param>
    /// <param name="ct">The deadline token.</param>
    public CsvCharSource(ReadOnlyMemory<byte> bytes, int start, int end, Encoding encoding, bool rejectNul, bool tolerant, CancellationToken ct)
    {
        _bytes = bytes.Slice(0, end);
        _bytePos = start;
        _decoder = encoding.GetDecoder();
        _rejectNul = rejectNul;
        _tolerant = tolerant;
        _ct = ct;
    }

    /// <summary>
    /// Creates the strict encoding for an option.
    /// Steps: 1) UTF-8 strict (throws on invalid bytes); 2) UTF-16 little or big endian, BOM not emitted, invalid surrogates replaced; 3) windows-1252 from
    /// the code pages provider instance (never registered globally).
    /// </summary>
    /// <param name="name">utf-8, utf-16le, utf-16be or windows-1252.</param>
    /// <returns>The encoding.</returns>
    public static Encoding CreateEncoding(string name) => name switch
    {
        "utf-8" => new UTF8Encoding(false, true),
        "utf-16le" => new UnicodeEncoding(false, false, false),
        "utf-16be" => new UnicodeEncoding(true, false, false),
        _ => CodePagesEncodingProvider.Instance.GetEncoding(1252) ?? throw TableReadCodes.Invalid("the windows-1252 encoding is not available")
    };

    /// <summary>
    /// Returns the next character.
    /// Steps: 1) a pushed-back character first; 2) refill the buffer from the next byte chunk when empty; 3) reject NUL when asked; 4) -1 at the end.
    /// </summary>
    /// <returns>The character, or -1 at the end of the text.</returns>
    public int Read()
    {
        if (_pushback != -2) { int p = _pushback; _pushback = -2; return p; }
        while (_bufPos >= _bufLen)
        {
            if (!Refill()) return -1;
        }
        char c = _buffer[_bufPos++];
        if (c == '\0' && _rejectNul && !_tolerant) throw TableReadCodes.Fail(TableReadCodes.FileEncodingUnknown);
        return c;
    }

    /// <summary>Pushes one character (or -1) back so the next Read returns it.</summary>
    /// <param name="c">The character to return next.</param>
    public void Unread(int c) => _pushback = c;

    /// <summary>Decodes the next byte chunk into the buffer (flushing the decoder at the end of the bytes).</summary>
    private bool Refill()
    {
        _ct.ThrowIfCancellationRequested();
        _bufPos = 0; _bufLen = 0;
        try
        {
            if (_bytePos < _bytes.Length)
            {
                int n = Math.Min(ByteChunk, _bytes.Length - _bytePos);
                _bufLen = _decoder.GetChars(_bytes.Span.Slice(_bytePos, n), _buffer, false);
                _bytePos += n;
                return true;
            }
            if (_flushed || _tolerant) { _flushed = true; return false; }
            _flushed = true;
            _bufLen = _decoder.GetChars(ReadOnlySpan<byte>.Empty, _buffer, true);
            return _bufLen > 0;
        }
        catch (DecoderFallbackException)
        {
            if (_tolerant) { _bytePos = _bytes.Length; _flushed = true; _bufLen = 0; return false; }
            throw TableReadCodes.Fail(TableReadCodes.FileEncodingUnknown);
        }
    }
}
