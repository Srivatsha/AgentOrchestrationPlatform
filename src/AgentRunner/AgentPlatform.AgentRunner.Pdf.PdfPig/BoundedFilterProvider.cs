// File: BoundedFilterProvider.cs
// The decompression-bomb defence of the PDF adapter. PdfPig exposes a filter-provider hook (ParsingOptions.FilterProvider) that is called for every stream
// it decodes, so every decoded stream passes through here:
//   * FlateDecode (the filter a bomb uses): the stream is first inflated into nowhere, counting bytes, and refused as soon as it passes the per-stream cap;
//     only a stream that stays within the cap is handed to the real filter.
//   * every filter: the decoded size is added to a per-document budget, and the call is refused when the budget (or the per-stream cap) is exceeded.
//   * every filter: the deadline token is checked before each decode, so a document that keeps decoding streams stops when its time is up.
// A refusal throws DecodedSizeExceededException, which the extractor turns into DOCUMENT_TOO_LARGE. Residual risk, stated plainly: filters other than
// Flate (RunLength, LZW) are only checked AFTER they have decoded, so a single stream of those can briefly hold up to its own expansion (RunLength is at most
// 64 to 1) before being refused; the input size cap bounds that. This file is part of the adapter: no library type leaves the adapter project.

using System.IO.Compression;
using UglyToad.PdfPig.Filters;
using UglyToad.PdfPig.Tokens;

namespace AgentPlatform.AgentRunner.Pdf.PdfPig;

/// <summary>Raised when decoded stream data passes the per-stream or per-document cap.</summary>
internal sealed class DecodedSizeExceededException : Exception
{
    /// <summary>Creates the exception (no message: nothing from the document is ever echoed).</summary>
    public DecodedSizeExceededException()
        : base("Decoded size cap exceeded.")
    {
    }
}

/// <summary>A filter provider that caps decoded stream size per stream and per document, and honours a deadline.</summary>
internal sealed class BoundedFilterProvider : IFilterProvider
{
    private readonly IFilterProvider _inner = DefaultFilterProvider.Instance;
    private readonly long _maxStreamBytes;
    private readonly long _maxTotalBytes;
    private readonly CancellationToken _deadline;
    private long _total;
    private volatile bool _exceeded;

    /// <summary>True once any stream or the document went over its decoded-size cap (stays true even if the library swallowed the exception).</summary>
    public bool Exceeded => _exceeded;

    /// <summary>Creates the provider for one document.</summary>
    /// <param name="maxStreamBytes">Decoded bytes of one stream at most.</param>
    /// <param name="maxTotalBytes">Decoded bytes of all streams of the document at most.</param>
    /// <param name="deadline">Cancelled when the document's time is up.</param>
    public BoundedFilterProvider(long maxStreamBytes, long maxTotalBytes, CancellationToken deadline)
    {
        _maxStreamBytes = maxStreamBytes;
        _maxTotalBytes = maxTotalBytes;
        _deadline = deadline;
    }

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

    /// <summary>Charges decoded bytes to the document budget.</summary>
    /// <param name="decodedBytes">Bytes a stream decoded to.</param>
    /// <exception cref="DecodedSizeExceededException">The stream or the document is over its cap.</exception>
    private void Charge(long decodedBytes)
    {
        if (decodedBytes > _maxStreamBytes || Interlocked.Add(ref _total, decodedBytes) > _maxTotalBytes)
        {
            _exceeded = true;
            throw new DecodedSizeExceededException();
        }
    }

    /// <summary>One filter wrapped with the bounds.</summary>
    private sealed class BoundedFilter : IFilter
    {
        private readonly IFilter _filter;
        private readonly BoundedFilterProvider _owner;

        /// <summary>Wraps a filter.</summary>
        /// <param name="filter">The real filter.</param>
        /// <param name="owner">The provider holding the budget.</param>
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
        /// 2. For a stream that looks like zlib data, inflate it into nowhere up to the per-stream cap; over the cap is refused before the real decode.
        /// 3. Run the real filter, then charge its output size to the document budget.
        /// </remarks>
        public Memory<byte> Decode(Memory<byte> input, DictionaryToken streamDictionary, IFilterProvider filterProvider, int filterIndex)
        {
            _owner._deadline.ThrowIfCancellationRequested();
            if (_filter is FlateFilter)
            {
                _owner.MeasureInflate(input);
            }

            var decoded = _filter.Decode(input, streamDictionary, filterProvider, filterIndex);
            _owner.Charge(decoded.Length);
            return decoded;
        }
    }

    /// <summary>Inflates zlib data into nowhere and refuses when it passes the per-stream cap.</summary>
    /// <param name="input">The compressed bytes.</param>
    /// <exception cref="DecodedSizeExceededException">The inflated size passes the cap.</exception>
    /// <remarks>A damaged stream is not an error here (the real filter deals with it): only a cap breach throws.</remarks>
    private void MeasureInflate(Memory<byte> input)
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
                if (total > _maxStreamBytes)
                {
                    _exceeded = true;
                    throw new DecodedSizeExceededException();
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
