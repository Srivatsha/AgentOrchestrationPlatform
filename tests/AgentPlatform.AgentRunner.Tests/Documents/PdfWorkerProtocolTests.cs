// File: PdfWorkerProtocolTests.cs
// The pure, process-free rules of the PDF worker boundary (build-pdf-document-reading): the character filter for text read out of a PDF, the strict
// validation of a worker's reply (a reply that is not exactly the contract is rejected, an OK with no pages cannot become a result), the limits argument, the
// worker host's request handling over in-memory streams (one reply and nothing else on the output), and the RunLength pre-count that refuses a bomb before it
// is decoded. The tests that start a real process are in PdfWorkerIsolationTests.

using System.Text;
using System.Text.Json;
using AgentPlatform.AgentRunner.Application.Documents;
using AgentPlatform.AgentRunner.Pdf.PdfPig;
using Xunit;

namespace AgentPlatform.AgentRunner.Tests.Documents;

/// <summary>Tests of the worker protocol, the character filter and the worker host.</summary>
public sealed class PdfWorkerProtocolTests
{
    private static PdfExtractionLimits Limits(bool tables = true) => new DocumentReadingOptions().ToLimits(null, tables);

    private static PdfExtractionResult OnePage(string text, IReadOnlyList<PdfTable>? tables = null, int pageCount = 1) =>
        new(null, pageCount, new[] { new PdfPageResult(1, text, tables ?? Array.Empty<PdfTable>(), text.Length, false) }, new PdfMetadata("T", null, null, "P"), false);

    // ---- the character filter ----

    /// <summary>Control characters, zero-width and format characters, bidi overrides, tag characters, line separators, unassigned code points and lone surrogates are removed; letters, digits, tabs, newlines and valid surrogate pairs stay.</summary>
    [Fact]
    public void CleanText_RemovesInvisibleControlAndInvalidCharacters()
    {
        var dirty = "a\u0000b\u0007c\u200Bd\u200Ee\u202Ef\u2066g\uFEFFh\u2028i\u2029j\uD800k" + char.ConvertFromUtf32(0xE0041) + "l\u0378m" + "\n\t" + "z";
        Assert.Equal("abcdefghijklm\n\tz", TextSanitizer.CleanText(dirty));

        var emoji = "x" + char.ConvertFromUtf32(0x1F600) + "y" + char.ConvertFromUtf32(0x20BB7);
        Assert.Equal(emoji, TextSanitizer.CleanText(emoji));
        Assert.Equal("שלום עולם مرحبا", TextSanitizer.CleanText("שלום עולם مرحبا"));
        Assert.Equal(string.Empty, TextSanitizer.CleanText(null));
        Assert.Same("plain text", TextSanitizer.CleanText("plain text"));
    }

    /// <summary>A lone surrogate would make JSON serialisation throw; after the filter, both the reply writer and a normal serialiser accept the text (the pin test for the lone-surrogate case).</summary>
    [Fact]
    public void LoneSurrogate_CannotReachJson()
    {
        var cleaned = TextSanitizer.CleanText("ab\uD83Dcd\uDE00ef");
        Assert.Equal("abcdef", cleaned);
        _ = JsonSerializer.Serialize(cleaned);

        var reply = PdfWorkerProtocol.Serialize(OnePage("x\uD800y"));
        var parsed = PdfWorkerProtocol.TryDeserialize(reply, Limits());

        Assert.NotNull(parsed);
        Assert.Equal("xy", parsed!.Pages[0].Text);
    }

    // ---- reply validation ----

