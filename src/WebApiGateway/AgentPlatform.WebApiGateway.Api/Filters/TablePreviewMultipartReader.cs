// File: TablePreviewMultipartReader.cs
// Component: WebApiGateway.Api (build-tabular-file-reading, slice T3b; threat note control TF-C23, brief SE-T20).
// Purpose: reads the table preview upload into BOUNDED MEMORY with MultipartReader and nothing else. Exactly two sections, each at most once:
//   "options"  a JSON object of the step's property names, at most 16 KiB (UTF-8 text);
//   "file"     the table, at most 16 MiB.
// What it deliberately does NOT do: no IFormFile, no IFormCollection, no Request.Form / ReadFormAsync, no model binding of the form, no temp file and no
// FileStream (ASP.NET spills form files over 64 KiB to disk); the Content-Disposition `filename` of a part is never read, stored or logged (only `name`).
// The whole body is counted while it is read (17 MiB): a body with no or a lying Content-Length still stops at the limit, under any host. A section that
// breaks a limit stops the read at once; the rest of the body is never consumed.
// Failures are TablePreviewUploadException (HTTP status and a fixed code, never the offending text).
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Net.Http.Headers;
using AgentPlatform.WebApiGateway.Application.TablePreview;

namespace AgentPlatform.WebApiGateway.Api.Filters;

/// <summary>A refused upload: status, fixed code and fixed text.</summary>
public sealed class TablePreviewUploadException : Exception
{
    /// <summary>Creates the exception.</summary>
    /// <param name="statusCode">The HTTP status to answer.</param>
    /// <param name="code">The machine-readable code.</param>
    /// <param name="message">The fixed plain text (never part of the upload).</param>
    public TablePreviewUploadException(int statusCode, string code, string message) : base(message)
    {
        StatusCode = statusCode;
        Code = code;
    }

    /// <summary>Gets the HTTP status.</summary>
    public int StatusCode { get; }

    /// <summary>Gets the machine-readable code.</summary>
    public string Code { get; }
}

/// <summary>The two parts of a preview upload. The file bytes are a window over one buffer (no copy).</summary>
/// <param name="Options">The options JSON bytes (empty when the section was empty).</param>
/// <param name="File">The file bytes.</param>
public sealed record TablePreviewUpload(ReadOnlyMemory<byte> Options, ReadOnlyMemory<byte> File);

/// <summary>Reads a preview upload with MultipartReader into bounded memory.</summary>
public static class TablePreviewMultipartReader
{
    /// <summary>The longest multipart boundary accepted (RFC 2046 allows 70).</summary>
    public const int MaxBoundaryLength = 70;

    /// <summary>Reads the upload.</summary>
    /// <param name="request">The request (its body is read sequentially; the form is never touched).</param>
    /// <param name="cancellationToken">Cancellation (the upload deadline and the request abort).</param>
    /// <returns>The two parts.</returns>
    /// <exception cref="TablePreviewUploadException">400 PREVIEW_BAD_REQUEST (not multipart, a missing, extra, unknown or repeated section, malformed framing), 400 PREVIEW_OPTIONS_TOO_LARGE, 413 PREVIEW_FILE_TOO_LARGE, 413 PREVIEW_TOO_LARGE.</exception>
    /// <remarks>
    /// Steps:
    /// 1. The Content-Type must be multipart/form-data with a boundary of at most 70 characters.
    /// 2. Wrap the body in a counting stream that fails above 17 MiB.
    /// 3. Read sections one by one: the name comes from the Content-Disposition `name` only; an unknown or repeated name is refused; the body of "options" is read
    ///    up to 16 KiB and of "file" up to 16 MiB, each into a buffer that grows only as bytes arrive.
    /// 4. After the first two sections the next one must not exist, and both must have been seen.
    /// 5. A framing error of the reader (InvalidDataException), a truncated body (IOException) or a server error (BadHttpRequestException) is a fixed 400 or 413.
    /// </remarks>
    public static async Task<TablePreviewUpload> ReadAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        if (!MediaTypeHeaderValue.TryParse(request.ContentType, out var contentType)
            || !contentType.MediaType.Equals("multipart/form-data", StringComparison.OrdinalIgnoreCase)
            || HeaderUtilities.RemoveQuotes(contentType.Boundary).Value is not { Length: > 0 } boundary
            || boundary.Length > MaxBoundaryLength)
        {
            throw Bad("The upload must be multipart/form-data with the options and the file.");
        }

