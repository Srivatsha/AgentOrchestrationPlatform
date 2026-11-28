// File: SafeXml.cs
// Component: TabularFiles.Domain (build-tabular-file-reading, slice T1).
// Purpose: the one place that creates an XmlReader over untrusted bytes (TF-C08, SE-T06). DTDs are prohibited, no resolver exists, entity expansion is capped
// at 1,024 characters (0 would mean UNLIMITED), the character count of the document is capped at the part's cap, characters are checked, processing
// instructions and comments are ignored. A "<!DOCTYPE" in the first 4 KiB of any part is FILE_UNSAFE; any other XmlException is mapped by the caller to
// FILE_INVALID. No XmlDocument, XDocument, XPathDocument, XSLT or DataSet is used anywhere in this component.
// Rules: pure; the reader owns (and closes) the stream it is given.
using System.Xml;

namespace AgentPlatform.TabularFiles.Domain;

/// <summary>Safe XmlReader factory.</summary>
internal static class SafeXml
{
    private const int SniffBytes = 4096;

    /// <summary>
    /// The settings used for every untrusted part (exposed so a test can assert them).
    /// </summary>
    /// <param name="maxCharacters">The part's cap in characters (non-zero).</param>
    /// <returns>The reader settings.</returns>
    public static XmlReaderSettings Settings(long maxCharacters) => new()
    {
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        MaxCharactersFromEntities = 1024,
        MaxCharactersInDocument = Math.Max(1, maxCharacters),
        CheckCharacters = true,
        IgnoreProcessingInstructions = true,
        IgnoreComments = true,
        CloseInput = true
    };

    /// <summary>
    /// Creates a hardened reader over a stream.
    /// Steps: 1) read the first 4 KiB into a buffer; 2) refuse a DOCTYPE found there (ASCII or UTF-16 text; NUL bytes are skipped for the search);
    /// 3) serve the buffered bytes followed by the rest of the stream; 4) create the reader with the hardened settings.
    /// </summary>
    /// <param name="stream">The part stream (closed with the reader).</param>
    /// <param name="maxCharacters">The part's cap in characters.</param>
    /// <returns>The reader.</returns>
    public static XmlReader Create(Stream stream, long maxCharacters)
    {
        var prefix = new byte[SniffBytes];
        int filled = 0;
        while (filled < prefix.Length)
        {
            int n = stream.Read(prefix, filled, prefix.Length - filled);
            if (n <= 0) break;
            filled += n;
        }
        if (ContainsDoctype(prefix.AsSpan(0, filled))) { stream.Dispose(); throw TableReadCodes.Fail(TableReadCodes.FileUnsafe); }
        return XmlReader.Create(new PrefixedStream(prefix, filled, stream), Settings(maxCharacters));
    }

    /// <summary>Searches the buffer for "&lt;!DOCTYPE" ignoring case and NUL bytes (UTF-16 text).</summary>
    private static bool ContainsDoctype(ReadOnlySpan<byte> bytes)
    {
        const string needle = "<!DOCTYPE";
        int matched = 0;
        foreach (byte b in bytes)
        {
            if (b == 0) continue;
            char c = char.ToUpperInvariant((char)b);
            if (c == needle[matched]) { matched++; if (matched == needle.Length) return true; }
            else matched = c == '<' ? 1 : 0;
        }
        return false;
    }

    /// <summary>A stream that serves a buffered prefix and then the rest of an inner stream.</summary>
    private sealed class PrefixedStream : Stream
    {
        private readonly byte[] _prefix;
        private readonly int _prefixLength;
        private readonly Stream _inner;
        private int _pos;

        /// <summary>Creates the stream.</summary>
        public PrefixedStream(byte[] prefix, int prefixLength, Stream inner) { _prefix = prefix; _prefixLength = prefixLength; _inner = inner; }

        /// <inheritdoc />
        public override bool CanRead => true;
        /// <inheritdoc />
        public override bool CanSeek => false;
        /// <inheritdoc />
        public override bool CanWrite => false;
        /// <inheritdoc />
        public override long Length => throw new NotSupportedException();
        /// <inheritdoc />
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        /// <inheritdoc />
        public override void Flush() { }
        /// <inheritdoc />
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        /// <inheritdoc />
        public override int Read(Span<byte> buffer)
        {
            if (_pos < _prefixLength)
            {
                int n = Math.Min(buffer.Length, _prefixLength - _pos);
                _prefix.AsSpan(_pos, n).CopyTo(buffer);
                _pos += n;
                return n;
            }
            return _inner.Read(buffer);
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
}
