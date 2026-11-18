// File: BoundedFilterProvider.cs
// The decompression-bomb defence INSIDE the PDF worker process (the outer guard is the worker's memory limit and kill deadline; see
// OutOfProcessPdfTextExtractor). PdfPig exposes a filter-provider hook (ParsingOptions.FilterProvider) that is called for every stream it decodes, so every
// decoded stream passes through here, and for each filter the OUTPUT size is established BEFORE the real decoder allocates it where that is cheap:
//   * FlateDecode: inflated into nowhere first, counting bytes, and refused as soon as it passes the cap that applies to the stream;
//   * RunLengthDecode: the output size is counted from the input (a few arithmetic steps per run, no allocation) and refused over the cap;
//   * LZWDecode: refused above a small input size (LzwMaxInputBytes), because LZW can expand a few KiB into megabytes and has no cheap pre-count;
//   * every filter: the decoded size is charged to the per-stream cap, the per-document budget and, for content-like streams, the per-page content budget.
// CAPS (realistic for invoices, all below what a hostile file wants): 16 MiB per stream, 64 MiB per document, and 4 MiB of decoded CONTENT streams per page.
// A "content-like" stream is one whose dictionary has no /Type, no font-file lengths (/Length1..3) and no /N (ICC profile): page content streams and form
// XObjects. The page budget is reset by BeginPage before each GetPage call, which is where PdfPig decodes the page's content streams; a page over it is
// refused (DOCUMENT_TOO_LARGE) before its decoded bytes exist, so the letters of an enormous content stream are never built. HONEST LIMIT: PdfPig builds a
// page's letters inside GetPage and cannot be stopped mid-page, so a content stream that fits the 4 MiB budget but holds one huge string can still make the
// worker allocate heavily; that is bounded by the worker's memory limit and its kill deadline, not by this file.
// A refusal throws DecodedSizeExceededException, which the extractor turns into DOCUMENT_TOO_LARGE. This file is part of the adapter: no library type leaves
// the adapter project.

using System.IO.Compression;
using UglyToad.PdfPig.Filters;
using UglyToad.PdfPig.Tokens;

namespace AgentPlatform.AgentRunner.Pdf.PdfPig;

/// <summary>Raised when decoded stream data passes a size cap.</summary>
internal sealed class DecodedSizeExceededException : Exception
{
    /// <summary>Creates the exception (no message from the document: nothing from the document is ever echoed).</summary>
    public DecodedSizeExceededException()
        : base("Decoded size cap exceeded.")
    {
    }
}

/// <summary>A filter provider that caps decoded stream size per stream, per document and per page of content, and honours a deadline.</summary>
internal sealed class BoundedFilterProvider : IFilterProvider
{
    /// <summary>Decoded bytes of one stream at most (16 MiB).</summary>
    public const long DefaultMaxStreamBytes = 16L * 1024 * 1024;

    /// <summary>Decoded bytes of all streams of one document at most (64 MiB).</summary>
    public const long DefaultMaxDocumentBytes = 64L * 1024 * 1024;

    /// <summary>Decoded bytes of the content streams of one page at most (4 MiB).</summary>
    public const long DefaultMaxPageContentBytes = 4L * 1024 * 1024;

    /// <summary>An LZW stream with more input than this is refused (64 KiB).</summary>
    public const int LzwMaxInputBytes = 64 * 1024;

    private readonly IFilterProvider _inner = DefaultFilterProvider.Instance;
    private readonly long _maxStreamBytes;
    private readonly long _maxTotalBytes;
    private readonly long _maxPageContentBytes;
    private readonly CancellationToken _deadline;
    private long _total;
    private long _pageContent;
    private volatile bool _exceeded;

    /// <summary>True once any stream, the page content or the document went over its cap (stays true even if the library swallowed the exception).</summary>
    public bool Exceeded => _exceeded;

    /// <summary>Creates the provider for one document.</summary>
    /// <param name="maxStreamBytes">Decoded bytes of one stream at most.</param>
    /// <param name="maxTotalBytes">Decoded bytes of all streams of the document at most.</param>
    /// <param name="maxPageContentBytes">Decoded bytes of the content streams of one page at most.</param>
    /// <param name="deadline">Cancelled when the document's time is up.</param>
    public BoundedFilterProvider(long maxStreamBytes, long maxTotalBytes, long maxPageContentBytes, CancellationToken deadline)
    {
        _maxStreamBytes = maxStreamBytes;
        _maxTotalBytes = maxTotalBytes;
        _maxPageContentBytes = maxPageContentBytes;
        _deadline = deadline;
    }

    /// <summary>Starts a new page: the content budget of the page begins again at zero.</summary>
    public void BeginPage() => Interlocked.Exchange(ref _pageContent, 0);

    /// <inheritdoc/>
    public IReadOnlyList<IFilter> GetFilters(DictionaryToken dictionary) => Wrap(_inner.GetFilters(dictionary));

    /// <inheritdoc/>
    public IReadOnlyList<IFilter> GetNamedFilters(IReadOnlyList<NameToken> names) => Wrap(_inner.GetNamedFilters(names));

    /// <inheritdoc/>
    public IReadOnlyList<IFilter> GetAllFilters() => Wrap(_inner.GetAllFilters());

    /// <summary>Wraps each filter in the bounding decorator.</summary>
    /// <param name="filters">The library's filters.</param>
    /// <returns>The decorated filters.</returns>
    private IReadOnlyList<IFilter> Wrap(IReadOnlyList<IFilter> filters) =>
        filters.Select(f => (IFilter)new BoundedFilter(f, this)).ToList();