    /// <summary>A real result round-trips through the reply format unchanged (text, tables, metadata, counts and flags).</summary>
    [Fact]
    public void Reply_RoundTrips()
    {
        var tables = new[] { new PdfTable(new IReadOnlyList<string>[] { new[] { "Item", "Qty" }, new[] { "Widget", "10" } }) };
        var original = new PdfExtractionResult(null, 3, new[] { new PdfPageResult(1, "Hello \u00e9\u20AC", tables, 8, true) }, new PdfMetadata("Title", "Author", "D:2026", "Prod"), true);

        var parsed = PdfWorkerProtocol.TryDeserialize(PdfWorkerProtocol.Serialize(original), Limits());

        Assert.NotNull(parsed);
        Assert.Equal(3, parsed!.PageCount);
        Assert.True(parsed.Truncated);
        Assert.Equal("Hello \u00e9\u20AC", parsed.Pages[0].Text);
        Assert.True(parsed.Pages[0].TextCut);
        Assert.Equal(8, parsed.Pages[0].CharCount);
        Assert.Equal(new[] { "Widget", "10" }, parsed.Pages[0].Tables[0].Rows[1]);
        Assert.Equal(new PdfMetadata("Title", "Author", "D:2026", "Prod"), parsed.Metadata);
    }

    /// <summary>A failure reply with an allowed code round-trips; an unknown or "success" code in the error field is rejected.</summary>
    [Fact]
    public void FailureReplies_AreCheckedAgainstTheAllowedCodes()
    {
        foreach (var code in new[] { DocumentReadingCodes.InvalidPdf, DocumentReadingCodes.PdfEncrypted, DocumentReadingCodes.DocumentTooLarge, DocumentReadingCodes.ParseTimeout, DocumentReadingCodes.NotAPdf })
        {
            Assert.Equal(code, PdfWorkerProtocol.TryDeserialize(PdfWorkerProtocol.Serialize(PdfExtractionResult.Fail(code)), Limits())!.ErrorCode);
        }

        foreach (var code in new[] { "OK", "NEEDS_OCR", "SOMETHING_ELSE", DocumentReadingCodes.ParseFailed, DocumentReadingCodes.DocumentNotFound })
        {
            Assert.Null(PdfWorkerProtocol.TryDeserialize(PdfWorkerProtocol.Serialize(PdfExtractionResult.Fail(code)), Limits()));
        }
    }

    /// <summary>A reply that claims success but breaks the contract is rejected: no pages, a page count of zero, pages beyond the count or the cap, wrong page numbers, text over a cap, tables nobody asked for, an unknown field, a missing field, wrong types, trailing text, or not JSON at all.</summary>
    [Fact]
    public void BogusReplies_AreRejected()
    {
        var limits = Limits();
        Assert.Null(PdfWorkerProtocol.TryDeserialize(PdfWorkerProtocol.Serialize(new PdfExtractionResult(null, 1, Array.Empty<PdfPageResult>(), PdfMetadata.Empty, false)), limits));
        Assert.Null(PdfWorkerProtocol.TryDeserialize(PdfWorkerProtocol.Serialize(OnePage("x", pageCount: 0)), limits));
        Assert.Null(PdfWorkerProtocol.TryDeserialize(PdfWorkerProtocol.Serialize(new PdfExtractionResult(null, 1, new[] { new PdfPageResult(2, "x", Array.Empty<PdfTable>(), 1, false) }, PdfMetadata.Empty, false)), limits));
        Assert.Null(PdfWorkerProtocol.TryDeserialize(PdfWorkerProtocol.Serialize(OnePage(new string('a', limits.MaxCharsPerPage + 1))), limits));
        Assert.Null(PdfWorkerProtocol.TryDeserialize(PdfWorkerProtocol.Serialize(OnePage("xx")), limits with { MaxCharsPerPage = 1 }));
        var table = new[] { new PdfTable(new IReadOnlyList<string>[] { new[] { "a", "b" } }) };
        Assert.Null(PdfWorkerProtocol.TryDeserialize(PdfWorkerProtocol.Serialize(OnePage("x", table)), Limits(tables: false)));
        Assert.NotNull(PdfWorkerProtocol.TryDeserialize(PdfWorkerProtocol.Serialize(OnePage("x", table)), limits));
        Assert.Null(PdfWorkerProtocol.TryDeserialize(PdfWorkerProtocol.Serialize(OnePage("x", new[] { new PdfTable(new IReadOnlyList<string>[] { new[] { new string('c', limits.MaxCellChars + 1) } }) })), limits));

        var tooManyPages = new PdfExtractionResult(null, 5000, Enumerable.Range(1, limits.MaxPages + 1).Select(i => new PdfPageResult(i, "x", Array.Empty<PdfTable>(), 1, false)).ToList(), PdfMetadata.Empty, true);
        Assert.Null(PdfWorkerProtocol.TryDeserialize(PdfWorkerProtocol.Serialize(tooManyPages), limits));

        var good = Encoding.UTF8.GetString(PdfWorkerProtocol.Serialize(OnePage("x")));
        Assert.NotNull(PdfWorkerProtocol.TryDeserialize(Encoding.UTF8.GetBytes(good), limits));
        foreach (var bad in new[]
        {
            good.Replace("\"v\":1", "\"v\":2", StringComparison.Ordinal),
            good.Replace("\"v\":1,", string.Empty, StringComparison.Ordinal),
            good.Replace("\"truncated\":false", "\"truncated\":\"no\"", StringComparison.Ordinal),
            good[..^1] + ",\"extra\":true}",
            good + " trailing",
            "[]",
            "null",
            string.Empty,
            "{\"v\":1}",
            good.Replace("\"charCount\":1", "\"charCount\":-4", StringComparison.Ordinal),
            good.Replace("\"charCount\":1", "\"charCount\":0", StringComparison.Ordinal),
            good.Replace("\"title\":\"T\"", "\"title\":\"" + new string('t', 201) + "\"", StringComparison.Ordinal),
        })
        {
            Assert.Null(PdfWorkerProtocol.TryDeserialize(Encoding.UTF8.GetBytes(bad), limits));
        }
    }

