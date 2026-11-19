// File: PdfWorkerHost.cs
// The body of the PDF worker process (AgentPlatform.AgentRunner.Pdf.Worker is a three-line Program.cs that calls Run). The worker is the ONLY executable that
// loads the PDF parser. It reads one request from standard input, parses it with PdfPigTextExtractor, writes ONE JSON reply (PdfWorkerProtocol) to standard
// output and returns exit code 0.
//
// What the worker never does: it writes nothing else to standard output (no logging, no console; only the raw output stream is used, once), it opens no file
// and no network connection, it reads no configuration, and it prints no exception text or stack trace of its own (an unhandled crash prints to standard
// error, which the Runner reads and discards). The Runner holds no secret in the worker's environment either: it starts the worker with a cleared environment.
//
// Exit codes (the Runner treats everything but 0 as a failed parse and logs the number only): 0 a reply was written; 2 bad arguments; 3 an unexpected
// exception; 4 the reply would be larger than the protocol allows. A stack overflow, an out-of-memory kill or a kill by the Runner has no code of its own:
// the process just ends, which the Runner also treats as a failure.

using AgentPlatform.AgentRunner.Application.Documents;

namespace AgentPlatform.AgentRunner.Pdf.PdfPig;

/// <summary>Runs one PDF parse request for the worker process.</summary>
public static class PdfWorkerHost
{
    /// <summary>Exit code: a reply was written.</summary>
    public const int ExitOk = 0;

    /// <summary>Exit code: the arguments were not valid.</summary>
    public const int ExitBadArguments = 2;

    /// <summary>Exit code: an unexpected exception.</summary>
    public const int ExitUnexpected = 3;

    /// <summary>Exit code: the reply would exceed the protocol's size limit.</summary>
    public const int ExitReplyTooLarge = 4;

    /// <summary>Handles one request.</summary>
    /// <param name="args">The command-line arguments (exactly one limits argument).</param>
    /// <param name="input">The request body: the PDF bytes, until end of input.</param>
    /// <param name="output">Where the one reply is written.</param>
    /// <returns>The process exit code.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Parse the limits argument (clamped to the platform maxima); a bad argument is exit 2 with no output.
    /// 2. Read at most MaxInputBytes + 1 bytes from the input; more than the cap is DOCUMENT_TOO_LARGE without parsing.
    /// 3. Parse with PdfPigTextExtractor, serialise the result, refuse a reply over the protocol limit (exit 4) and write it once.
    /// 4. Out of memory is answered DOCUMENT_TOO_LARGE when even that can still be written; any other exception is exit 3.
    /// </remarks>
    public static int Run(string[] args, Stream input, Stream output)
    {
        if (!PdfWorkerProtocol.TryParseArguments(args, out var limits))
        {
            return ExitBadArguments;
        }

        try
        {
            var content = ReadBounded(input, limits.MaxInputBytes);
            var result = content is null
                ? PdfExtractionResult.Fail(DocumentReadingCodes.DocumentTooLarge)
                : new PdfPigTextExtractor().ExtractAsync(content, limits, CancellationToken.None).GetAwaiter().GetResult();
            content = null;
            return WriteReply(output, PdfWorkerProtocol.Serialize(result));
        }
        catch (OutOfMemoryException)
        {
            try
            {
                return WriteReply(output, PdfWorkerProtocol.Serialize(PdfExtractionResult.Fail(DocumentReadingCodes.DocumentTooLarge)));
            }
            catch (Exception)
            {
                return ExitUnexpected;
            }
        }
        catch (Exception)
        {
            return ExitUnexpected;
        }
    }

    /// <summary>Writes the single reply.</summary>
    /// <param name="output">The output stream.</param>
    /// <param name="reply">The reply bytes.</param>
    /// <returns>Exit 0, or exit 4 when the reply is over the limit (nothing is written then).</returns>
    private static int WriteReply(Stream output, byte[] reply)
    {
        if (reply.Length > PdfWorkerProtocol.MaxReplyBytes)
        {
            return ExitReplyTooLarge;
        }

        output.Write(reply, 0, reply.Length);
        output.Flush();
        return ExitOk;
    }

    /// <summary>Reads the whole input, or returns null as soon as it is larger than the cap.</summary>
    /// <param name="input">The input stream.</param>
    /// <param name="maxBytes">The cap.</param>
    /// <returns>The bytes, or null when the input is over the cap.</returns>
    private static byte[]? ReadBounded(Stream input, long maxBytes)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[64 * 1024];
        int read;
        while ((read = input.Read(chunk, 0, chunk.Length)) > 0)
        {
            buffer.Write(chunk, 0, read);
            if (buffer.Length > maxBytes)
            {
                return null;
            }
        }

        return buffer.ToArray();
    }
}