    /// <summary>Tells whether a stream dictionary looks like page content (see the file header).</summary>
    /// <param name="dictionary">The stream dictionary.</param>
    /// <returns>True for content-like streams.</returns>
    internal static bool LooksLikeContent(DictionaryToken dictionary)
    {
        foreach (var key in new[] { "Type", "Length1", "Length2", "Length3", "N" })
        {
            if (dictionary.Data.ContainsKey(key))
            {
                return false;
            }
        }

        return !dictionary.Data.TryGetValue("Subtype", out var subtype) || subtype is NameToken { Data: "Form" };
    }

    /// <summary>Marks the document as over a cap and raises the exception.</summary>
    /// <exception cref="DecodedSizeExceededException">Always.</exception>
    private void Refuse()
    {
        _exceeded = true;
        throw new DecodedSizeExceededException();
    }

    /// <summary>Charges decoded bytes to the budgets.</summary>
    /// <param name="decodedBytes">Bytes a stream decoded to.</param>
    /// <param name="content">True when the stream is content-like.</param>
    /// <exception cref="DecodedSizeExceededException">A cap is exceeded.</exception>
    private void Charge(long decodedBytes, bool content)
    {
        if (decodedBytes > CapFor(content) || Interlocked.Add(ref _total, decodedBytes) > _maxTotalBytes)
        {
            Refuse();
        }

        if (content && Interlocked.Add(ref _pageContent, decodedBytes) > _maxPageContentBytes)
        {
            Refuse();
        }
    }

    /// <summary>The largest decoded size one stream may have.</summary>
    /// <param name="content">True when the stream is content-like.</param>
    /// <returns>The cap in bytes.</returns>
    private long CapFor(bool content) => content ? Math.Min(_maxStreamBytes, _maxPageContentBytes) : _maxStreamBytes;

    /// <summary>One filter wrapped with the bounds.</summary>
    private sealed class BoundedFilter : IFilter
    {
        private readonly IFilter _filter;
        private readonly BoundedFilterProvider _owner;

        /// <summary>Wraps a filter.</summary>
        /// <param name="filter">The real filter.</param>
        /// <param name="owner">The provider holding the budgets.</param>
        public BoundedFilter(IFilter filter, BoundedFilterProvider owner)
        {
            _filter = filter;
            _owner = owner;
        }

        /// <inheritdoc/>
        public bool IsSupported => _filter.IsSupported;

        /// <inheritdoc/>
        /// <remarks>
        /// Steps:
        /// 1. Stop when the deadline has passed.
        /// 2. Pre-check the output size where it can be known without decoding: Flate by inflating into nowhere, RunLength by counting runs, LZW by input size.
        /// 3. Run the real filter, then charge its output size to the stream, page and document budgets.
        /// </remarks>
        public Memory<byte> Decode(Memory<byte> input, DictionaryToken streamDictionary, IFilterProvider filterProvider, int filterIndex)
        {
            _owner._deadline.ThrowIfCancellationRequested();
            var content = LooksLikeContent(streamDictionary);
            var cap = _owner.CapFor(content);
            switch (_filter)
            {
                case FlateFilter:
                    _owner.MeasureInflate(input, cap);
                    break;
                case RunLengthFilter:
                    if (CountRunLengthOutput(input.Span, cap) > cap)
                    {
                        _owner.Refuse();
                    }

                    break;
                case LzwFilter:
                    if (input.Length > LzwMaxInputBytes)
                    {
                        _owner.Refuse();
                    }

                    break;
            }

            var decoded = _filter.Decode(input, streamDictionary, filterProvider, filterIndex);
            _owner.Charge(decoded.Length, content);
            return decoded;
        }
    }

    /// <summary>Counts how many bytes a RunLength stream decodes to, without decoding it; stops counting once the total passes the cap.</summary>
    /// <param name="input">The encoded bytes.</param>
    /// <param name="cap">The cap; counting stops at the first total above it.</param>
    /// <returns>The decoded size, or a value above the cap as soon as it is known to be over it.</returns>
    /// <remarks>
    /// Steps: a length byte 0..127 copies the next (length + 1) bytes; 129..255 repeats the next byte (257 - length) times; 128 ends the data.
    /// </remarks>
    internal static long CountRunLengthOutput(ReadOnlySpan<byte> input, long cap)
    {
        long total = 0;
        var i = 0;
        while (i < input.Length)
        {
            int length = input[i++];
            if (length == 128)
            {
                break;
            }

            if (length < 128)
            {
                var copy = Math.Min(length + 1, input.Length - i);
                total += copy;
                i += copy;
            }
            else
            {
                total += 257 - length;
                i++;
            }

            if (total > cap)
            {
                return total;
            }
        }

        return total;
    }

    /// <summary>Inflates zlib data into nowhere and refuses when it passes the cap.</summary>
    /// <param name="input">The compressed bytes.</param>
    /// <param name="cap">The cap that applies to this stream.</param>
    /// <exception cref="DecodedSizeExceededException">The inflated size passes the cap.</exception>
    /// <remarks>A damaged stream is not an error here (the real filter deals with it): only a cap breach throws.</remarks>
    private void MeasureInflate(Memory<byte> input, long cap)
    {
        try
        {
            using var source = new MemoryStream(input.ToArray(), writable: false);
            using var inflater = new ZLibStream(source, CompressionMode.Decompress);
            var buffer = new byte[64 * 1024];
            long total = 0;
            int read;
            while ((read = inflater.Read(buffer, 0, buffer.Length)) > 0)
            {
                total += read;
                if (total > cap)
                {
                    Refuse();
                }

                _deadline.ThrowIfCancellationRequested();
            }
        }
        catch (InvalidDataException)
        {
            // Not valid zlib data: the real filter decides what to do with it.
        }
    }
}