    /// <summary>Text in a reply is cleaned again by the Runner side: control and bidi characters a compromised worker sent are removed.</summary>
    [Fact]
    public void ReplyText_IsCleanedAgain_OnTheRunnerSide()
    {
        var json = "{\"v\":1,\"errorCode\":null,\"pageCount\":1,\"truncated\":false,\"metadata\":{\"title\":\"a\\u202Eb\",\"author\":null,\"created\":null,\"producer\":null},"
            + "\"pages\":[{\"page\":1,\"text\":\"x\\u200By\\u0001z\",\"charCount\":3,\"textCut\":false,\"tables\":[[[\"c\\u202Ed\"]]]}]}";

        var parsed = PdfWorkerProtocol.TryDeserialize(Encoding.UTF8.GetBytes(json), Limits());

        Assert.NotNull(parsed);
        Assert.Equal("xyz", parsed!.Pages[0].Text);
        Assert.Equal("cd", parsed.Pages[0].Tables[0].Rows[0][0]);
        Assert.Equal("ab", parsed.Metadata.Title);
    }

    // ---- the limits argument ----

    /// <summary>The limits survive the command-line argument; an out-of-range number is clamped to the platform maximum; a malformed or repeated argument is rejected.</summary>
    [Fact]
    public void LimitsArgument_RoundTrips_AndIsClamped()
    {
        var limits = new DocumentReadingOptions { MaxPages = 7, TotalTimeoutSeconds = 3 }.ToLimits(2, false);

        Assert.True(PdfWorkerProtocol.TryParseArguments(new[] { PdfWorkerProtocol.ToArgument(limits) }, out var parsed));
        Assert.Equal(limits, parsed);

        var huge = PdfWorkerProtocol.LimitsArgumentPrefix + string.Join(',', Enumerable.Repeat("9999999999999", 11));
        Assert.True(PdfWorkerProtocol.TryParseArguments(new[] { huge }, out var clamped));
        Assert.Equal(DocumentReadingLimits.MaxPages, clamped.MaxPages);
        Assert.Equal(DocumentReadingLimits.MaxInputBytes, clamped.MaxInputBytes);
        Assert.Equal(TimeSpan.FromSeconds(DocumentReadingLimits.MaxTotalSeconds), clamped.TotalTimeout);

        Assert.False(PdfWorkerProtocol.TryParseArguments(Array.Empty<string>(), out _));
        Assert.False(PdfWorkerProtocol.TryParseArguments(new[] { "--limits=1,2,3" }, out _));
        Assert.False(PdfWorkerProtocol.TryParseArguments(new[] { PdfWorkerProtocol.ToArgument(limits), "extra" }, out _));
        Assert.False(PdfWorkerProtocol.TryParseArguments(new[] { PdfWorkerProtocol.LimitsArgumentPrefix + string.Join(',', Enumerable.Repeat("-1", 11)) }, out _));
        Assert.False(PdfWorkerProtocol.TryParseArguments(new[] { "--file=C:/x.pdf" }, out _));
    }