        try
        {
            var body = new CountingStream(request.Body, TablePreviewOptions.MaxBodyBytes);
            var reader = new MultipartReader(boundary, body)
            {
                HeadersCountLimit = 8,
                HeadersLengthLimit = 4096,
                BodyLengthLimit = TablePreviewOptions.MaxFileBytes + 1L, // one more than the file limit, so the section reader lets the route see the extra byte and answer 413 itself
            };

            byte[]? options = null;
            ReadOnlyMemory<byte>? file = null;
            while (await reader.ReadNextSectionAsync(cancellationToken).ConfigureAwait(false) is { } section)
            {
                // Only the name is read from the header; the filename parameter is never accessed.
                var name = ContentDispositionHeaderValue.TryParse(section.ContentDisposition, out var disposition) && disposition.DispositionType.Equals("form-data")
                    ? disposition.Name.Value
                    : null;
                if (string.Equals(name, "options", StringComparison.Ordinal) && options is null)
                {
                    var bytes = await ReadSectionAsync(section.Body, TablePreviewOptions.MaxOptionsBytes, "PREVIEW_OPTIONS_TOO_LARGE", StatusCodes.Status400BadRequest, "The options are larger than 16 KiB.", cancellationToken).ConfigureAwait(false);
                    options = bytes.ToArray();
                }
                else if (string.Equals(name, "file", StringComparison.Ordinal) && file is null)
                {
                    file = await ReadSectionAsync(section.Body, TablePreviewOptions.MaxFileBytes, "PREVIEW_FILE_TOO_LARGE", StatusCodes.Status413PayloadTooLarge, "The file is larger than 16 MiB.", cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    throw Bad("The upload must hold exactly one options section and one file section.");
                }
            }

            if (options is null || file is null)
            {
                throw Bad("The upload must hold exactly one options section and one file section.");
            }

            return new TablePreviewUpload(options, file.Value);
        }
        catch (CountingStream.LimitExceededException)
        {
            throw new TablePreviewUploadException(StatusCodes.Status413PayloadTooLarge, TablePreviewBodyLimitAttribute.TooLargeCode, "The upload is larger than 17 MiB.");
        }
        catch (InvalidDataException)
        {
            throw Bad("The upload could not be read as multipart/form-data.");
        }
        catch (BadHttpRequestException ex) when (ex.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            throw new TablePreviewUploadException(StatusCodes.Status413PayloadTooLarge, TablePreviewBodyLimitAttribute.TooLargeCode, "The upload is larger than 17 MiB.");
        }
        catch (BadHttpRequestException)
        {
            throw Bad("The upload could not be read as multipart/form-data.");
        }
        catch (IOException)
        {
            // A body that ends before the final boundary ("Unexpected end of Stream") is a framing error, not a server fault. OperationCanceledException is not an IOException and passes through.
            throw Bad("The upload could not be read as multipart/form-data.");
        }
    }

    /// <summary>Reads one section body into a buffer that grows with the bytes that arrive, failing above the limit.</summary>
    private static async Task<ReadOnlyMemory<byte>> ReadSectionAsync(Stream body, int limit, string code, int status, string message, CancellationToken cancellationToken)
    {
        var buffer = new byte[Math.Min(limit, 64 * 1024)];
        var length = 0;
        while (true)
        {
            if (length == buffer.Length)
            {
                if (length >= limit)
                {
                    // Full at the limit: one more byte means the part is too large.
                    var probe = new byte[1];
                    if (await body.ReadAsync(probe, cancellationToken).ConfigureAwait(false) > 0)
                    {
                        throw new TablePreviewUploadException(status, code, message);
                    }

                    break;
                }

                Array.Resize(ref buffer, (int)Math.Min((long)limit, (long)buffer.Length * 2));
            }

            var read = await body.ReadAsync(buffer.AsMemory(length), cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            length += read;
        }

        return buffer.AsMemory(0, length);
    }

    /// <summary>Builds the fixed 400 answer.</summary>
    private static TablePreviewUploadException Bad(string message) => new(StatusCodes.Status400BadRequest, "PREVIEW_BAD_REQUEST", message);

    /// <summary>Counts the bytes read from the request body and fails above a limit.</summary>
    private sealed class CountingStream : Stream
    {
        private readonly Stream _inner;
        private readonly long _limit;
        private long _count;

        /// <summary>Thrown when the body is longer than the limit.</summary>
        public sealed class LimitExceededException : Exception
        {
        }

        /// <summary>Creates the wrapper.</summary>
        /// <param name="inner">The request body.</param>
        /// <param name="limit">The most bytes that may be read.</param>
        public CountingStream(Stream inner, long limit)
        {
            _inner = inner;
            _limit = limit;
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
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        /// <inheritdoc />
        public override void Flush()
        {
        }

        /// <inheritdoc />
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException("Synchronous reads of the request body are not allowed.");

        /// <inheritdoc />
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var read = await _inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            _count += read;
            if (_count > _limit)
            {
                throw new LimitExceededException();
            }

            return read;
        }

        /// <inheritdoc />
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        /// <inheritdoc />
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        /// <inheritdoc />
        public override void SetLength(long value) => throw new NotSupportedException();

        /// <inheritdoc />
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