    // ---- the worker host over in-memory streams ----

    /// <summary>The host reads the request from its input and writes exactly one reply to its output (and nothing else) for a valid PDF, a non-PDF and an over-size input; a bad argument writes nothing and returns exit 2.</summary>
    [Fact]
    public void WorkerHost_WritesOneReply_AndNothingElse()
    {
        var args = new[] { PdfWorkerProtocol.ToArgument(Limits()) };

        using var okOutput = new MemoryStream();
        Assert.Equal(PdfWorkerHost.ExitOk, PdfWorkerHost.Run(args, new MemoryStream(TestPdfBuilder.Invoice()), okOutput));
        var ok = PdfWorkerProtocol.TryDeserialize(okOutput.ToArray(), Limits());
        Assert.NotNull(ok);
        Assert.True(ok!.IsOk);
        Assert.Contains("Total due", ok.Pages[0].Text, StringComparison.Ordinal);
        using (JsonDocument.Parse(okOutput.ToArray()))
        {
            // the whole output is exactly one JSON document: parsing it with no trailing content succeeded
        }

        using var notPdf = new MemoryStream();
        Assert.Equal(PdfWorkerHost.ExitOk, PdfWorkerHost.Run(args, new MemoryStream(Encoding.ASCII.GetBytes("<html/>")), notPdf));
        Assert.Equal(DocumentReadingCodes.NotAPdf, PdfWorkerProtocol.TryDeserialize(notPdf.ToArray(), Limits())!.ErrorCode);

        using var tooLarge = new MemoryStream();
        var small = new[] { PdfWorkerProtocol.ToArgument(Limits() with { MaxInputBytes = 1000 }) };
        Assert.Equal(PdfWorkerHost.ExitOk, PdfWorkerHost.Run(small, new MemoryStream(new byte[5000]), tooLarge));
        Assert.Equal(DocumentReadingCodes.DocumentTooLarge, PdfWorkerProtocol.TryDeserialize(tooLarge.ToArray(), Limits())!.ErrorCode);

        using var bad = new MemoryStream();
        Assert.Equal(PdfWorkerHost.ExitBadArguments, PdfWorkerHost.Run(new[] { "--oops" }, new MemoryStream(), bad));
        Assert.Equal(0, bad.Length);
    }

    // ---- RunLength pre-count ----

    /// <summary>The RunLength pre-count equals the real decoded size for literal and repeat runs, ends at the end-of-data marker, and stops counting at the cap.</summary>
    [Fact]
    public void RunLengthPreCount_MatchesTheDecodedSize_AndStopsAtTheCap()
    {
        // 3 literal bytes (length 2), then 10 copies of one byte (257 - 247), then end of data, then bytes that must be ignored.
        var encoded = new byte[] { 2, 1, 2, 3, 247, 9, 128, 5, 5, 5 };
        Assert.Equal(13, BoundedFilterProvider.CountRunLengthOutput(encoded, long.MaxValue));

        var bomb = Enumerable.Repeat(new byte[] { 129, 0x20 }, 100000).SelectMany(b => b).ToArray();
        var counted = BoundedFilterProvider.CountRunLengthOutput(bomb, 4 * 1024 * 1024);
        Assert.True(counted > 4 * 1024 * 1024);
        Assert.True(counted < 4 * 1024 * 1024 + 256, "counting stopped soon after the cap: " + counted);
        Assert.Equal(0, BoundedFilterProvider.CountRunLengthOutput(ReadOnlySpan<byte>.Empty, 10));
    }
}
